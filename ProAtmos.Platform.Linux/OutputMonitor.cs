using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Platform.Linux;

internal sealed class OutputMonitor : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task completion;
    private int disposed;

    internal OutputMonitor(Action changed)
    {
        if (!OperatingSystem.IsLinux())
        {
            completion = Task.CompletedTask;
            return;
        }

        var updates = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.DropWrite
        });
        completion = Task.WhenAll(Task.Run(() => ObserveAsync(updates.Writer, stop.Token)),
            Task.Run(() => NotifyAsync(updates.Reader, changed, stop.Token)));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stop.Cancel();
        _ = completion.ContinueWith(_ => stop.Dispose(), TaskScheduler.Default);
    }

    private static async Task NotifyAsync(ChannelReader<bool> updates, Action changed, CancellationToken token)
    {
        while (await updates.WaitToReadAsync(token))
        {
            await Task.Delay(150, token);
            updates.TryRead(out _);
            token.ThrowIfCancellationRequested();
            changed();
        }
    }

    private static async Task ObserveAsync(ChannelWriter<bool> updates, CancellationToken token)
    {
        int retrySeconds = 1;
        while (!token.IsCancellationRequested)
        {
            bool connected = false;
            var start = new ProcessStartInfo("pw-dump")
            {
                ArgumentList = { "-m", "-N" },
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using var process = new Process { StartInfo = start };
            try
            {
                process.Start();
                await using var registration = token.Register(() => StopProcess(process));
                var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
                try
                {
                    var state = new OutputChanges();
                    await foreach (var frame in ReadFramesAsync(process.StandardOutput.BaseStream, token))
                    {
                        using var document = PipeWireSnapshot.ParseDocument(frame);
                        if (state.Update(document.RootElement) || !connected) updates.TryWrite(true);
                        connected = true;
                        retrySeconds = 1;
                    }
                }
                finally
                {
                    StopProcess(process);
                    await stderr;
                    await process.WaitForExitAsync();
                }
            }
            catch (Exception error) when (error is JsonException or IOException or Win32Exception)
            {
            }

            if (connected && !token.IsCancellationRequested) updates.TryWrite(true);
            await Task.Delay(TimeSpan.FromSeconds(retrySeconds), token);
            retrySeconds = Math.Min(16, 2 * retrySeconds);
        }
    }

    internal static async IAsyncEnumerable<string> ReadFramesAsync(Stream output,
        [EnumeratorCancellation] CancellationToken token, int maxCharacters = 16 * 1024 * 1024)
    {
        using var reader = new StreamReader(output, Encoding.UTF8, leaveOpen: true);
        var buffer = new char[8192];
        var frame = new StringBuilder();
        int lineStart = 0;
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
        {
            for (int offset = 0; offset < count;)
            {
                int newline = Array.IndexOf(buffer, '\n', offset, count - offset);
                int next = newline >= 0 ? newline + 1 : count;
                if (next - offset > maxCharacters - frame.Length)
                    throw new JsonException(Text("Linux.MonitorSize"));
                frame.Append(buffer, offset, next - offset);
                offset = next;
                if (newline < 0) continue;

                int end = frame.Length - 1;
                while (end >= lineStart && char.IsWhiteSpace(frame[end])) end--;
                if (lineStart == 0 && end < 0)
                    frame.Clear();
                else if (end >= lineStart && frame[end] == ']' &&
                    (end == lineStart || (lineStart == 0 && frame[0] == '[')))
                {
                    yield return frame.ToString();
                    frame.Clear();
                }
                lineStart = frame.Length;
            }
        }
        if (frame.Length > 0) yield return frame.ToString();
    }

    private static void StopProcess(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
        catch (Win32Exception error) when (error.NativeErrorCode == 3) { }
    }
}

internal sealed class OutputChanges
{
    private readonly Dictionary<uint, string> observed = [];
    private uint? defaultMetadata;
    private string? defaultName;

    private static readonly string[] OutputProperties =
    [
        "media.class", "node.name", "node.description", "node.nick", "device.id", "device.api",
        "audio.channels", "audio.position", "audio.rate", "audio.format", "api.bluez5.codec",
        "api.bluez5.profile", "pro-atmos.owned", "pro-atmos.profile", "pro-atmos.target"
    ];

    internal bool Update(JsonElement frame)
    {
        if (frame.ValueKind != JsonValueKind.Array)
            throw new JsonException(Text("Linux.MonitorInvalid"));
        bool changed = false;
        foreach (var item in frame.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("id", out var idValue) ||
                idValue.ValueKind != JsonValueKind.Number || !idValue.TryGetUInt32(out uint id))
                continue;
            if (!item.TryGetProperty("type", out var type))
            {
                changed |= observed.Remove(id);
                if (defaultMetadata == id)
                {
                    defaultMetadata = null;
                    changed |= defaultName is not null;
                    defaultName = null;
                }
            }
            else if (type.ValueKind != JsonValueKind.String) continue;
            else if (type.ValueEquals("PipeWire:Interface:Node") || type.ValueEquals("PipeWire:Interface:Device")
                || type.ValueEquals("PipeWire:Interface:Client"))
            {
                if (!item.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                    !info.TryGetProperty("props", out var props)) continue;
                string? signature = null;
                if (type.ValueEquals("PipeWire:Interface:Device") && Value(props, "media.class") == "Audio/Device")
                {
                    signature = string.Join('\0', Value(props, "device.api"), Value(props, "device.bus"),
                        Value(props, "device.description"));
                }
                else if (type.ValueEquals("PipeWire:Interface:Client") &&
                    (Value(props, "application.process.binary") == "wireplumber" || Value(props, "application.name") == "WirePlumber"))
                {
                    signature = "WirePlumber";
                }
                else if (type.ValueEquals("PipeWire:Interface:Node") && (Value(props, "media.class") == "Audio/Sink" ||
                    string.Equals(Value(props, "pro-atmos.owned"), "true", StringComparison.OrdinalIgnoreCase)))
                {
                    var format = info.TryGetProperty("params", out var parameters) ? Value(parameters, "Format") : "";
                    signature = string.Join('\0', OutputProperties.Select(key => Value(props, key))
                        .Append(format).Append(Value(info, "state") == "error" ? "error" : ""));
                }
                if (signature is null) changed |= observed.Remove(id);
                else if (!observed.TryGetValue(id, out var previous) || signature != previous)
                {
                    observed[id] = signature;
                    changed = true;
                }
            }
            else if (type.ValueEquals("PipeWire:Interface:Metadata") && item.TryGetProperty("props", out var properties)
                && Value(properties, "metadata.name") == "default" && item.TryGetProperty("metadata", out var entries)
                && entries.ValueKind == JsonValueKind.Array)
            {
                defaultMetadata = id;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (Value(entry, "subject") != "0" || Value(entry, "key") != "default.audio.sink" ||
                        !entry.TryGetProperty("value", out var value)) continue;
                    string? name = value.ValueKind == JsonValueKind.Object ? Value(value, "name") : null;
                    if (name == defaultName) continue;
                    defaultName = name;
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static string Value(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value.ToString() : "";
}
