using System.Diagnostics;
using NAudio.CoreAudioApi;
using ProAtmos.Audio;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Media;

public static class MoviePlayer
{
    public static bool IsInstalled => LocalPlayer.IsInstalled;

    public static Task EnsureInstalledAsync(IProgress<string>? progress = null, CancellationToken token = default,
        bool allowDownload = false) => LocalPlayer.EnsureInstalledAsync(progress, token, allowDownload);

    public static string WasapiDeviceId(string endpointId)
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(endpointId);
        if (device.DataFlow != DataFlow.Render || device.State != DeviceState.Active)
            throw new InvalidOperationException(Text("Tools.Player.WindowsOutputUnavailable"));
        if (!EndpointIdentity.TryGetGuid(device, out var guid))
            throw new InvalidOperationException(Text("Tools.Player.WindowsOutputIdMissing"));
        return $"wasapi/{guid:B}";
    }

    public static Task<IReadOnlyList<MovieOutput>> ListOutputsAsync(CancellationToken token = default)
        => LocalPlayer.ListOutputsAsync(token);

    public static Process Play(string file, string? mpvDeviceId = null, bool exclusive = false,
        Action<string>? log = null, MovieMode mode = MovieMode.Spatial, double bassDb = 0,
        double trebleDb = 0, double crossfeed = 0, double midDb = 0, double gainDb = 0,
        int speakerChannels = 0, int speakerMask = 0) =>
        LocalPlayer.Play(file, mpvDeviceId, exclusive, log, mode, bassDb, trebleDb, crossfeed, midDb, gainDb,
            speakerChannels, speakerMask);
}
