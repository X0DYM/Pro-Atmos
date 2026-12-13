using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProAtmos.Direct;
using ProAtmos.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos;

internal sealed record Preferences(
    string? Output = null,
    bool ExclusivePlayback = false,
    Dictionary<string, DirectEffectSettings>? EffectProfiles = null,
    Dictionary<string, RenderSettings>? DeviceProfiles = null,
    Dictionary<string, bool>? SpeakerOutputs = null,
    Dictionary<string, HeadphoneProfile?>? HeadphoneProfiles = null,
    string[]? DraftOutputs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? UnsyncedVariants = null)
{
    private static readonly string Path = OperatingSystem.IsLinux()
        ? System.IO.Path.Combine(LinuxConfigDirectory(), "pro-atmos", "preferences.json")
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ProAtmos", "preferences.json");

    private static string LinuxConfigDirectory() =>
        Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { } config &&
        System.IO.Path.IsPathFullyQualified(config) ? config :
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

    public static Preferences Load()
    {
        if (!File.Exists(Path))
            return new();
        var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(Path)) ?? new();
        foreach (var settings in saved.EffectProfiles?.Values.AsEnumerable() ?? [])
        {
            if (settings is null)
                throw new InvalidDataException(Text("Core.EmptyProfile"));
            settings.Validate();
        }
        foreach (var profile in saved.HeadphoneProfiles?.Values.AsEnumerable() ?? [])
            profile?.Validate();
        return saved;
    }

    public void Save()
    {
        var content = JsonSerializer.Serialize(this);
        if (File.Exists(Path) && File.ReadAllText(Path) == content)
            return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var staging = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staging, content);
            File.Move(staging, Path, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

}
