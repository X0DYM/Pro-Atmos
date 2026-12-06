using System.Text.RegularExpressions;
using ProAtmos.Media;

internal static class SpeakerLayoutChecks
{
    public static void Run()
    {
        var cases = new (int Mask, string Channels)[]
        {
            (0x03, "fl-fr"), (0x33, "fl-fr-bl-br"),
            (0x37, "fl-fr-fc-bl-br"), (0x607, "fl-fr-fc-sl-sr"),
            (0x3F, "fl-fr-fc-lfe-bl-br"), (0x60F, "fl-fr-fc-lfe-sl-sr"),
            (0x63F, "fl-fr-fc-lfe-bl-br-sl-sr"),
            (0x503F, "fl-fr-fc-lfe-bl-br-tfl-tfr"),
            (0x560F, "fl-fr-fc-lfe-sl-sr-tfl-tfr"),
            (0x563F, "fl-fr-fc-lfe-bl-br-sl-sr-tfl-tfr"),
            (0x2D63F, "fl-fr-fc-lfe-bl-br-sl-sr-tfl-tfr-tbl-tbr")
        };
        var directory = Directory.CreateTempSubdirectory("ProAtmos-speaker-layouts-");
        try
        {
            foreach (var (mask, expected) in cases)
            {
                var layout = SpeakerPlaybackLayout.FromWindows(expected.Split('-').Length, mask);
                if (layout is null || layout.MpvChannels != expected)
                    throw new InvalidDataException($"Incorrect mpv output for mask 0x{mask:X}.");
                var text = File.ReadAllText(layout.WriteConfig(directory.FullName));
                var labels = Regex.Matches(text, @"\bname: ([A-Z]+)\b")
                    .Select(match => match.Groups[1].Value is "C" ? "fc" : match.Groups[1].Value.ToLowerInvariant());
                if (string.Join('-', labels) != expected || !text.Contains("output_channel_mapping: by_name") ||
                    !text.Contains("output_mode: speaker"))
                    throw new InvalidDataException($"Incorrect renderer mapping for mask 0x{mask:X}.");
            }
            if (SpeakerPlaybackLayout.FromWindows(8, 0x3F) != null ||
                SpeakerPlaybackLayout.FromWindows(8, 0) != null ||
                SpeakerPlaybackLayout.FromWindows(1, 0x4) != null)
                throw new InvalidDataException("Ambiguous or unsupported output picked an object layout.");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
        Console.WriteLine($"PASS {cases.Length} physical speaker layouts and unknown-layout fallback.");
    }
}
