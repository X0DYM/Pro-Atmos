using System.Diagnostics;
using System.Text.Json.Nodes;
using ProAtmos.Core;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Platform.Linux;

public sealed partial class LinuxAudioPlatform : IAudioHeadphonePreview
{
    private sealed record Comparison(string Target, string OriginalToken, string Token, ComparisonMode Mode,
        string UnitName, string Directory, Process Process, FileStream Lease, HeadphoneAudition? Audition);

    private readonly SemaphoreSlim comparisonGate = new(1);
    private volatile Comparison? comparison;

    internal const string ComparisonGuard = """
        exec 3<&0
        /usr/bin/pipewire -c "$1" </dev/null 3<&- &
        audio=$!
        /usr/bin/cat <&3 >/dev/null &
        owner=$!
        wait -n "$audio" "$owner"
        result=$?
        kill "$audio" "$owner" 2>/dev/null || :
        wait || :
        exit "$result"
        """;

    private string? ActiveComparisonToken(string outputId) =>
        comparison is { } preview && preview.Target == outputId ? preview.Token : null;

    public Task CompareAsync(string outputId, ComparisonMode mode, CancellationToken cancellation = default)
    {
        if (mode is not (ComparisonMode.None or ComparisonMode.WithoutHeadphones or ComparisonMode.WithoutRoom
            or ComparisonMode.WithoutCrossfeed))
            throw new ArgumentOutOfRangeException(nameof(mode));
        return CompareAsync(outputId, mode, null, cancellation);
    }

    public Task CompareHeadphoneCandidateAsync(string outputId, DirectEffectSettings candidate, bool bypass,
        CancellationToken cancellation = default)
    {
        var audition = new HeadphoneAudition(candidate.HeadphoneCorrection, candidate.HeadphoneBassDb, bypass);
        return CompareAsync(outputId, audition.Mode, audition, cancellation);
    }

