using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.Wave;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Audio;

public sealed class PcmFormat
{
    private static readonly Guid PcmSubtype = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");
    private readonly bool floatingPoint;
    private readonly int bits;
    private readonly int validBits;

    public int SampleRate { get; }
    public int Channels { get; }
    public int BlockAlign { get; }
    public int ChannelMask { get; }

    public PcmFormat(WaveFormat format)
    {
        Channels = format.Channels;
        SampleRate = format.SampleRate;
        BlockAlign = format.BlockAlign;
        bits = validBits = format.BitsPerSample;
        var encoding = format.Encoding;
        if (encoding == WaveFormatEncoding.Extensible)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            format.Serialize(writer);
            var data = stream.GetBuffer().AsSpan(0, (int)stream.Length);
            if (data.Length < 44 || BinaryPrimitives.ReadUInt16LittleEndian(data[20..]) < 22)
                throw new InvalidDataException(Text("Pcm.Header"));
            validBits = BinaryPrimitives.ReadUInt16LittleEndian(data[22..]);
            ChannelMask = BinaryPrimitives.ReadInt32LittleEndian(data[24..]);
            var subtype = new Guid(data.Slice(28, 16));
            encoding = subtype == PcmSubtype ? WaveFormatEncoding.Pcm :
                       subtype == FloatSubtype ? WaveFormatEncoding.IeeeFloat : WaveFormatEncoding.Unknown;
        }

        floatingPoint = encoding == WaveFormatEncoding.IeeeFloat;
        if (!(floatingPoint && bits is 32 or 64 || encoding == WaveFormatEncoding.Pcm && bits is 8 or 16 or 24 or 32))
            throw new NotSupportedException(Text("Pcm.Unsupported", format.Encoding, bits));
        if (Channels <= 0 || SampleRate <= 0 || BlockAlign != Channels * (bits / 8) ||
            validBits < 0 || validBits > bits || (floatingPoint && validBits != 0 && validBits != bits))
            throw new InvalidDataException(Text("Pcm.Invalid"));
    }

    public override string ToString()
    {
        var precision = validBits != 0 && validBits != bits ? Text("Pcm.Precision", validBits, bits) : $"{bits}";
        return Text("Pcm.Description", SampleRate, Channels, precision, floatingPoint ? "float" : "PCM");
    }

    public static string Describe(WaveFormat format) => new PcmFormat(format).ToString();

    public int Decode(ReadOnlySpan<byte> bytes, Span<float> destination)
    {
        if (bytes.Length % BlockAlign != 0)
            throw new InvalidDataException(Text("Pcm.IncompleteFrame"));
        int samples = bytes.Length / (bits / 8);
        if (destination.Length < samples)
            throw new ArgumentException(Text("Pcm.Buffer"), nameof(destination));

        if (floatingPoint && bits == 32)
        {
            var source = MemoryMarshal.Cast<byte, float>(bytes);
            for (int i = 0; i < samples; i++)
                destination[i] = float.IsFinite(source[i]) ? source[i] : 0f;
        }
        else if (floatingPoint)
        {
            var source = MemoryMarshal.Cast<byte, double>(bytes);
            for (int i = 0; i < samples; i++)
            {
                var sample = (float)source[i];
                destination[i] = float.IsFinite(sample) ? sample : 0f;
            }
        }
        else
        {
            switch (bits)
            {
                case 8:
                    for (int i = 0; i < samples; i++)
                        destination[i] = (bytes[i] - 128) / 128f;
                    break;
                case 16:
                    var pcm16 = MemoryMarshal.Cast<byte, short>(bytes);
                    for (int i = 0; i < samples; i++)
                        destination[i] = pcm16[i] / 32768f;
                    break;
                case 24:
                    for (int i = 0, pos = 0; i < samples; i++, pos += 3)
                    {
                        int value = bytes[pos] << 8 | bytes[pos + 1] << 16 | bytes[pos + 2] << 24;
                        destination[i] = value / 2147483648f;
                    }
                    break;
                case 32:
                    var pcm32 = MemoryMarshal.Cast<byte, int>(bytes);
                    for (int i = 0; i < samples; i++)
                        destination[i] = pcm32[i] / 2147483648f;
                    break;
            }
        }
        return samples;
    }
}
