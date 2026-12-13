#if !WINDOWS
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using NAudio.Dsp;
using ProAtmos.Audio;
using ProAtmos.Platform.Linux;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed class LinuxSpectrum : IDisposable
{
    private const int CaptureRate = 48000;
    private readonly CancellationTokenSource stop = new();
    private readonly Task worker;
    private readonly object gate = new();
    private readonly float[] latest = new float[SpectrumAnalysis.BinCount];
    private readonly float[] display = new float[SpectrumAnalysis.BinCount];
    private string stateKey = "Spectrum.Connecting";
    private string? failureDetail;
    private long measuredAt;
    private bool signal;
    private int disposed;

    internal LinuxSpectrum(string outputId)
    {
        ArgumentException.ThrowIfNullOrEmpty(outputId);
        worker = Task.Run(() => CaptureAsync(outputId));
    }

    internal bool? SignalPresent
    {
        get
        {
            lock (gate) return HasRecentSamples ? signal : null;
        }
    }

    private bool HasRecentSamples => disposed == 0 && measuredAt != 0 &&
        Stopwatch.GetElapsedTime(measuredAt) <= TimeSpan.FromMilliseconds(500);

    internal bool TryRead(out float[] bins, out int rate, out string status)
    {
        lock (gate)
        {
            rate = CaptureRate;
            status = failureDetail is { } detail ? Text(stateKey, detail) : Text(stateKey);
            bins = [];
            if (!HasRecentSamples)
            {
                if (measuredAt != 0 && disposed == 0) status = Text("Spectrum.AwaitingSamples");
                return false;
            }
            if (!signal)
                return false;
            latest.CopyTo(display, 0);
            bins = display;
            return true;
        }
    }

    private async Task CaptureAsync(string outputId)
    {
        try
        {
            using var run = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            var token = run.Token;
            using var setup = CancellationTokenSource.CreateLinkedTokenSource(token);
            setup.CancelAfter(TimeSpan.FromSeconds(8));
            using var first = await SnapshotAsync(setup.Token);
            var sink = FindNode(first.RootElement, outputId, "Audio/Sink")
                ?? throw new IOException(Text("Spectrum.OutputDisconnected"));
            var channels = Ports(first.RootElement, sink.Id, monitor: true);
            if (channels.Count is 0 or > 64)
                throw new IOException(Text("Spectrum.MonitorPortsUnavailable"));
            string recorder = $"pro-atmos.spectrum.{Guid.NewGuid():N}";
            string properties = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["node.name"] = recorder, ["media.name"] = Text("Spectrum.NodeName"),
                ["node.dont-fallback"] = true, ["node.dont-reconnect"] = true,
                ["stream.capture.sink"] = true, ["stream.dont-remix"] = true
            });
            using var recording = Start("pw-cat", ["--record", "--target", "0", "--raw", "--format", "f32",
                "--rate", CaptureRate.ToString(CultureInfo.InvariantCulture), "--channels", Number(channels.Count),
                "--channel-map", string.Join(',', channels.Keys), "--properties", properties, "-"]);
            using var killRecording = new ChildLifetime(recording, token);
            var expected = new HashSet<(int From, int To)>();
            int captureId;
            while (true)
            {
                if (recording.HasExited)
                    throw new IOException(Text("Spectrum.RecorderExit", recording.ExitCode));
                using var snapshot = await SnapshotAsync(setup.Token);
                var root = snapshot.RootElement;
                if (FindNode(root, outputId, "Audio/Sink") != sink)
                    throw new IOException(Text("Spectrum.OutputChanged"));
                if (FindNode(root, recorder, "Stream/Input/Audio") is { } own)
                {
                    var inputs = Ports(root, own.Id, monitor: false);
                    if (inputs.Count == channels.Count && channels.Keys.All(inputs.ContainsKey))
                    {
                        var activePorts = Ports(root, sink.Id, monitor: true);
                        foreach (var (position, port) in channels)
                        {
                            if (!activePorts.TryGetValue(position, out var current) || current != port)
                                throw new IOException(Text("Spectrum.ChannelsChanged"));
                            expected.Add((port.Id, inputs[position].Id));
                        }
                        captureId = own.Id;
                        break;
                    }
                }
                await Task.Delay(80, setup.Token);
            }
            foreach (var pair in expected)
                await CommandAsync("pw-link", [Number(pair.From), Number(pair.To)], 8192, setup.Token);

            using var monitor = Start("pw-dump", ["-N", "-m", "PipeWire:Interface:Link"]);
            using var killMonitor = new ChildLifetime(monitor, token);
            using var initial = await ReadLinkChangesAsync(monitor.StandardOutput, setup.Token);
            var live = new Dictionary<int, (int From, int To)>();
            CheckLinks(initial.RootElement, captureId, expected, live);
            setup.CancelAfter(Timeout.InfiniteTimeSpan);
            var samples = SamplesAsync(recording.StandardOutput.BaseStream, channels.Count, token);
            var links = WatchLinksAsync(monitor.StandardOutput, captureId, expected, live, token);
            try { await await Task.WhenAny(samples, links); }
            finally
            {
                await run.CancelAsync();
                try { await Task.WhenAll(samples, links); }
                catch (Exception) when (token.IsCancellationRequested) { }
            }
        }
        catch (Exception error)
        {
            lock (gate)
            {
                measuredAt = 0;
                stateKey = stop.IsCancellationRequested ? "Spectrum.Off" :
                    error is OperationCanceledException ? "Spectrum.TimedOut" : "Spectrum.Error";
                failureDetail = stateKey == "Spectrum.Error" ? error.Message : null;
            }
        }
    }

    private async Task SamplesAsync(Stream stream, int channels, CancellationToken token)
    {
        byte[] bytes = new byte[SpectrumAnalysis.FftLength * channels * sizeof(float)];
        var transform = new Complex[SpectrumAnalysis.FftLength];
        var bins = new float[SpectrumAnalysis.BinCount];
        while (true)
        {
            await stream.ReadExactlyAsync(bytes, token);
            bool received = SpectrumAnalysis.Calculate(MemoryMarshal.Cast<byte, float>(bytes), channels, transform, bins);
            lock (gate)
            {
                bins.CopyTo(latest, 0);
                signal = received;
                measuredAt = Stopwatch.GetTimestamp();
                stateKey = received ? "Spectrum.Measured" : "Editor.Silence";
            }
        }
    }

    private static async Task WatchLinksAsync(StreamReader reader, int captureId, HashSet<(int, int)> expected,
        Dictionary<int, (int, int)> live, CancellationToken token)
    {
        while (true)
        {
            using var change = await ReadLinkChangesAsync(reader, token);
            CheckLinks(change.RootElement, captureId, expected, live);
        }
    }

    private static void CheckLinks(JsonElement changes, int captureId, HashSet<(int, int)> expected,
        Dictionary<int, (int, int)> live)
    {
        foreach (var entry in changes.EnumerateArray())
        {
            int id = entry.GetProperty("id").GetInt32();
            if (!entry.TryGetProperty("info", out var info)) continue;
            if (info.ValueKind == JsonValueKind.Null)
                live.Remove(id);
            else if (info.TryGetProperty("input-node-id", out var input) && input.GetInt32() == captureId)
            {
                var pair = (info.GetProperty("output-port-id").GetInt32(), info.GetProperty("input-port-id").GetInt32());
                if (!expected.Contains(pair) || info.GetProperty("state").GetString() == "error")
                    throw new IOException(Text("Spectrum.WrongLink"));
                live[id] = pair;
            }
        }
        if (live.Count != expected.Count || !expected.SetEquals(live.Values))
            throw new IOException(Text("Spectrum.MonitorDisconnected"));
    }

    private static async Task<JsonDocument> ReadLinkChangesAsync(StreamReader reader, CancellationToken token)
    {
        var frame = new StringBuilder();
        while (frame.Length < 4 * 1024 * 1024)
        {
            var line = await reader.ReadLineAsync(token) ?? throw new IOException(Text("Spectrum.LinkMonitorClosed"));
            frame.AppendLine(line);
            if (line == "]" || line.Trim() == "[]")
                return JsonDocument.Parse(frame.ToString());
        }
        throw new IOException(Text("Spectrum.LinksTooLarge"));
    }

    private sealed record ObjectRef(int Id, long Serial);

    private static ObjectRef? FindNode(JsonElement root, string name, string mediaClass)
    {
        ObjectRef? result = null;
        foreach (var item in root.EnumerateArray())
        {
            if (item.GetProperty("type").GetString() != "PipeWire:Interface:Node") continue;
            var props = item.GetProperty("info").GetProperty("props");
            if (Value(props, "node.name") != name || Value(props, "media.class") != mediaClass) continue;
            if (result != null || string.Equals(Value(props, "pro-atmos.owned"), "true", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Text("Spectrum.AmbiguousOutput"));
            result = Identity(item, props);
        }
        return result;
    }

    private static Dictionary<string, ObjectRef> Ports(JsonElement root, int node, bool monitor)
    {
        var ports = new Dictionary<string, ObjectRef>(StringComparer.Ordinal);
        foreach (var item in root.EnumerateArray())
        {
            if (item.GetProperty("type").GetString() != "PipeWire:Interface:Port") continue;
            var info = item.GetProperty("info");
            var props = info.GetProperty("props");
            if (Value(props, "node.id") != Number(node) || Value(info, "direction") != (monitor ? "output" : "input")) continue;
            if (monitor && !string.Equals(Value(props, "port.monitor"), "true", StringComparison.OrdinalIgnoreCase)) continue;
            string channel = Value(props, "audio.channel");
            if (channel.Length == 0 || !ports.TryAdd(channel, Identity(item, props)))
                throw new IOException(Text("Spectrum.AmbiguousPorts"));
        }
        return ports;
    }

    private static ObjectRef Identity(JsonElement item, JsonElement props) => new(item.GetProperty("id").GetInt32(),
        long.Parse(Value(props, "object.serial"), CultureInfo.InvariantCulture));
    private static string Value(JsonElement item, string key) => item.TryGetProperty(key, out var value) ? value.ToString() : "";
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static async Task<JsonDocument> SnapshotAsync(CancellationToken token) =>
        PipeWireSnapshot.ParseDocument(await CommandAsync("pw-dump", ["-N"], 32 * 1024 * 1024, token));

    private static async Task<string> CommandAsync(string name, string[] arguments, int limit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var child = Start(name, arguments);
        using var cancel = token.Register(() => Kill(child));
        try
        {
            var result = new StringBuilder();
            var buffer = new char[8192];
            int count;
            while ((count = await child.StandardOutput.ReadAsync(buffer, token)) > 0)
            {
                if (result.Length + count > limit) throw new IOException(Text("Spectrum.ResponseTooLarge", name));
                result.Append(buffer, 0, count);
            }
            await child.WaitForExitAsync(token);
            if (child.ExitCode != 0) throw new IOException(Text("Spectrum.CommandExit", name, child.ExitCode));
            return result.ToString();
        }
        finally { Kill(child); }
    }

    private static Process Start(string name, string[] arguments)
    {
        var info = new ProcessStartInfo(name) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        try { return Process.Start(info) ?? throw new IOException(Text("Spectrum.CommandMissing", name)); }
        catch (Win32Exception error)
        { throw new IOException(Text("Spectrum.CommandUnavailable", name), error); }
    }

    private static void Kill(Process child)
    {
        try { if (!child.HasExited) child.Kill(); }
        catch (InvalidOperationException) { }
    }

    private sealed class ChildLifetime(Process child, CancellationToken token) : IDisposable
    {
        private readonly CancellationTokenRegistration registration = token.Register(() => Kill(child));

        public void Dispose()
        {
            registration.Dispose();
            Kill(child);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        _ = worker.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }
}
#endif
