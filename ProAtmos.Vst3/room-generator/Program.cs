using System.Globalization;
using System.Text;
using ProAtmos.Direct;
using ProAtmos.Dsp;

if (args.Length != 1)
{
    Console.Error.WriteLine("Usage: RoomGenerator <RoomKernels.hpp>");
    return 2;
}

int[] rates = [32000, 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];
var styles = Enum.GetValues<RoomStyle>();
string target = Path.GetFullPath(args[0]);
Directory.CreateDirectory(Path.GetDirectoryName(target)!);
string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";

try
{
    using (var output = new StreamWriter(staging, false, new UTF8Encoding(false)) { NewLine = "\n" })
    {
        output.WriteLine("""
            #pragma once
            #include <span>

            namespace ProAtmos::RoomKernels
            {
                struct KernelSet
                {
                    int sampleRate, style, arrival;
                    double scale, baseBound, deepBound;
                    std::span<const float> ll, lr, rl, rr, cross;
                };
            """);
        output.WriteLine($"    inline constexpr double ceiling = {Format(HeadphoneRoom.Ceiling)};");
        var records = new List<string>();
        foreach (int rate in rates)
        {
            foreach (var style in styles)
            {
                var room = HeadphoneRoom.Create(rate, style);
                string suffix = $"_{rate}_{(int)style}";
                (string Name, float[] Values)[] arrays =
                [
                    ("ll", room.LL), ("lr", room.LR), ("rl", room.RL), ("rr", room.RR), ("cross", room.Cross)
                ];
                foreach (var (name, values) in arrays)
                    WriteArray(output, name + suffix, values);
                string references = string.Join(", ", arrays.Select(array => array.Name + suffix));
                records.Add(FormattableString.Invariant(
                    $"        {{ {rate}, {(int)style}, {room.Arrival}, {Format(room.Scale)}, {Format(room.BaseBound)}, {Format(room.DeepBound)}, {references} }},"));
            }
        }
        output.WriteLine("    inline constexpr KernelSet sets[] = {");
        foreach (string record in records)
            output.WriteLine(record);
        output.WriteLine("    };");
        output.WriteLine("}");
    }

    File.Move(staging, target, overwrite: true);
}
finally
{
    File.Delete(staging);
}

return 0;

static void WriteArray(TextWriter output, string name, float[] values)
{
    output.WriteLine($"    inline constexpr float {name}[] = {{");
    const int itemsPerLine = 8;
    for (int start = 0; start < values.Length; start += itemsPerLine)
    {
        output.Write("        ");
        int end = Math.Min(start + itemsPerLine, values.Length);
        for (int i = start; i < end; i++)
        {
            string value = values[i].ToString("R", CultureInfo.InvariantCulture);
            output.Write(value.Contains('.') || value.Contains('E') ? value : value + ".0");
            output.Write(i == end - 1 ? "f," : "f, ");
        }
        output.WriteLine();
    }
    output.WriteLine("    };");
}

static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);
