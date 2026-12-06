using System.IO;
using System.Numerics;
using System.Text;
using ProAtmos.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Media;

internal sealed record SpeakerPlaybackLayout(int Mask, string Name)
{
    private static readonly (int Bit, string Label)[] WindowsOrder =
    [
        (0x1, "FL"), (0x2, "FR"), (0x4, "C"), (0x8, "LFE"),
        (0x10, "BL"), (0x20, "BR"), (0x200, "SL"), (0x400, "SR"),
        (0x1000, "TFL"), (0x4000, "TFR"), (0x8000, "TBL"), (0x20000, "TBR")
    ];

    internal string MpvChannels => string.Join("-", WindowsOrder
        .Where(channel => (Mask & channel.Bit) != 0)
        .Select(channel => channel.Label is "C" ? "fc" : channel.Label.ToLowerInvariant()));

    internal static SpeakerPlaybackLayout? FromWindows(int channels, int mask)
    {
        if (BitOperations.PopCount((uint)mask) != channels) return null;
        string? name = mask switch
        {
            0x3 => "2.0",
            0x33 => "4.0",
            0x37 => Text("Media.Speaker50Rear"),
            0x607 => Text("Media.Speaker50Side"),
            0x3F => Text("Media.Speaker51Rear"),
            0x60F => Text("Media.Speaker51Side"),
            0x63F => "7.1",
            0x503F or 0x560F => "5.1.2",
            0x563F => "7.1.2",
            0x2D63F => "7.1.4",
            _ => null
        };
        return name is null ? null : new(mask, name);
    }

    internal string WriteConfig(string directory)
    {
        var directions = Speaker.Layout(BitOperations.PopCount((uint)Mask), Mask);
        var yaml = new StringBuilder("""
            render:
              osc: false
              output_channel_mapping: by_name
              binaural:
                output_mode: speaker
              current_layout:
                speakers:
            """);
        yaml.AppendLine();
        int index = 0;
        foreach (var (bit, label) in WindowsOrder)
        {
            if ((Mask & bit) == 0) continue;
            var direction = directions[index++];
            string spatialize = bit == 0x8 ? "false" : "true";
            yaml.AppendLine(FormattableString.Invariant(
                $"      - {{name: {label}, coord_mode: polar, azimuth: {direction.Azimuth}, elevation: {direction.Elevation}, spatialize: {spatialize}}}"));
        }

        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, $"speakers-{Mask:X}.yaml");
        string content = yaml.ToString();
        if (File.Exists(path) && File.ReadAllText(path) == content) return path;
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, content, new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return path;
    }
}
