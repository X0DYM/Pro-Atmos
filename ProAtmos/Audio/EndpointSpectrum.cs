using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Audio;

internal enum EndpointSpectrumState { Waiting, Silence, Available, Unavailable }

internal sealed class EndpointSpectrum : IDisposable
{
    private static readonly TimeSpan IdleAfter = TimeSpan.FromMilliseconds(250);
    public const int FftLength = SpectrumAnalysis.FftLength;
    public const int BinCount = SpectrumAnalysis.BinCount;

    private readonly object gate = new();
    private readonly EventWaitHandle cancel = new(false, EventResetMode.ManualReset);
    private readonly Complex[] transform = new Complex[FftLength];
    private readonly float[] lastBins = new float[BinCount];
    private float[] ring = [];
    private float[] snapshot = [];
    private int sampleRate;
    private int channels;
    private int writeOffset;
    private int framesStored;
    private long openedAt;
    private long lastPacketAt;
    private long sequence;
    private long lastAnalysis = -1;
    private EndpointSpectrumState lastAnalysisState;
    private bool finished;
    private bool disposed;

    public EndpointSpectrum(string endpointId)
    {
        ArgumentException.ThrowIfNullOrEmpty(endpointId);
        try
        {
            var worker = new Thread(() => Capture(endpointId)) { IsBackground = true, Name = "Pro-Atmos spectrum" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }
        catch
        {
            cancel.Dispose();
            throw;
        }
    }

    public EndpointSpectrumState Read(Span<float> dbfs, out int rate)
    {
        if (dbfs.Length != BinCount)
            throw new ArgumentException(Text("WinSpectrum.BinCount", BinCount), nameof(dbfs));

        long reading;
        lock (gate)
        {
            rate = sampleRate;
            if (disposed || finished)
                return EndpointSpectrumState.Unavailable;
            if (openedAt == 0)
                return EndpointSpectrumState.Waiting;
            if (Stopwatch.GetElapsedTime(lastPacketAt == 0 ? openedAt : lastPacketAt) >= IdleAfter)
            {
                dbfs.Fill(SpectrumAnalysis.FloorDbfs);
                return EndpointSpectrumState.Silence;
            }
            if (framesStored < FftLength)
                return EndpointSpectrumState.Waiting;
            if (sequence == lastAnalysis)
            {
                lastBins.CopyTo(dbfs);
                return lastAnalysisState;
            }

            reading = sequence;
            ring.AsSpan(writeOffset).CopyTo(snapshot);
            ring.AsSpan(0, writeOffset).CopyTo(snapshot.AsSpan(ring.Length - writeOffset));
        }

        lastAnalysisState = Calculate(snapshot, channels, transform, lastBins);
        lastAnalysis = reading;
        lastBins.CopyTo(dbfs);
        return lastAnalysisState;
    }

    private void Capture(string endpointId)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDevice(endpointId);
            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset);
            using var client = device.AudioClient;
            var mix = client.MixFormat;
            var format = new PcmFormat(mix);
            byte[] packet = new byte[checked(FftLength * format.BlockAlign)];
            float[] decoded = new float[checked(FftLength * format.Channels)];
            client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.Loopback | AudioClientStreamFlags.EventCallback, 0, 0, mix, Guid.Empty);
            client.SetEventHandle(ready.SafeWaitHandle.DangerousGetHandle());
            var capture = client.AudioCaptureClient;
            client.Start();
            try
            {
                lock (gate)
                {
                    ring = new float[decoded.Length];
                    snapshot = new float[decoded.Length];
                    sampleRate = format.SampleRate;
                    channels = format.Channels;
                    openedAt = Stopwatch.GetTimestamp();
                }

                WaitHandle[] events = [cancel, ready];
                while (WaitHandle.WaitAny(events, IdleAfter) != 0)
                {
                    while (!cancel.WaitOne(0) && capture.GetNextPacketSize() != 0)
                    {
                        IntPtr buffer = capture.GetBuffer(out int frames, out var flags);
                        try
                        {
                            int take = Math.Min(frames, FftLength);
                            int samples = take * format.Channels;
                            if ((flags & AudioClientBufferFlags.Silent) != 0)
                                decoded.AsSpan(0, samples).Clear();
                            else if (take != 0)
                            {
                                int bytes = take * format.BlockAlign;
                                if (buffer == IntPtr.Zero)
                                    throw new InvalidDataException(Text("WinSpectrum.EmptyPacket"));
                                Marshal.Copy(IntPtr.Add(buffer, (frames - take) * format.BlockAlign), packet, 0, bytes);
                                format.Decode(packet.AsSpan(0, bytes), decoded);
                            }
                            Append(decoded.AsSpan(0, samples), take,
                                (flags & AudioClientBufferFlags.DataDiscontinuity) != 0);
                        }
                        finally { capture.ReleaseBuffer(frames); }
                    }
                }
            }
            finally { client.Stop(); }
        }
        catch (Exception error) when (error is COMException or InvalidDataException or NotSupportedException)
        {
            Debug.WriteLine(error);
        }
        finally
        {
            lock (gate)
            {
                finished = true;
                cancel.Dispose();
            }
        }
    }

    private void Append(ReadOnlySpan<float> decoded, int frames, bool discontinuity)
    {
        if (frames == 0)
            return;

        lock (gate)
        {
            if (discontinuity || lastPacketAt != 0 && Stopwatch.GetElapsedTime(lastPacketAt) >= IdleAfter)
                framesStored = 0;

            int contiguous = Math.Min(decoded.Length, ring.Length - writeOffset);
            decoded[..contiguous].CopyTo(ring.AsSpan(writeOffset));
            decoded[contiguous..].CopyTo(ring);
            writeOffset = (writeOffset + decoded.Length) % ring.Length;
            framesStored = Math.Min(FftLength, framesStored + frames);
            lastPacketAt = Stopwatch.GetTimestamp();
            sequence++;
        }
    }

    internal static EndpointSpectrumState Calculate(ReadOnlySpan<float> samples, int channels,
        Complex[] transform, Span<float> bins) => SpectrumAnalysis.Calculate(samples, channels, transform, bins)
            ? EndpointSpectrumState.Available : EndpointSpectrumState.Silence;

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            if (!finished)
                cancel.Set();
        }
    }
}
