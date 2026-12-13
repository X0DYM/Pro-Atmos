using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using ProAtmos.Audio;
using ProAtmos.Core;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

internal enum EffectPreview { None, WithoutHeadphones, WithoutRoom, HeadphoneCandidate, WithoutCrossfeed }

internal static partial class DirectWindowsEffect
{
    private const string ManagedFile = "pro-atmos-effect.txt";
    private const string Marker = "# Pro-Atmos managed endpoint effect";
    private const string Include = "Include: " + ManagedFile;
    private const string ProfileMetadata = "# Pro-Atmos profiles ";

    private sealed record EndpointProfile(Guid Guid, int SampleRate, DirectEffectSettings Settings, int Version = 2,
        int ChannelMask = 0, int PreviewProcessId = 0, long PreviewStartedUtcTicks = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PreviewWithoutRoom = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OwnerSid = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeadphoneAudition? Audition = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PreviewWithoutCrossfeed = false)
    {
        [JsonIgnore]
        public EffectPreview Preview => PreviewProcessId <= 0 ? EffectPreview.None :
            Audition is not null ? EffectPreview.HeadphoneCandidate :
            PreviewWithoutRoom ? EffectPreview.WithoutRoom :
            PreviewWithoutCrossfeed ? EffectPreview.WithoutCrossfeed : EffectPreview.WithoutHeadphones;
    }