    private async Task CompareAsync(string outputId, ComparisonMode mode, HeadphoneAudition? audition, CancellationToken cancellation)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputId);
        await comparisonGate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (comparison is { } current)
            {
                if (current.Target == outputId && current.Mode == mode && current.Audition == audition &&
                    (await SnapshotAsync(cancellation).ConfigureAwait(false)).HasFilter(outputId, current.Token)) return;
                await RestoreComparisonAsync().ConfigureAwait(false);
            }
            if (mode == ComparisonMode.None) return;
            var lease = await LockAsync(cancellation).ConfigureAwait(false);
            string? directory = null;
            try
            {
                var previous = ReadConfig();
                var profiles = ReadProfiles(previous);
                if (!profiles.TryGetValue(outputId, out var saved))
                    throw new InvalidOperationException(Text("Linux.ApplyFirst"));
                if (mode == ComparisonMode.WithoutRoom && !saved.Settings.Spatial)
                    throw new InvalidOperationException(Text("Linux.RoomOff"));
                if (mode == ComparisonMode.WithoutCrossfeed && (!saved.Settings.Crossfeed || saved.ProcessingRate <= 1400))
                    throw new InvalidOperationException(Text("Linux.CrossfeedOff"));
                if (mode == ComparisonMode.WithoutHeadphones && !saved.Settings.HasHeadphoneTuning)
                    throw new InvalidOperationException(Text("Linux.ApplyCorrectionFirst"));
                var snapshot = await SnapshotAsync(cancellation).ConfigureAwait(false);
                if (!snapshot.Outputs.ContainsKey(outputId) || !snapshot.HasFilter(outputId, saved.Token))
                    throw new InvalidOperationException(Text("Linux.FilterUnavailable"));
                if ((await command("systemctl", ["--user", "is-active", Unit], cancellation)
                    .ConfigureAwait(false)).Trim() != "active")
                    throw new InvalidOperationException(Text("Linux.StartFilter"));
                string runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "";
                if (!OperatingSystem.IsLinux() || !Path.IsPathFullyQualified(runtime) || !Directory.Exists(runtime))
                    throw new IOException(Text("Linux.RuntimeDir"));
                string token = "pro-atmos-preview-" + Guid.NewGuid().ToString("N");
                directory = Path.Combine(runtime, token);
                Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var graph = BuildComparisonGraph(previous!, profiles, saved, mode, token, directory, audition);
                string config = Path.Combine(directory, "preview.conf");
                await File.WriteAllTextAsync(config, graph.ToJsonString(PipeWireJson),
                    cancellation).ConfigureAwait(false);
                string unitName = token + ".service";
                var start = GuardStartInfo(token, config);
                await ResetUnitFailureAsync(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                var process = Process.Start(start) ?? throw new IOException(Text("Linux.PreviewLaunch"));
                comparison = new(outputId, saved.Token, token, mode, unitName, directory, process, lease, audition);
                _ = ReleaseExpiredComparisonAsync(comparison);
            }
            catch
            {
                lease.Dispose();
                if (directory is not null) RemovePreviewDirectory(directory);
                throw;
            }
            try
            {
                await VerifyChangeAsync(outputId, comparison.Token, cancellation).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                try { await RestoreComparisonAsync().ConfigureAwait(false); }
                catch (Exception recovery) { throw new AggregateException(failure, recovery); }
                throw;
            }
        }
        finally { comparisonGate.Release(); }
    }

    internal static JsonObject BuildComparisonGraph(JsonObject previous, Dictionary<string, SavedProfile> profiles,
        SavedProfile saved, ComparisonMode mode, string token, string directory, HeadphoneAudition? audition = null)
    {
        if (audition is not null && (saved.Output.Channels != 2 || !saved.Positions.Contains("FL") || !saved.Positions.Contains("FR")))
            throw new NotSupportedException(Text("Effects.PreviewStereo"));
        var settings = audition?.Overlay(saved.Settings) ?? saved.Settings;
        var graph = ParseObject(FilterChain.Build(saved.Output with { SampleRate = saved.ProcessingRate },
            settings, token, directory, saved.Positions, mode));
        return ReplaceModule(previous, graph, saved.Output.Id, profiles)!;
    }

    private static ProcessStartInfo GuardStartInfo(string runtimeName, string config)
    {
        var start = new ProcessStartInfo("systemd-run") { UseShellExecute = false, RedirectStandardInput = true };
        foreach (var argument in new[]
        {
            "--user", "--pipe", "--wait", "--collect", "--quiet", "--expand-environment=no", "--unit=" + runtimeName,
            "--property=Conflicts=" + Unit, "--property=After=" + Unit,
            "--property=RuntimeDirectory=" + runtimeName, "--property=RuntimeDirectoryMode=0700",
            "--property=TimeoutStopSec=3s", "--property=ExecStopPost=/usr/bin/systemctl --user --no-block start " + Unit,
            "/bin/bash", "-c", ComparisonGuard, "pro-atmos-preview", config
        }) start.ArgumentList.Add(argument);
        return start;
    }

    private async Task StopComparisonAsync(CancellationToken cancellation)
    {
        await comparisonGate.WaitAsync(cancellation).ConfigureAwait(false);
        try { await RestoreComparisonAsync().ConfigureAwait(false); }
        finally { comparisonGate.Release(); }
    }

    private async Task ReleaseExpiredComparisonAsync(Comparison active)
    {
        await active.Process.WaitForExitAsync().ConfigureAwait(false);
        await comparisonGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!ReferenceEquals(comparison, active)) return;
            ReleaseComparison(active);
        }
        finally { comparisonGate.Release(); }
    }

    private async Task RestoreComparisonAsync()
    {
        if (comparison is not { } current) return;
        try
        {
            current.Process.StandardInput.Close();
            try { await current.Process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false); }
            catch (TimeoutException)
            {
                await command("systemctl", ["--user", "stop", current.UnitName], CancellationToken.None)
                    .ConfigureAwait(false);
            }
            await VerifyChangeAsync(current.Target, current.OriginalToken, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            ReleaseComparison(current);
        }
    }

    private void ReleaseComparison(Comparison current)
    {
        comparison = null;
        current.Lease.Dispose();
        current.Process.Dispose();
        RemovePreviewDirectory(current.Directory);
    }

    private static void RemovePreviewDirectory(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            foreach (string name in new[] { "room.wav", "preview.conf" }) File.Delete(Path.Combine(directory, name));
            if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
        }
        catch (DirectoryNotFoundException) { }
    }

    private void EndComparison() => StopComparisonAsync(CancellationToken.None).GetAwaiter().GetResult();
}
