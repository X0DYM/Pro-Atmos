using System.Diagnostics;
using System.Text;

if (args.Length != 1 || !File.Exists(args[0]))
    throw new ArgumentException("Pass the full path of the published ProAtmos.exe.");

string application = Path.GetFullPath(args[0]);
string package = Path.GetDirectoryName(application)!;
foreach (string file in new[] { "README.md", "LICENSE", "docs/AUDIO.md", "docs/NATIVE-APO.md", "docs/BLUETOOTH.md", "licenses/NAudio.txt" })
{
    var requiredFile = new FileInfo(Path.Combine(package, file));
    Require(requiredFile.Exists && requiredFile.Length > 0, $"Missing packaged documentation: {file}");
}
Console.WriteLine("PASS package: user guides, license and audio library notice.");
string workspace = Directory.CreateTempSubdirectory("ProAtmos signal test ").FullName;
try
{
    foreach (var (bits, rate, floating) in new[]
    {
        (24, 44100, false), (32, 96000, false), (32, 48000, true), (24, 192000, false), (32, 384000, false)
    })
    {
        string source = Path.Combine(workspace, $"input-{rate}.wav");
        string output = Path.Combine(workspace, $"stereo-{rate}.wav");
        WriteSurroundWave(source, bits, rate, floating);
        Run(0, "--render", source, output);
        CheckRender(output, rate);
        Console.WriteLine($"PASS offline: 7.1.4 {bits}-bit {(floating ? "float" : "PCM")} at {rate} Hz, 12 isolated channels, stereo energy and direction.");
    }

    string good = Path.Combine(workspace, "input-44100.wav");
    string originalOutput = Path.Combine(workspace, "stereo-44100.wav");
    byte[] before = File.ReadAllBytes(originalOutput);
    Run(1, "--render", good, originalOutput);
    Require(File.ReadAllBytes(originalOutput).SequenceEqual(before), "Overwrite changed a completed render.");
    string broken = Path.Combine(workspace, "truncated.wav");
    string missing = Path.Combine(workspace, "failed.wav");
    byte[] input = File.ReadAllBytes(good);
    File.WriteAllBytes(broken, input[..^97]);
    Run(1, "--render", broken, missing);
    Require(!File.Exists(missing) && !Directory.EnumerateFiles(workspace, "*.tmp").Any(), "Partial output survived failure.");
    Console.WriteLine("PASS recovery: rejected existing destination and truncated source.");

    string diagnostics = Path.Combine(workspace, "endpoints.txt");
    Run(0, "--diagnostics", diagnostics);
    Require(File.Exists(diagnostics) && !string.IsNullOrWhiteSpace(File.ReadAllText(diagnostics, new UTF8Encoding(false, true))),
        "Endpoint inventory report is empty or not UTF-8.");
    Console.WriteLine("PASS diagnostics: the published application returned a UTF-8 endpoint report.");
    Console.WriteLine("Hardware playback, acoustic localization and over-the-air Bluetooth codec were not measured by this test.");
}
finally
{
    Directory.Delete(workspace, recursive: true);
}

void Run(int expected, params string[] arguments)
{
    var start = new ProcessStartInfo(application) { UseShellExecute = false, WorkingDirectory = workspace };
    foreach (string argument in arguments)
        start.ArgumentList.Add(argument);
    using Process process = Process.Start(start) ?? throw new Exception("Application did not start.");
    if (!process.WaitForExit(30000))
    {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        throw new TimeoutException(arguments[0]);
    }
    Require(expected == 0 ? process.ExitCode == 0 : process.ExitCode != 0,
        $"{arguments[0]} returned {process.ExitCode}, expected {(expected == 0 ? "success" : "failure")}.");
}

