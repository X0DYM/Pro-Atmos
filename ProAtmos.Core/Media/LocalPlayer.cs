using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Media;

public enum MovieMode { Spatial, Stereo, Bypass, Speakers, SpeakerDirect }

public sealed record MovieOutput(string Id, string Name)
{
    public bool IsAsio => Id.StartsWith("asio/", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => Name;
}

internal static partial class LocalPlayer
{
    public static bool IsInstalled => PlayerPackage.IsReady;

    public static Task EnsureInstalledAsync(IProgress<string>? progress, CancellationToken token, bool allowDownload)
        => PlayerPackage.EnsureInstalledAsync(progress, token, allowDownload);

    public static async Task<IReadOnlyList<MovieOutput>> ListOutputsAsync(CancellationToken token = default)
    {
        var start = CreateStartInfo(PlayerPackage.Resolve());
        start.ArgumentList.Add("--audio-device=help");
        using var process = Process.Start(start) ?? throw new IOException(Text("Media.LaunchFailed"));
        using var registration = token.Register(() => { try { process.Kill(); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(token);
        var error = process.StandardError.ReadToEndAsync(token);
        await Task.WhenAll(output, error, process.WaitForExitAsync(token)).ConfigureAwait(false);
        if (process.ExitCode != 0)
            throw new IOException(Text("Media.ScanFailed", process.ExitCode, error.Result.Trim()));

        var devices = new List<MovieOutput> { new("auto", Text("Media.DefaultOutput")) };
        foreach (var line in (output.Result + "\n" + error.Result).Split('\n'))
        {
            var match = DeviceLine().Match(line.Trim());
            if (match.Success && AudioDriver(match.Groups[1].Value) is not null &&
                !devices.Any(device => device.Id == match.Groups[1].Value))
                devices.Add(new(match.Groups[1].Value, match.Groups[2].Value));
        }
        return devices;
    }

    [GeneratedRegex(@"^'((?:wasapi|asio|pipewire|pulse)/.+)' \((.*)\)$")]
    private static partial Regex DeviceLine();

    public static Process Play(string file, string? mpvDeviceId = null, bool exclusive = false,
        Action<string>? log = null, MovieMode mode = MovieMode.Spatial, double bassDb = 0,
        double trebleDb = 0, double crossfeed = 0, double midDb = 0, double gainDb = 0,
        int speakerChannels = 0, int speakerMask = 0)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
            throw new FileNotFoundException(Text("Media.ExistingFile"), file);
        var device = string.IsNullOrWhiteSpace(mpvDeviceId) ? "auto" : mpvDeviceId;
        var driver = AudioDriver(device)
            ?? throw new ArgumentException(Text("Media.SelectOutput"), nameof(mpvDeviceId));
        if (exclusive && driver != "wasapi")
            throw new ArgumentException(Text("Media.WasapiExclusive"), nameof(exclusive));
        var media = PlayerPackage.Resolve();
        var start = CreateStartInfo(media);
        var args = start.ArgumentList;
        args.Add("--ao=" + driver);
        args.Add("--audio-device=" + device);
        if (exclusive) args.Add("--audio-exclusive=yes");
        args.Add("--force-window=yes");
        if (OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("WSL_DISTRO_NAME") is { Length: > 0 } &&
            Environment.GetEnvironmentVariable("DISPLAY") is { Length: > 0 })
            args.Add("--vo=x11");
        args.Add("--msg-level=all=info,ad=v,ao=info");
        bool speakers = mode is MovieMode.Speakers or MovieMode.SpeakerDirect;
        var layout = speakers ? SpeakerPlaybackLayout.FromWindows(speakerChannels, speakerMask) : null;
        var channels = speakers ? "auto-safe" : "stereo";
        if (exclusive && layout is not null) channels = layout.MpvChannels;
        args.Add("--audio-channels=" + channels);
        args.Add("--script=" + Path.Combine(media.Directory, "pro_atmos.lua"));
        switch (mode)
        {
            case MovieMode.Spatial:
                AddRenderer(start, media, "spatial", Path.Combine(media.Directory, "binaural.yaml"));
                break;
            case MovieMode.Speakers:
                if (layout is not null)
                {
                    try
                    {
                        AddRenderer(start, media, "host", layout.WriteConfig(PlayerPackage.SpeakerConfigDirectory));
                        log?.Invoke(Text("Media.SpeakerRenderer", layout.Name));
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        log?.Invoke(Text("Media.SpeakerLayoutUnavailable", error.Message));
                    }
                }
                else
                {
                    log?.Invoke(Text("Media.SpeakerFallback", speakerChannels, speakerMask));
                }
                break;
            case MovieMode.SpeakerDirect:
                log?.Invoke(Text("Media.SpeakerDirect"));
                break;
            case MovieMode.Stereo:
                string chain = StereoFilters(bassDb, trebleDb, crossfeed, midDb, gainDb);
                if (chain.Length > 0) args.Add("--af=lavfi=[" + chain + "]");
                break;
            case MovieMode.Bypass:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
        args.Add("--");
        args.Add(Path.GetFullPath(file));
        var process = new Process { StartInfo = start };
        void Forward(object sender, DataReceivedEventArgs e)
        {
            if (log is null || e.Data is not { Length: > 0 } line) return;
            var status = PlaybackStatus(line);
            if (status is not null) log(status);
        }
        process.OutputDataReceived += Forward;
        process.ErrorDataReceived += Forward;
        try
        {
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            return process;
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    private static string? AudioDriver(string device)
    {
        if (device == "auto") return OperatingSystem.IsWindows() ? "wasapi" : "pipewire,pulse";
        int separator = device.IndexOf('/');
        if (separator <= 0 || separator == device.Length - 1) return null;
        var driver = device[..separator];
        return (OperatingSystem.IsWindows() && driver is ("wasapi" or "asio")) ||
            (OperatingSystem.IsLinux() && driver is ("pipewire" or "pulse")) ? driver : null;
    }

    private static void AddRenderer(ProcessStartInfo start, PlayerPayload media, string channelMode, string config)
    {
        var args = start.ArgumentList;
        args.Add("--ad=orender");
        args.Add("--ad-orender-channel-mode=" + channelMode);
        args.Add("--ad-orender-config=" + config);
        args.Add("--ad-orender-bridge-path=" + string.Join(Path.PathSeparator, media.Bridges.Select(
            bridge => Path.Combine(media.Directory, bridge))));
    }

    private static ProcessStartInfo CreateStartInfo(PlayerPayload media)
    {
        var start = new ProcessStartInfo(media.Executable)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = media.Directory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (OperatingSystem.IsLinux())
            start.Environment["LD_LIBRARY_PATH"] = Path.Combine(media.Directory, "mpv", "usr", "lib");
        foreach (var arg in new[] { "--no-config", "--terminal=yes", "--no-input-terminal", "--no-load-scripts",
            "--no-ytdl", "--no-access-references", "--no-autoload-files", "--no-msg-color", "--term-osd=no",
            "--ad-orender-library=" + media.Renderer })
            start.ArgumentList.Add(arg);
        return start;
    }

    private static string? PlaybackStatus(string line)
    {
        const string profile = "PRO_ATMOS_PROFILE ";
        int at = line.IndexOf(profile, StringComparison.Ordinal);
        if (at >= 0) return Text("Media.TrackProfile", line[(at + profile.Length)..]);
        const string decoder = "[ad] Selected decoder: ";
        if (line.StartsWith(decoder, StringComparison.Ordinal))
            return Text("Media.Decoder", line[decoder.Length..]);
        if (line.StartsWith("AO: [", StringComparison.Ordinal))
            return Text("Media.PlayerOutput", line[4..]);
        if (line.Contains("failed", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("decoding natively", StringComparison.OrdinalIgnoreCase))
            return Text("Media.PlayerMessage", line);
        return null;
    }

    private static string StereoFilters(double bassDb, double trebleDb, double crossfeed, double midDb, double gainDb)
    {
        if (!double.IsFinite(bassDb) || Math.Abs(bassDb) > 12 ||
            !double.IsFinite(midDb) || Math.Abs(midDb) > 12 ||
            !double.IsFinite(trebleDb) || Math.Abs(trebleDb) > 12 ||
            !double.IsFinite(gainDb) || gainDb is < -60 or > 24 ||
            !double.IsFinite(crossfeed) || crossfeed < 0 || crossfeed > 1)
            throw new ArgumentOutOfRangeException(nameof(crossfeed), Text("Media.FilterRanges"));
        static string Number(double n) => n.ToString("0.######", CultureInfo.InvariantCulture);
        var filters = new List<string>();
        if (gainDb != 0) filters.Add($"volume={Number(gainDb)}dB:precision=double");
        if (bassDb != 0) filters.Add($"equalizer=f=125:t=q:w=0.7:g={Number(bassDb)}");
        if (midDb != 0) filters.Add($"equalizer=f=1000:t=q:w=1:g={Number(midDb)}");
        if (trebleDb != 0) filters.Add($"equalizer=f=6000:t=q:w=0.7:g={Number(trebleDb)}");
        if (crossfeed > 0)
        {
            filters.Add("aformat=channel_layouts=stereo");
            filters.Add($"crossfeed=strength={Number(crossfeed)}:range=0.5:level_in=1:level_out=1");
        }
        if (gainDb > 0 || bassDb > 0 || midDb > 0 || trebleDb > 0)
            filters.Add("alimiter=level=0:limit=0.99:latency=1");
        return string.Join(',', filters);
    }
}
