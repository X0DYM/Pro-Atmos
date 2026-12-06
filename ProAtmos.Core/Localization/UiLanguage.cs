using System.Globalization;
using System.Text.Json;

namespace ProAtmos.Localization;

public static class UiLanguage
{
    public sealed record Option(string Code, string Name);

    public static IReadOnlyList<Option> Options { get; } = Array.AsReadOnly(new[]
    {
        new Option("en-US", "English"),
        new Option("ru-RU", "Русский"),
        new Option("zh-Hans", "简体中文")
    });

    private static readonly Lazy<Dictionary<string, string[]>> Catalog = new(LoadCatalog);
    private static readonly string SystemLanguage = Match(CultureInfo.CurrentUICulture.Name);
    private static CultureInfo culture = CultureInfo.GetCultureInfo(SystemLanguage);

    public static CultureInfo Culture => Volatile.Read(ref culture);
    public static string Language => Culture.Name;
    public static string SystemDefault => SystemLanguage;
    public static event Action? Changed;

    public static string PreferenceFile
    {
        get
        {
            if (!OperatingSystem.IsLinux())
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "ProAtmos", "user-interface.json");
            string directory = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { } config &&
                Path.IsPathFullyQualified(config) ? config
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            return Path.Combine(directory, "pro-atmos", "user-interface.json");
        }
    }

    public static void SetFromUserSettings()
    {
        string language = SystemDefault;
        try
        {
            using var file = new FileStream(PreferenceFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (file.Length is > 0 and <= 4096)
            {
                using var settings = JsonDocument.Parse(file);
                if (settings.RootElement.ValueKind == JsonValueKind.Object &&
                    settings.RootElement.TryGetProperty("Language", out var value) && value.ValueKind == JsonValueKind.String &&
                    Options.Any(option => option.Code == value.GetString()))
                    language = value.GetString()!;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
        Set(language);
    }

    public static void Set(string language)
    {
        var next = CultureInfo.GetCultureInfo(Match(language));
        var previous = Interlocked.Exchange(ref culture, next);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = next;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.CurrentUICulture = next;
        if (previous.Name != next.Name)
            Changed?.Invoke();
    }

    public static string Text(string key, params object?[] values)
    {
        var current = Culture;
        var translations = Catalog.Value.GetValueOrDefault(key);
        int index = 0;
        for (int i = 1; i < Options.Count; i++)
        {
            if (Options[i].Code == current.Name)
            {
                index = i;
                break;
            }
        }
        string format = translations is null ? key
            : translations[index].Length == 0 ? translations[0] : translations[index];
        return values.Length == 0 ? format : string.Format(current, format, values);
    }

    internal static IReadOnlyDictionary<string, string[]> TranslationTable => Catalog.Value;

    private static string Match(string language)
    {
        foreach (var option in Options)
        {
            if (string.Equals(option.Code, language, StringComparison.OrdinalIgnoreCase))
                return option.Code;
        }
        string primary = language.Split('-')[0];
        foreach (var option in Options)
        {
            if (option.Code.StartsWith(primary + "-", StringComparison.OrdinalIgnoreCase))
                return option.Code;
        }
        return Options[0].Code;
    }

    private static Dictionary<string, string[]> LoadCatalog()
    {
        var catalog = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var assembly = typeof(UiLanguage).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith("ProAtmos.Localization.", StringComparison.Ordinal) ||
                !resource.EndsWith(".tsv", StringComparison.Ordinal))
                continue;
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            while (reader.ReadLine() is { } line)
            {
                if (line.Length == 0)
                    continue;
                var fields = line.Split('\t');
                if (fields.Length != Options.Count + 1 || fields[0].Length == 0 || fields[1].Length == 0 ||
                    !catalog.TryAdd(fields[0], fields[1..].Select(value => value.Replace("\\n", "\n", StringComparison.Ordinal)).ToArray()))
                    throw new InvalidDataException($"Invalid translation row in {resource} ({fields[0]}).");
            }
        }
        return catalog;
    }
}