static void WriteSurroundWave(string path, int bits, int rate, bool floating)
{
    const int channels = 12, sectionFrames = 2048, mask = 0x2D63F;
    int blockAlign = channels * (bits / 8);
    int dataSize = channels * sectionFrames * blockAlign;
    using var file = new BinaryWriter(File.Create(path));
    file.Write("RIFF"u8); file.Write(60 + dataSize); file.Write("WAVE"u8);
    file.Write("fmt "u8); file.Write(40); file.Write((ushort)0xfffe); file.Write((ushort)channels);
    file.Write(rate); file.Write(rate * blockAlign); file.Write((ushort)blockAlign);
    file.Write((ushort)bits); file.Write((ushort)22); file.Write((ushort)bits); file.Write(mask);
    var encoding = new Guid(floating ? "00000003-0000-0010-8000-00aa00389b71" : "00000001-0000-0010-8000-00aa00389b71");
    file.Write(encoding.ToByteArray());
    file.Write("data"u8); file.Write(dataSize);
    for (int section = 0; section < channels; section++)
    {
        for (int frame = 0; frame < sectionFrames; frame++)
        {
            for (int channel = 0; channel < channels; channel++)
            {
                bool pulse = frame == 128 && section == channel;
                if (floating) file.Write(pulse ? 0.125f : 0f);
                else if (bits == 32) file.Write(pulse ? 1 << 28 : 0);
                else
                {
                    file.Write((ushort)0);
                    file.Write((byte)(pulse ? 16 : 0));
                }
            }
        }
    }
}

static void CheckRender(string path, int rate)
{
    using var reader = new BinaryReader(File.OpenRead(path));
    Require(reader.ReadUInt32() == 0x46464952, "Expected RIFF.");
    Require(reader.ReadUInt32() + 8L == reader.BaseStream.Length, "Incorrect RIFF size.");
    Require(reader.ReadUInt32() == 0x45564157, "Expected WAVE.");
    bool hasFormat = false, hasData = false;
    while (reader.BaseStream.Position + 8 <= reader.BaseStream.Length)
    {
        string chunk = Encoding.ASCII.GetString(reader.ReadBytes(4));
        uint bytes = reader.ReadUInt32();
        long end = reader.BaseStream.Position + bytes;
        Require(end <= reader.BaseStream.Length, "Truncated output chunk.");
        if (chunk == "fmt ")
        {
            Require(reader.ReadUInt16() == 3 && reader.ReadUInt16() == 2, "Expected stereo IEEE float.");
            Require(reader.ReadUInt32() == rate && reader.ReadUInt32() == rate * 8, "Unexpected output rate.");
            Require(reader.ReadUInt16() == 8 && reader.ReadUInt16() == 32, "Unexpected output sample width.");
            hasFormat = true;
        }
        if (chunk == "data")
        {
            const int sectionFrames = 2048;
            Require(bytes == 12 * sectionFrames * 8, "Duration changed.");
            var frontLeft = new float[sectionFrames];
            for (int speaker = 0; speaker < 12; speaker++)
            {
                double left = 0, right = 0, differenceFromFloor = 0;
                for (int frame = 0; frame < sectionFrames; frame++)
                {
                    float l = reader.ReadSingle(), r = reader.ReadSingle();
                    Require(float.IsFinite(l) && float.IsFinite(r), "Nonfinite output sample.");
                    left += (double)l * l;
                    right += (double)r * r;
                    if (speaker == 0) frontLeft[frame] = l;
                    if (speaker == 8) differenceFromFloor += Math.Pow(l - frontLeft[frame], 2);
                }
                Require(left > 0 && right > 0, $"Silent ear or missing speaker index {speaker}.");
                if (speaker == 6) Require(left > right, "Side-left was not louder in the left ear.");
                if (speaker == 7) Require(right > left, "Side-right was not louder in the right ear.");
                if (speaker == 8) Require(differenceFromFloor > left * 0.0001, "Top-front and floor-front impulses are indistinguishable.");
            }
            hasData = true;
        }
        reader.BaseStream.Position = end + (bytes & 1);
    }
    Require(hasFormat && hasData, "Missing format or data chunk.");
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidDataException(message);
}
