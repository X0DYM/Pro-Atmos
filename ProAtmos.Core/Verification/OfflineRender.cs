using System;
using System.IO;
using NAudio.Wave;
using ProAtmos.Audio;
using ProAtmos.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Verification;

public static class OfflineRender
{
    public static bool IsMultichannelWave(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase)) return false;
        using var source = new WaveFileReader(path);
        return source.WaveFormat.Channels > 2;
    }

    public static void Run(string inputPath, string outputPath, CancellationToken cancellation = default)
    {
        string destination = Path.GetFullPath(outputPath);
        if (File.Exists(destination))
            throw new IOException(Text("Render.Existing"));

        using var source = new WaveFileReader(inputPath);
        var format = new PcmFormat(source.WaveFormat);
        if (source.Length % format.BlockAlign != 0)
            throw new InvalidDataException(Text("Render.IncompleteFrame"));
        long frames = source.Length / format.BlockAlign;
        if (frames > (uint.MaxValue - 128L) / (2 * sizeof(float)))
            throw new InvalidDataException(Text("Render.SizeLimit"));

        var renderer = new HeadphoneRenderer(format.SampleRate, format.Channels, format.ChannelMask);
        var outputFormat = WaveFormat.CreateIeeeFloatWaveFormat(format.SampleRate, 2);
        string partial = Path.Combine(Path.GetDirectoryName(destination)!, $".proatmos-{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        try
        {
            const int blockFrames = 1024;
            byte[] raw = new byte[blockFrames * format.BlockAlign];
            float[] decoded = new float[blockFrames * format.Channels];
            float[] stereo = new float[blockFrames * 2];
            byte[] encoded = new byte[stereo.Length * sizeof(float)];
            using (var writer = new WaveFileWriter(stream, outputFormat))
            {
                while (source.Position < source.Length)
                {
                    cancellation.ThrowIfCancellationRequested();
                    int count = source.Read(raw, 0, raw.Length);
                    if (count == 0 || count % format.BlockAlign != 0)
                        throw new EndOfStreamException(Text("Render.Truncated"));
                    int samples = format.Decode(raw.AsSpan(0, count), decoded);
                    int stereoSamples = count / format.BlockAlign * 2;
                    renderer.Process(decoded.AsSpan(0, samples), stereo.AsSpan(0, stereoSamples));
                    int outputBytes = stereoSamples * sizeof(float);
                    Buffer.BlockCopy(stereo, 0, encoded, 0, outputBytes);
                    writer.Write(encoded, 0, outputBytes);
                }
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(partial, destination);
        }
        finally
        {
            stream.Dispose();
            File.Delete(partial);
        }
    }
}
