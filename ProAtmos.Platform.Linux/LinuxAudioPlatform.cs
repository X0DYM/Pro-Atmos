using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProAtmos.Core;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Platform.Linux;

internal sealed record SavedProfile(OutputDevice Output, DirectEffectSettings Settings, string Token,
    string[] Positions, int ProcessingRate);

public sealed partial class LinuxAudioPlatform : IAudioPlatform, IAudioComparison
{
    private const string Unit = "pro-atmos-filter.service";
    private const string ProfilesKey = "pro-atmos.profiles";
    private static readonly JsonSerializerOptions PipeWireJson = new() { WriteIndented = true };
    private readonly string configPath;
    private readonly Func<string, string[], CancellationToken, Task<string>> command;
    private readonly object subscriptionLock = new();
    private OutputMonitor? monitor;
    private Action? changed;
    private bool disposed;

    public LinuxAudioPlatform() : this(ConfigurationDirectory(), ExecuteAsync) { }

    internal LinuxAudioPlatform(string directory, Func<string, string[], CancellationToken, Task<string>> command)
    {
        configPath = Path.Combine(directory, "filter-chain.conf");
        this.command = command;
    }

    public event Action? OutputsChanged
    {
        add
        {
            lock (subscriptionLock)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                changed += value;
                monitor ??= new OutputMonitor(() => changed?.Invoke());
            }
        }
        remove
        {
            OutputMonitor? previous = null;
            lock (subscriptionLock)
            {
                changed -= value;
                if (changed is null) { previous = monitor; monitor = null; }
            }
            previous?.Dispose();
        }
    }

    public async Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default)
    {
        var snapshot = await SnapshotAsync(cancellation).ConfigureAwait(false);
        var outputs = snapshot.Outputs.Values.Select(item => item.Device).ToList();
        foreach (var profile in ReadProfiles(ReadConfig()).Values)
            if (!snapshot.Outputs.ContainsKey(profile.Output.Id))
                outputs.Add(profile.Output with { IsAvailable = false, IsDefault = false, Detail = Text("Linux.Disconnected") });
        return outputs.OrderByDescending(item => item.IsAvailable).ThenByDescending(item => item.IsDefault)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default)
    {
        var snapshot = await SnapshotAsync(cancellation).ConfigureAwait(false);
        var saved = ReadProfiles(ReadConfig()).GetValueOrDefault(outputId);
        if (!snapshot.Outputs.TryGetValue(outputId, out var output))
            return new(false, null, saved is null ? Text("Linux.Unavailable") : Text("Linux.DisconnectedSaved"))
                { Connection = EffectConnection.Disconnected };
        if (!output.Device.IsAvailable)
            return new(false, null, output.Device.Detail ?? Text("Linux.Unavailable")) { Connection = EffectConnection.Disconnected };
        if (!snapshot.WirePlumber)
            return new(false, null, Text("Linux.WirePlumberInactive")) { Connection = EffectConnection.Disconnected };
        if (saved is not null && output.Device.Channels > 0 && (saved.Output.Channels != output.Device.Channels ||
            output.Positions.Length > 0 && !output.Positions.SequenceEqual(saved.Positions)))
            return new(true, null, Text("Linux.LayoutChanged")) { Connection = EffectConnection.Invalid };
        string? preview = ActiveComparisonToken(outputId);
        if (saved is not null && snapshot.HasFilter(outputId, preview ?? saved.Token))
        {
            string rate = Text("Linux.ProcessingRate", saved.ProcessingRate);
            if (output.Device.SampleRate > 0 && output.Device.SampleRate != saved.ProcessingRate)
                rate = Text("Linux.ProcessingOutputRates", saved.ProcessingRate, output.Device.SampleRate);
            string? link = snapshot.LinkState(outputId, preview ?? saved.Token);
            string detail = Text(link switch
            {
                "active" => "Linux.FilterConnected",
                "paused" => "Linux.FilterPaused",
                _ => "Linux.FilterPending"
            }, rate);
            if (preview is not null) detail = Text("Linux.Comparison") + " " + detail;
            return new(true, saved.Settings, detail)
                { Connection = link is null ? EffectConnection.Pending : EffectConnection.Configured };
        }
        if (!(await UnitLoadedAsync(cancellation).ConfigureAwait(false)))
            return new(false, null, Text("Linux.ServiceUnavailable")) { Connection = EffectConnection.Disconnected };
        return saved is null
            ? new(true, null, Text("Linux.Off")) { Connection = EffectConnection.Disabled }
            : new(true, null, Text("Linux.FilterMissing")) { Connection = EffectConnection.Invalid };
    }

    public async Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputId);
        settings?.Validate();
        await StopComparisonAsync(cancellation).ConfigureAwait(false);
        using var transaction = await LockAsync(cancellation).ConfigureAwait(false);
        var previous = ReadConfig();
        var profiles = ReadProfiles(previous);
        var old = profiles.GetValueOrDefault(outputId);
        if (settings is null && old is null) return;
        var snapshot = await SnapshotAsync(cancellation).ConfigureAwait(false);
        if (!snapshot.WirePlumber || !(await UnitLoadedAsync(cancellation).ConfigureAwait(false)))
            throw new InvalidOperationException(Text("Linux.ServicesRequired"));

        JsonObject? newGraph = null;
        SavedProfile? next = null;
        if (settings is null) profiles.Remove(outputId);
        else
        {
            if (!snapshot.Outputs.TryGetValue(outputId, out var output) || !output.Device.IsAvailable)
                throw new InvalidOperationException(Text("Linux.SelectedUnavailable"));
            int rate = output.Device.SampleRate > 0 ? output.Device.SampleRate : snapshot.GraphRate;
            if (rate <= 0) rate = 48000;
            string token = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new { outputId, settings, rate, output.Positions, output.Device.Channels, output.Device.ChannelMask })));
            if (old?.Token == token && snapshot.HasFilter(outputId, token)) return;
            next = new(output.Device, settings, token, output.Positions, rate);
            newGraph = ParseObject(FilterChain.Build(output.Device with { SampleRate = rate }, settings, token,
                AssetDirectory(token), output.Positions));
            profiles[outputId] = next;
        }

        var updated = ReplaceModule(previous, newGraph, outputId, profiles);
        cancellation.ThrowIfCancellationRequested();
        WriteConfig(updated);
        try
        {
            await ReloadAsync(updated, cancellation).ConfigureAwait(false);
            await VerifyProfilesAsync(profiles, cancellation).ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            try
            {
                WriteConfig(previous);
                await ReloadAsync(previous, CancellationToken.None).ConfigureAwait(false);
                await VerifyProfilesAsync(ReadProfiles(previous), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception recovery)
            {
                throw new AggregateException(Text("Linux.Rollback"), failure, recovery);
            }
            throw;
        }
        if (old is not null && old.Token != next?.Token) RemoveAssets(old.Token);
    }

    private Task VerifyProfilesAsync(Dictionary<string, SavedProfile> profiles, CancellationToken cancellation) =>
        WaitForSnapshotAsync(s => profiles.All(p => s.HasFilter(p.Key, p.Value.Token)) &&
            s.Filters.All(n => profiles.TryGetValue(n.Target, out var saved) && n.Token == saved.Token), cancellation);

    private Task VerifyChangeAsync(string target, string? token, CancellationToken cancellation) =>
        WaitForSnapshotAsync(s => token is not null ? s.HasFilter(target, token) : !s.Filters.Any(n => n.Target == target),
            cancellation);

    private async Task WaitForSnapshotAsync(Func<PipeWireSnapshot, bool> condition, CancellationToken cancellation)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            var snapshot = await SnapshotAsync(cancellation).ConfigureAwait(false);
            if (condition(snapshot))
                return;
            await Task.Delay(150, cancellation).ConfigureAwait(false);
        } while (elapsed.Elapsed < TimeSpan.FromSeconds(4));
        throw new IOException(Text("Linux.Verify"));
    }

    private async Task<PipeWireSnapshot> SnapshotAsync(CancellationToken cancellation) =>
        PipeWireSnapshot.Parse(await command("pw-dump", ["-N"], cancellation).ConfigureAwait(false));

    private async Task<bool> UnitLoadedAsync(CancellationToken cancellation) =>
        (await command("systemctl", ["--user", "show", "--property=LoadState", "--value", Unit], cancellation)
            .ConfigureAwait(false)).Trim() == "loaded";

    private async Task ResetUnitFailureAsync(CancellationToken cancellation)
    {
        string state = (await command("systemctl", ["--user", "show", "--property=ActiveState", "--value", Unit],
            cancellation).ConfigureAwait(false)).Trim();
        if (state != "inactive")
            await command("systemctl", ["--user", "reset-failed", Unit], cancellation).ConfigureAwait(false);
    }

    private async Task ReloadAsync(JsonObject? config, CancellationToken cancellation)
    {
        if (config is not null) await ResetUnitFailureAsync(cancellation).ConfigureAwait(false);
        await command("systemctl", ["--user", config is null ? "stop" : "restart", Unit], cancellation)
            .ConfigureAwait(false);
    }

    internal static JsonObject? ReplaceModule(JsonObject? previous, JsonObject? newGraph, string target,
        Dictionary<string, SavedProfile> profiles)
    {
        if (profiles.Count == 0) return null;
        var root = (JsonObject)(previous ?? newGraph ?? throw new InvalidDataException()).DeepClone();
        var modules = root["context.modules"]!.AsArray();
        for (int i = modules.Count - 1; i >= 0; --i)
            if (modules[i]?["args"]?["capture.props"]?["pro-atmos.target"]?.GetValue<string>() == target)
                modules.RemoveAt(i);
        if (newGraph is not null)
        {
            var filter = newGraph["context.modules"]!.AsArray().Single(node =>
                node?["name"]?.GetValue<string>() == "libpipewire-module-filter-chain");
            modules.Add(filter!.DeepClone());
        }
        root[ProfilesKey] = JsonSerializer.SerializeToNode(profiles);
        return root;
    }

    internal static Dictionary<string, SavedProfile> ReadProfiles(JsonObject? config)
    {
        if (config is null) return new(StringComparer.Ordinal);
        var profiles = config[ProfilesKey]?.Deserialize<Dictionary<string, SavedProfile>>()
            ?? throw new InvalidDataException(Text("Linux.ReadProfiles"));
        foreach (var (id, p) in profiles)
        {
            if (p?.Output is null || p.Output.Id != id || p.Settings is null || p.Positions is null ||
                p.Token is null || p.Token.Length != 64 || !p.Token.All(char.IsAsciiHexDigit) || p.ProcessingRate <= 0)
                throw new InvalidDataException(Text("Linux.CorruptProfile"));
            p.Settings.Validate();
        }
        return profiles;
    }

    private JsonObject? ReadConfig() => File.Exists(configPath) ? ParseObject(File.ReadAllText(configPath)) : null;
    private static JsonObject ParseObject(string value) =>
        JsonNode.Parse(value)?.AsObject() ?? throw new InvalidDataException(Text("Linux.EmptyConfiguration"));

    private void WriteConfig(JsonObject? config)
    {
        if (config is null) { File.Delete(configPath); return; }
        string staged = configPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, config, PipeWireJson);
                stream.Flush(flushToDisk: true);
            }
            ReadProfiles(ParseObject(File.ReadAllText(staged)));
            File.Move(staged, configPath, overwrite: true);
        }
        finally { File.Delete(staged); }
    }

    private async Task<FileStream> LockAsync(CancellationToken cancellation)
    {
        var directory = Path.GetDirectoryName(configPath)!;
        Directory.CreateDirectory(directory);
        var timer = Stopwatch.StartNew();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(directory, "filter.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (timer.Elapsed < TimeSpan.FromSeconds(8))
            { await Task.Delay(100, cancellation).ConfigureAwait(false); }
        }
    }

    private string AssetDirectory(string token) => Path.Combine(Path.GetDirectoryName(configPath)!, "impulses", token);

    private void RemoveAssets(string token)
    {
        if (token.Length != 64 || !token.All(char.IsAsciiHexDigit)) return;
        string directory = AssetDirectory(token);
        try
        {
            if (!Directory.Exists(directory)) return;
            File.Delete(Path.Combine(directory, "room.wav"));
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string ConfigurationDirectory()
    {
        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        return Path.Combine(string.IsNullOrEmpty(xdg) || !Path.IsPathFullyQualified(xdg)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config") : xdg, "pro-atmos");
    }

    private static async Task<string> ExecuteAsync(string program, string[] arguments, CancellationToken cancellation)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try { process.Start(); }
        catch (Win32Exception error)
        { throw new IOException(Text("Linux.LaunchFailed", program), error); }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var errorText = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await Task.WhenAll(output, errorText, process.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException(Text("Linux.ProcessError", program, errorText.Result.Trim(), process.ExitCode));
            return output.Result;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        { throw new TimeoutException(Text("Linux.ProcessTimeout", program)); }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync().ConfigureAwait(false); }
        }
    }

    public void Dispose()
    {
        OutputMonitor? previous;
        lock (subscriptionLock)
        {
            if (disposed) return;
            disposed = true;
            changed = null;
            previous = monitor;
            monitor = null;
        }
        previous?.Dispose();
        EndComparison();
    }
}