    public static string? InstallDirectory()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\EqualizerAPO");
        var known = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO");
        var directory = key?.GetValue("InstallPath") as string;
        if (directory is null || !Path.IsPathFullyQualified(directory))
            directory = known;
        var full = Path.GetFullPath(directory);
        return File.Exists(Path.Combine(full, "DeviceSelector.exe")) || File.Exists(Path.Combine(full, "Configurator.exe"))
            ? full : null;
    }

    public static (DirectEffectSettings Settings, EffectPreview Preview)? ReadApplied(string endpointId)
    {
        if (!EndpointIdentity.TryGetGuid(endpointId, out var guid) || InstallDirectory() is not { } install)
            return null;
        try
        {
            var profile = ReadProfileStrict(ConfigDirectory(install), guid);
            return profile is null ? null : (profile.Settings, profile.Preview);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static DirectEffectSettings? ReadSettings(string endpointId) => ReadApplied(endpointId)?.Settings;

    internal static DirectEffectSettings? ReadSettingsStrict(string configDirectory, Guid outputGuid) =>
        ReadProfileStrict(configDirectory, outputGuid)?.Settings;

    private static EndpointProfile? ReadProfileStrict(string configDirectory, Guid outputGuid)
    {
        int includes = File.ReadLines(Path.Combine(configDirectory, RootConfigFile)).Count(IsManagedInclude);
        if (includes == 0) return null;
        if (includes != 1) throw new InvalidDataException(Text("Apo.DuplicateInclude"));

        var lines = File.ReadAllLines(Path.Combine(configDirectory, ManagedFile));
        var profiles = ParseProfiles(lines);
        if (lines.Length >= 2 && lines[1].StartsWith(ProfileMetadata, StringComparison.Ordinal))
        {
            var commands = new StringBuilder();
            AppendCommands(commands, profiles.OrderBy(profile => profile.Guid));
            static IEnumerable<string> Active(IEnumerable<string> source) =>
                source.Select(line => line.Trim()).Where(line => line.Length != 0 && !line.StartsWith('#'));
            if (!Active(lines.Skip(2)).SequenceEqual(Active(commands.ToString().Split('\n')), StringComparer.Ordinal))
                throw new InvalidDataException(Text("Apo.CommandMismatch"));
        }

        var profile = profiles.FirstOrDefault(item => item.Guid == outputGuid);
        if (profile is { Version: >= 2, Settings.Spatial: true, Preview: not EffectPreview.WithoutRoom })
        {
            bool adjustable = IsAdjustable(profile.Settings);
            string assets = HeadphoneApoProfile.AssetDirectory(profile.SampleRate, profile.Settings.RoomStyle, adjustable);
            if (!HeadphoneApoProfile.HasCompleteAssets(Path.Combine(configDirectory, assets), profile.SampleRate, adjustable))
                throw new InvalidDataException(Text("Apo.IncompleteProfile"));
        }
        return profile;
    }

    public static bool IsAnyConfigured() => ReadManagedProfiles().Length != 0;

    public static bool IsOutdated(string endpointId) =>
        EndpointIdentity.TryGetGuid(endpointId, out var guid)
        && ReadManagedProfiles().Any(profile => profile.Guid == guid && profile.Version == 1);

    public static bool UpgradeConfigured()
    {
        var oldProfiles = ReadManagedProfiles().Where(profile => profile.Version == 1).ToArray();
        if (oldProfiles.Length == 0)
            return false;
        using var devices = new MMDeviceEnumerator();
        bool changed = false;
        foreach (var endpoint in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (endpoint)
            {
                if (!EndpointIdentity.TryGetGuid(endpoint.ID, out var guid))
                    continue;
                var legacy = oldProfiles.FirstOrDefault(profile => profile.Guid == guid);
                if (legacy is not null)
                {
                    Apply(endpoint.ID, legacy.Settings);
                    changed = true;
                }
            }
        }
        return changed;
    }

    private static EndpointProfile[] ReadManagedProfiles()
    {
        var directory = InstallDirectory();
        if (directory is null)
            return [];
        try
        {
            return ReadManagedProfiles(ConfigDirectory(directory));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static EndpointProfile[] ReadManagedProfiles(string configDirectory) =>
        File.ReadLines(Path.Combine(configDirectory, "config.txt")).Any(IsManagedInclude)
            ? ParseProfiles(Path.Combine(configDirectory, ManagedFile)) : [];

    public static void ChooseDevice()
    {
        var directory = InstallDirectory() ?? throw new InvalidOperationException(Text("Apo.InstallFirst"));
        var selector = Path.Combine(directory, "DeviceSelector.exe");
        if (!File.Exists(selector))
            selector = Path.Combine(directory, "Configurator.exe");
        using var process = Process.Start(new ProcessStartInfo(selector) { UseShellExecute = true });
    }

    public static bool Apply(string endpointId, DirectEffectSettings settings, bool compareWithoutCorrection = false,
        bool compareWithoutRoom = false, bool requireEnabled = false, HeadphoneAudition? audition = null,
        bool compareWithoutCrossfeed = false)
    {
        settings.Validate();
        if (compareWithoutCorrection && (compareWithoutRoom || compareWithoutCrossfeed) ||
            compareWithoutRoom && compareWithoutCrossfeed ||
            audition is not null && (compareWithoutCorrection || compareWithoutRoom || compareWithoutCrossfeed))
            throw new ArgumentException(Text("Apo.OneEffect"));
        var directory = InstallDirectory() ?? throw new InvalidOperationException(Text("Apo.InstallFirst"));
        var attachment = DirectEffectProbe.ReadAttachment(endpointId);
        if (attachment.DeviceGuid is not { } guid)
            throw new ArgumentException(Text("Apo.OutputUnavailable"), nameof(endpointId));
        using var devices = new MMDeviceEnumerator();
        using var endpoint = devices.GetDevice(endpointId);
        if (endpoint.DataFlow != DataFlow.Render)
            throw new InvalidOperationException(Text("Apo.SelectOutput"));
        using var client = endpoint.AudioClient;
        var format = new PcmFormat(client.MixFormat);
        int channelMask = KnownChannelMask(format);
        if (audition is not null && channelMask != 3)
            throw new NotSupportedException(Text("Effects.PreviewStereo"));
        if ((settings.Spatial || settings.Crossfeed) && format.Channels != 2)
            throw new NotSupportedException(Text("Apo.StereoOnly"));
        if (attachment.EqualizerPostMixAttached is not true)
            throw new InvalidOperationException(Text("Apo.AttachFirst"));
        if (attachment.EnhancementsDisabled == true)
            throw new InvalidOperationException(Text("Apo.EnhancementsOff"));

        var config = ConfigDirectory(directory);
        bool roomPreview = compareWithoutRoom && settings.Spatial;
        if (compareWithoutCrossfeed && (!settings.Crossfeed || format.SampleRate <= 1400 || channelMask != 3))
            throw new InvalidOperationException(Text("Windows.EffectInactive"));
        using var owner = roomPreview || compareWithoutCrossfeed || audition is not null ||
            compareWithoutCorrection && settings.HasHeadphoneTuning
            ? Process.GetCurrentProcess() : null;
        using var identity = owner is null && !requireEnabled ? WindowsIdentity.GetCurrent() : null;
        return UpdateConfig(config, guid, format.SampleRate, settings, channelMask,
            owner?.Id ?? 0, owner?.StartTime.ToUniversalTime().Ticks ?? 0, roomPreview,
            requireEnabled || owner is not null, identity?.User?.Value, audition, compareWithoutCrossfeed);
    }

    private static int KnownChannelMask(PcmFormat format)
    {
        int mask = format.ChannelMask == 0 && format.Channels == 2 ? 3 : format.ChannelMask;
        return BitOperations.PopCount((uint)mask) == format.Channels ? mask : 0;
    }

    public static bool RefreshChangedLayout(string endpointId)
    {
        var install = InstallDirectory();
        if (install is null || !EndpointIdentity.TryGetGuid(endpointId, out var guid))
            return false;
        var directory = ConfigDirectory(install);
        if (!File.Exists(Path.Combine(directory, ManagedFile)))
            return false;
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDevice(endpointId);
        if (device.State != DeviceState.Active || device.DataFlow != DataFlow.Render)
            return false;
        using var client = device.AudioClient;
        var format = new PcmFormat(client.MixFormat);
        return RefreshConfigLayout(directory, guid, format.SampleRate, KnownChannelMask(format));
    }

    internal static bool RefreshConfigLayout(string directory, Guid guid, int sampleRate, int channelMask)
    {
        using var transaction = LockProfile(directory);
        string main = Path.Combine(directory, "config.txt"), managed = Path.Combine(directory, ManagedFile);
        if (!File.Exists(managed) || !File.Exists(main) || !File.ReadLines(main).Any(IsManagedInclude))
            return false;
        var profiles = ParseProfiles(managed).ToList();
        int index = profiles.FindIndex(item => item.Guid == guid);
        if (index < 0 || profiles[index] is not { Version: >= 2 } profile)
            return false;
        bool channelChange = channelMask != profile.ChannelMask &&
            (profile.Audition is not null || profile.Settings.HasHeadphoneTuning ||
             profile.Settings.Bands?.Any(b => b.IsActive && b.Channel != EqChannel.All) == true);
        bool rateChange = sampleRate != profile.SampleRate &&
            (profile.Settings.Spatial || profile.Audition is not null || profile.Settings.HasHeadphoneTuning ||
             profile.Settings.GetBands().Any(b => b.IsActive));
        bool clearPreview = IsPreviewOrphaned(profile) || channelMask != 3 && profile.Preview != EffectPreview.None ||
            profile.PreviewWithoutCrossfeed && sampleRate <= 1400;
        bool rebuiltAssets = profile.Settings.Spatial && EnsureSpatialAssets(directory, sampleRate, profile.Settings);
        if (!channelChange && !rateChange && !clearPreview && !rebuiltAssets)
            return false;
        profiles[index] = profile with { SampleRate = sampleRate, ChannelMask = channelMask,
            PreviewProcessId = clearPreview ? 0 : profile.PreviewProcessId,
            PreviewStartedUtcTicks = clearPreview ? 0 : profile.PreviewStartedUtcTicks,
            PreviewWithoutRoom = !clearPreview && profile.PreviewWithoutRoom,
            PreviewWithoutCrossfeed = !clearPreview && profile.PreviewWithoutCrossfeed,
            Audition = clearPreview ? null : profile.Audition };
        WriteAtomic(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles)));
        return true;
    }

    public static void RestorePreview(string endpointId)
    {
        var install = InstallDirectory();
        if (install is not null && EndpointIdentity.TryGetGuid(endpointId, out var guid))
            RestorePreview(ConfigDirectory(install), guid);
    }

    internal static bool RestorePreview(string directory, Guid guid)
    {
        using var transaction = LockProfile(directory);
        string main = Path.Combine(directory, "config.txt"), managed = Path.Combine(directory, ManagedFile);
        if (!File.Exists(managed) || !File.Exists(main) || !File.ReadLines(main).Any(IsManagedInclude))
            return false;
        var profiles = ParseProfiles(managed).ToList();
        int index = profiles.FindIndex(item => item.Guid == guid && item.Preview != EffectPreview.None);
        if (index < 0)
            return false;
        profiles[index] = profiles[index] with
        {
            PreviewProcessId = 0, PreviewStartedUtcTicks = 0,
            PreviewWithoutRoom = false, PreviewWithoutCrossfeed = false, Audition = null
        };
        WriteAtomic(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles)));
        return true;
    }

    public static void DisableConfigured(string endpointId)
    {
        if (!EndpointIdentity.TryGetGuid(endpointId, out var guid))
            throw new InvalidOperationException(Text("Apo.DisableUnavailable"));
        var install = InstallDirectory() ?? throw new InvalidOperationException(Text("Apo.ComponentUnavailable"));
        UpdateConfig(ConfigDirectory(install), guid, 0, null);
    }

    public static void DisableConfigured()
    {
        var install = InstallDirectory();
        if (install is null)
            return;
        var directory = ConfigDirectory(install);
        var path = Path.Combine(directory, ManagedFile);
        if (File.Exists(path))
        {
            using var transaction = LockProfile(directory);
            if (File.ReadLines(path).FirstOrDefault() == Marker)
                WriteAtomic(path, Encoding.UTF8.GetBytes(Marker + "\r\n"));
        }
    }

    internal static bool UpdateConfig(string directory, Guid endpointGuid, int sampleRate, DirectEffectSettings? settings,
        int channelMask = 0, int previewProcessId = 0, long previewStartedUtcTicks = 0,
        bool previewWithoutRoom = false, bool requireEnabled = false, string? ownerSid = null,
        HeadphoneAudition? audition = null, bool previewWithoutCrossfeed = false)
    {
        settings?.Validate();
        if (previewWithoutCrossfeed && (settings is null || previewProcessId <= 0 || previewWithoutRoom || audition is not null))
            throw new ArgumentException(Text("Apo.OneEffect"));
        using var transaction = LockProfile(directory);
        var main = Path.Combine(directory, "config.txt");
        var managed = Path.Combine(directory, ManagedFile);
        var profiles = File.Exists(managed) ? ParseProfiles(managed).ToList() : [];
        if (settings is null)
        {
            if (profiles.RemoveAll(profile => profile.Guid == endpointGuid) != 0)
            {
                WriteAtomic(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles)));
                return true;
            }
            return false;
        }

        if (requireEnabled && (!File.Exists(main) || !profiles.Any(profile => profile.Guid == endpointGuid)))
            return false;
        var original = File.ReadAllBytes(main);
        var (encoding, bom) = TextEncoding(original);
        var text = encoding.GetString(original.AsSpan(bom));
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var containsInclude = lines.Any(IsManagedInclude);
        if (requireEnabled && !containsInclude)
            return false;
        var previous = profiles.FirstOrDefault(profile => profile.Guid == endpointGuid);
        if (audition is not null || requireEnabled && previewProcessId > 0)
        {
            if (previous is null || previewProcessId <= 0 || !containsInclude || channelMask != 3)
                return false;
            settings = previous.Settings;
            audition?.Overlay(settings).Validate();
            if (audition is null && !previewWithoutCrossfeed &&
                !(previewWithoutRoom ? settings.Spatial : settings.HasHeadphoneTuning))
                return false;
        }
        if (previewWithoutCrossfeed && (!settings.Crossfeed || sampleRate <= 1400 || channelMask != 3))
            return false;
        if (containsInclude)
            profiles.RemoveAll(profile => profile.Guid == endpointGuid);
        else
            profiles.Clear();

        if (sampleRate is < 1000 or > 1_536_000)
            throw new NotSupportedException(Text("Apo.MixerRate"));
        if (settings.Spatial && (!requireEnabled || previous is not { Settings.Spatial: true } ||
            previous.SampleRate != sampleRate || previous.Settings.RoomStyle != settings.RoomStyle ||
            IsAdjustable(previous.Settings) != IsAdjustable(settings)))
            EnsureSpatialAssets(directory, sampleRate, settings);
        profiles.Add(new(endpointGuid, sampleRate, settings, Version: 3, ChannelMask: channelMask,
            PreviewProcessId: previewProcessId, PreviewStartedUtcTicks: previewStartedUtcTicks,
            PreviewWithoutRoom: previewWithoutRoom, OwnerSid: ownerSid ?? previous?.OwnerSid, Audition: audition,
            PreviewWithoutCrossfeed: previewWithoutCrossfeed));

        WriteAtomic(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles)));
        if (!containsInclude)
        {
            var insertion = encoding.GetBytes((text.EndsWith('\n') ? "" : "\r\n")
                + "Device: all\r\n" + Include + "\r\n");
            if (!File.ReadAllBytes(main).AsSpan().SequenceEqual(original))
                throw new IOException(Text("Apo.ConcurrentConfig"));
            WriteAtomic(main, [.. original, .. insertion]);
        }
        return true;
    }

    private static FileStream LockProfile(string directory)
    {
        string path = Path.Combine(directory, "pro-atmos-profile.lock");
        for (int attempt = 0; ; ++attempt)
        {
            try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when (attempt < 10 && (error.HResult & 0xFFFF) == 32)
            {
                Thread.Sleep(20);
            }
        }
    }

    private static bool IsPreviewOrphaned(EndpointProfile profile)
    {
        if (profile.PreviewProcessId == 0)
            return false;
        try
        {
            using var owner = Process.GetProcessById(profile.PreviewProcessId);
            return owner.HasExited || owner.StartTime.ToUniversalTime().Ticks != profile.PreviewStartedUtcTicks;
        }
        catch (ArgumentException) { return true; }
        catch (InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private static bool IsAdjustable(DirectEffectSettings settings) =>
        settings.DepthPercent != 50 || settings.RoomStyle == RoomStyle.Wide;

    private static bool EnsureSpatialAssets(string directory, int sampleRate, DirectEffectSettings settings)
    {
        bool adjustable = IsAdjustable(settings);
        string assets = Path.Combine(directory, HeadphoneApoProfile.AssetDirectory(sampleRate, settings.RoomStyle, adjustable));
        if (HeadphoneApoProfile.HasCompleteAssets(assets, sampleRate, adjustable))
            return false;
        var staging = TemporaryPath(directory);
        Directory.CreateDirectory(staging);
        try
        {
            if (adjustable)
                HeadphoneApoProfile.WriteAdjustableProfile(staging, sampleRate, settings.RoomStyle);
            else
                HeadphoneApoProfile.WriteProfile(staging, sampleRate);
            if (!HeadphoneApoProfile.HasCompleteAssets(staging, sampleRate, adjustable))
                throw new IOException(Text("Apo.IncompleteProfile"));
            if (!Directory.Exists(assets))
                Directory.Move(staging, assets);
            else
            {
                foreach (string file in Directory.EnumerateFiles(staging, "*.wav"))
                    File.Move(file, Path.Combine(assets, Path.GetFileName(file)), overwrite: true);
                File.Move(Path.Combine(staging, HeadphoneApoProfile.FileName),
                    Path.Combine(assets, HeadphoneApoProfile.FileName), overwrite: true);
            }
            return true;
        }
        finally
        {
            if (Directory.Exists(staging))
            {
                foreach (var file in Directory.EnumerateFiles(staging))
                    File.Delete(file);
                Directory.Delete(staging);
            }
        }
    }

    private static EndpointProfile[] ParseProfiles(string path) => ParseProfiles(File.ReadLines(path).Take(4).ToArray());

    private static EndpointProfile[] ParseProfiles(string[] lines)
    {
        if (lines.FirstOrDefault() != Marker)
            throw new IOException(Text("Apo.ConfigExists"));
        if (lines.Length == 1)
            return [];
        if (lines[1].StartsWith(ProfileMetadata, StringComparison.Ordinal))
        {
            try
            {
                var profiles = JsonSerializer.Deserialize<EndpointProfile[]>(lines[1].AsSpan(ProfileMetadata.Length))
                    ?? throw new JsonException();
                foreach (var profile in profiles)
                {
                    if (profile is null || profile.Settings is null || profile.SampleRate is < 1000 or > 1_536_000 ||
                        profile.Version is not (1 or 2 or 3) || profile.Guid == Guid.Empty || profile.ChannelMask < 0)
                        throw new JsonException();
                    profile.Settings.Validate();
                    if (profile.PreviewWithoutCrossfeed && (profile.PreviewProcessId <= 0 || profile.PreviewWithoutRoom ||
                        profile.Audition is not null || !profile.Settings.Crossfeed || profile.ChannelMask != 3 || profile.SampleRate <= 1400))
                        throw new JsonException();
                    if (profile.Audition is { } audition)
                    {
                        if (profile.PreviewProcessId <= 0 || profile.PreviewWithoutRoom)
                            throw new JsonException();
                        audition.Overlay(profile.Settings).Validate();
                    }
                }
                if (profiles.Select(profile => profile.Guid).Distinct().Count() != profiles.Length)
                    throw new JsonException();
                return profiles;
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            {
                throw new InvalidDataException(Text("Apo.BadProfile"), error);
            }
        }
        if (lines.Length >= 3 && lines[1].StartsWith("Device: ", StringComparison.Ordinal) &&
            Guid.TryParse(lines[1].AsSpan(8), out var guid))
        {
            for (int version = 1; version <= 2; version++)
            {
                string prefix = $"Include: pro-atmos-v{version}-";
                string suffix = "\\" + HeadphoneApoProfile.FileName;
                if (lines[2].StartsWith(prefix, StringComparison.Ordinal) &&
                    lines[2].EndsWith(suffix, StringComparison.Ordinal) &&
                    int.TryParse(lines[2].AsSpan(prefix.Length, lines[2].Length - prefix.Length - suffix.Length),
                        NumberStyles.None, CultureInfo.InvariantCulture, out int rate) && rate is >= 1000 and <= 1_536_000)
                    return [new(guid, rate, new DirectEffectSettings(), version)];
            }
        }
        throw new InvalidDataException(Text("Apo.UnknownProfile"));
    }

    private static string FormatProfiles(List<EndpointProfile> profiles)
    {
        var output = new StringBuilder().AppendLine(Marker);
        if (profiles.Count == 0)
            return output.ToString();

        profiles.Sort((first, second) => first.Guid.CompareTo(second.Guid));
        output.Append(ProfileMetadata).AppendLine(JsonSerializer.Serialize(profiles));
        AppendCommands(output, profiles);
        return output.ToString();
    }

    private static void AppendCommands(StringBuilder output, IEnumerable<EndpointProfile> profiles)
    {
        foreach (var profile in profiles)
        {
            var settings = profile.Audition?.Overlay(profile.Settings) ?? profile.Settings;
            double inputGainDb = settings.UsePostProcessingGain ? 0 : settings.GainDb;
            ComparisonMode comparison = profile.Audition?.Mode ??
                (profile.Preview == EffectPreview.WithoutHeadphones ? ComparisonMode.WithoutHeadphones : ComparisonMode.None);
            bool bypassHeadphones = comparison is ComparisonMode.WithoutHeadphones or ComparisonMode.WithoutHeadphoneCandidate;
            output.AppendLine($"Device: {profile.Guid:B}").AppendLine("Stage: post-mix").AppendLine("Channel: all");
            if (settings.HasHeadphoneTuning)
                HeadphoneEqPlan.AppendInput(output, settings, profile.SampleRate, profile.ChannelMask, inputGainDb, comparison);
            else
            {
                if (inputGainDb != 0)
                    output.AppendLine(Invariant($"Preamp: {inputGainDb} dB"));
                if (settings.UseLegacyHeadroom && settings.QuickBands is null && settings.Bands is not { Length: > 0 })
                {
                    AppendBand(output, 125, 0.7, settings.BassDb);
                    AppendBand(output, 1000, 1, settings.MidDb);
                    AppendBand(output, 6000, 0.7, settings.TrebleDb);
                }
                else
                    ApoEqualizer.Append(output, settings, profile.SampleRate, profile.ChannelMask);
            }
            AppendSpatial(output, profile, settings, inputGainDb);
            if (settings.HasHeadphoneTuning && !bypassHeadphones)
                HeadphoneEqPlan.AppendOutput(output, settings, profile.ChannelMask);
            if (settings.UsePostProcessingGain && settings.GainDb != 0)
                output.AppendLine("Channel: all").AppendLine(Invariant($"Preamp: {settings.GainDb} dB"));
        }
        output.AppendLine("Device: all");
    }

    private static void AppendSpatial(StringBuilder output, EndpointProfile profile, DirectEffectSettings settings, double inputGainDb)
    {
        if (settings.Spatial)
        {
            if (profile.Preview == EffectPreview.WithoutRoom)
            {
                double trim = RoomComparison.BypassTrimDb(profile.SampleRate, settings.DepthPercent, settings.RoomStyle);
                if (!settings.HasHeadphoneTuning)
                {
                    if (settings.RoomStyle == RoomStyle.Wide)
                        trim -= WideHeadroomDb(inputGainDb);
                    trim = Math.Min(trim, -Math.Max(0, inputGainDb));
                }
                AppendStereoTrim(output, profile.SampleRate, trim);
            }
            else if (IsAdjustable(settings))
            {
                if (settings.RoomStyle == RoomStyle.Wide && !settings.HasHeadphoneTuning)
                    AppendStereoTrim(output, profile.SampleRate, -WideHeadroomDb(inputGainDb));
                HeadphoneApoProfile.AppendAdjustable(output, profile.SampleRate, settings.DepthPercent,
                    settings.RoomStyle);
            }
            else
                output.AppendLine(Invariant($"Include: pro-atmos-v{Math.Min(profile.Version, 2)}-{profile.SampleRate}\\{HeadphoneApoProfile.FileName}"));
        }
        if (settings.Crossfeed)
            AppendCrossfeed(output, profile.PreviewWithoutCrossfeed);
    }

    private static double WideHeadroomDb(double gainDb) => Math.Max(0, gainDb - 1);

    private static void AppendStereoTrim(StringBuilder output, int sampleRate, double trimDb)
    {
        if (trimDb == 0)
            return;
        output.AppendLine(Invariant($"If: sampleRate == {sampleRate} and inputChannelCount == 2 and outputChannelCount == 2"))
            .AppendLine(Invariant($"Preamp: {trimDb:0.0000} dB"))
            .AppendLine("EndIf:");
    }

    private static void AppendBand(StringBuilder output, int frequency, double q, double gain)
    {
        if (gain == 0)
            return;
        output.AppendLine(Invariant($"If: sampleRate > {frequency * 2}"));
        if (gain > 0)
            output.AppendLine(Invariant($"Preamp: {-gain} dB"));
        output.AppendLine(Invariant($"Filter: ON PK Fc {frequency} Hz Gain {gain} dB Q {q}"));
        output.AppendLine("EndIf:");
    }

    private static void AppendCrossfeed(StringBuilder output, bool bypass)
    {
        output.AppendLine("If: inputChannelCount == 2 and outputChannelCount == 2 and sampleRate > 1400")
            .AppendLine("Preamp: -2.7 dB");
        if (!bypass)
            output.AppendLine("Copy: PROATMOSDIFF=R+-1*L")
                .AppendLine("Channel: PROATMOSDIFF")
                .AppendLine("Filter: ON LPQ Fc 700 Hz Q 0.5")
                .AppendLine("Delay: 0.25 ms")
                .AppendLine("Copy: L=L+0.18*PROATMOSDIFF R=R+-0.18*PROATMOSDIFF")
                .AppendLine("Channel: all");
        output.AppendLine("EndIf:");
    }

    private static string Invariant(FormattableString value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool IsManagedInclude(string line) =>
        string.Equals(line.Trim(), Include, StringComparison.OrdinalIgnoreCase);

    internal static string ConfigDirectory(string installDirectory)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = machine.OpenSubKey(@"SOFTWARE\EqualizerAPO");
        return key?.GetValue("ConfigPath") is string path && Path.IsPathFullyQualified(path)
            ? Path.GetFullPath(path) : Path.Combine(installDirectory, "config");
    }

    private static (Encoding Encoding, int Bom) TextEncoding(ReadOnlySpan<byte> original)
    {
        if (original.StartsWith(new byte[] { 0xff, 0xfe }))
            return (Encoding.Unicode, 2);
        if (original.StartsWith(new byte[] { 0xfe, 0xff }))
            return (Encoding.BigEndianUnicode, 2);
        return (Encoding.UTF8, original.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }) ? 3 : 0);
    }

    private static string TemporaryPath(string directory) =>
        Path.Combine(directory, $".pro-atmos-{Guid.NewGuid():N}.tmp");

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var staging = TemporaryPath(Path.GetDirectoryName(path)!);
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
