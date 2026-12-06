using System.Text.Json;
using System.Text.Json.Serialization;
using ProAtmos.Localization;

namespace ProAtmos.Desktop;

internal enum StudioLayout { Classic, New }

internal sealed record PresentationPreferences([property: JsonRequired] string Language,
    [property: JsonRequired] StudioLayout Layout)
{
    private static readonly JsonSerializerOptions Storage = new()
    {
        Converters = { new JsonStringEnumConverter<StudioLayout>(allowIntegerValues: false) }
    };

    internal static PresentationPreferences SystemDefault() => new(UiLanguage.SystemDefault, StudioLayout.Classic);

    private bool IsValid => UiLanguage.Options.Any(option => option.Code == Language) && Enum.IsDefined(Layout);

    internal static PresentationPreferences? Load(string? path = null)
    {
        try { return Read(path ?? UiLanguage.PreferenceFile); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static PresentationPreferences? Read(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length is <= 0 or > 4096)
            return null;
        var saved = JsonSerializer.Deserialize<PresentationPreferences>(input, Storage);
        return saved?.IsValid == true ? saved : null;
    }

    internal void Save(string? path = null)
    {
        if (!IsValid)
            throw new ArgumentOutOfRangeException(nameof(Language));
        path ??= UiLanguage.PreferenceFile;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, this, Storage);
                output.Flush(flushToDisk: true);
            }
            if (Read(staged) != this)
                throw new IOException("Pro-Atmos presentation settings could not be read back.");
            File.Move(staged, path, overwrite: true);
        }
        finally
        {
            File.Delete(staged);
        }
    }
}
