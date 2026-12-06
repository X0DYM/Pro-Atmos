using System.Runtime.InteropServices;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Diagnostics;

internal static class BluetoothCodecTrace
{
    private static readonly Guid Provider = new("8776ad1e-5022-4451-a566-f47e708b9075");
    private static readonly SemaphoreSlim Observation = new(1, 1);
    private const uint AccessDenied = 5, InsufficientBuffer = 122;

    internal sealed record CodecObservation(byte Standard, uint? Vendor, ushort? Codec, DateTimeOffset ObservedAt)
    {
        internal string Name => NameCodec(Standard, Vendor, Codec);
    }

    public static async Task<(CodecObservation? Observation, string? Error)> ObserveAsync(ulong address,
        CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621))
            return (null, Text("WinBluetooth.MinimumVersion"));
        if (!await Observation.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            return (null, Text("WinBluetooth.AlreadyObserving"));

        try { return await ObserveSessionAsync(address, cancellationToken).ConfigureAwait(false); }
        finally { Observation.Release(); }
    }

    private static async Task<(CodecObservation?, string?)> ObserveSessionAsync(ulong address,
        CancellationToken cancellationToken)
    {
        string name = $"ProAtmos-A2dp-{Environment.ProcessId}-{Guid.NewGuid():N}";
        int offset = Marshal.SizeOf<TraceProperties>();
        int length = offset + (name.Length + 1) * sizeof(char);
        IntPtr properties = Marshal.AllocHGlobal(length);
        ulong controller = 0, consumer = ulong.MaxValue;
        var observed = new TaskCompletionSource<CodecObservation>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventCallback callback = record =>
        {
            if (TryReadObservation(record, address) is { } result) observed.TrySetResult(result);
        };
        Task<uint>? reader = null;
        try
        {
            Marshal.StructureToPtr(new TraceProperties
            {
                Wnode = new TraceHeader { BufferSize = (uint)length, ClientContext = 1, Flags = 0x00020000 },
                BufferSize = 16,
                MinimumBuffers = 4,
                MaximumBuffers = 16,
                LogFileMode = 0x00000100,
                FlushTimer = 1,
                LoggerNameOffset = (uint)offset
            }, properties, false);
            char[] nameBuffer = (name + '\0').ToCharArray();
            Marshal.Copy(nameBuffer, 0, properties + offset, nameBuffer.Length);
            uint error = StartTraceW(out ulong session, name, properties);
            if (error != 0) return (null, ExplainError(error));
            controller = session;
            consumer = OpenTraceFromRealTimeLogger(name, new TraceOpenOptions { OnEvent = callback }, IntPtr.Zero);
            if (consumer == ulong.MaxValue) return (null, ExplainError((uint)Marshal.GetLastPInvokeError()));
            error = EnableTraceEx2(controller, in Provider, 1, 5, 0, 0, 0, IntPtr.Zero);
            if (error != 0) return (null, ExplainError(error));

            ulong trace = consumer;
            reader = Task.Run(() => ProcessTrace([trace], 1, IntPtr.Zero, IntPtr.Zero));
            Task timeout = Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            var completed = await Task.WhenAny(reader, observed.Task, timeout).ConfigureAwait(false);
            if (completed == reader)
            {
                uint readerError = await reader.ConfigureAwait(false);
                if (readerError != 0) return (null, ExplainError(readerError));
            }
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (EntryPointNotFoundException)
        {
            return (null, Text("WinBluetooth.ObservationUnavailable"));
        }
        finally
        {
            if (controller != 0) ControlTraceW(controller, null, properties, 1);
            if (consumer != ulong.MaxValue) CloseTrace(consumer);
            Marshal.FreeHGlobal(properties);
            if (reader is not null) await reader.ConfigureAwait(false);
            GC.KeepAlive(callback);
        }

        return observed.Task.IsCompletedSuccessfully
            ? (observed.Task.Result, null)
            : (null, Text("WinBluetooth.NoObservedEvent"));
    }

    private static string ExplainError(uint error) => error == AccessDenied
        ? Text("WinBluetooth.AccessDenied")
        : Text("WinBluetooth.ObservationFailed", error);

    private static CodecObservation? TryReadObservation(IntPtr record, ulong address)
    {
        if (Marshal.PtrToStructure<Guid>(record + 24) != Provider || !IsStreamingEvent(record) ||
            ReadProperty(record, "BTDeviceAddress", 8) != address ||
            ReadProperty(record, "A2dpIsSink", 4) != 0 ||
            ReadProperty(record, "A2dpStandardCodecId", 1) is not { } standard)
            return null;

        uint? vendor = null;
        ushort? codec = null;
        if (standard == 0xff)
        {
            vendor = (uint?)ReadProperty(record, "A2dpVendorId", 4);
            codec = (ushort?)ReadProperty(record, "A2dpVendorCodecId", 2);
            if (vendor is null || codec is null) return null;
        }

        long fileTime = Marshal.ReadInt64(record, 16);
        if (fileTime <= 0 || fileTime > DateTimeOffset.MaxValue.ToFileTime()) return null;
        return new((byte)standard, vendor, codec, new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)));
    }

    internal static string NameCodec(byte standard, uint? vendor, ushort? codec) => (standard, vendor, codec) switch
    {
        (0x00, _, _) => "SBC",
        (0x01, _, _) => "MPEG-1/2 Audio",
        (0x02, _, _) => "AAC",
        (0x03, _, _) => "MPEG-D USAC",
        (0x04, _, _) => "ATRAC",
        (0xff, 0x0000004f, 0x0001) => "aptX",
        (0xff, 0x000000d7, 0x0024) => "aptX HD",
        (0xff, 0x000000d7, 0x00ad) => "aptX Adaptive",
        (0xff, 0x0000000a, 0x0001) => "FastStream",
        (0xff, 0x0000000a, 0x0002) => "aptX Low Latency",
        (0xff, 0x0000012d, 0x00aa) => "LDAC",
        (0xff, 0x0000053a, 0x484c or 0x4c32 or 0x4c33 or 0x4c35) => "LHDC",
        (0xff, 0x0000053a, 0x4c4c) => "LHDC Low Latency",
        (0xff, not null, not null) => Text("WinBluetooth.UnknownVendorCodec", vendor, codec),
        _ => Text("WinBluetooth.UnknownStandardCodec", standard)
    };

    private static bool IsStreamingEvent(IntPtr record)
    {
        const int decodingSourceOffset = 48, taskNameOffset = 68, eventNameOffset = 92;
        uint size = 0;
        if (TdhGetEventInformation(record, 0, IntPtr.Zero, IntPtr.Zero, ref size) != InsufficientBuffer ||
            size < 112 || size > 65536) return false;
        IntPtr metadata = Marshal.AllocHGlobal((int)size);
        try
        {
            if (TdhGetEventInformation(record, 0, IntPtr.Zero, metadata, ref size) != 0 ||
                Marshal.ReadInt32(metadata, decodingSourceOffset) != 3) return false;
            int offset = Marshal.ReadInt32(metadata, eventNameOffset);
            if (offset == 0) offset = Marshal.ReadInt32(metadata, taskNameOffset);
            const string expected = "A2dpStreaming";
            return offset >= 112 && (uint)offset <= size - (expected.Length + 1) * sizeof(char) &&
                Marshal.ReadInt16(metadata + offset, expected.Length * sizeof(char)) == 0 &&
                Marshal.PtrToStringUni(metadata + offset, expected.Length) == expected;
        }
        finally { Marshal.FreeHGlobal(metadata); }
    }

    private static ulong? ReadProperty(IntPtr record, string name, uint width)
    {
        IntPtr key = Marshal.StringToHGlobalUni(name);
        try
        {
            var descriptor = new PropertyDescriptor { Name = unchecked((ulong)key.ToInt64()), Index = uint.MaxValue };
            byte[] data = new byte[8];
            if (TdhGetPropertySize(record, 0, IntPtr.Zero, 1, in descriptor, out uint size) != 0 ||
                size != width ||
                TdhGetProperty(record, 0, IntPtr.Zero, 1, in descriptor, size, data) != 0)
                return null;
            return BitConverter.ToUInt64(data);
        }
        finally { Marshal.FreeHGlobal(key); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceHeader
    {
        public uint BufferSize, ProviderId;
        public ulong HistoricalContext;
        public long Timestamp;
        public Guid Guid;
        public uint ClientContext, Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TraceProperties
    {
        public TraceHeader Wnode;
        public uint BufferSize, MinimumBuffers, MaximumBuffers, MaximumFileSize, LogFileMode, FlushTimer, EnableFlags;
        public int FlushThreshold;
        public uint NumberOfBuffers, FreeBuffers, EventsLost, BuffersWritten, LogBuffersLost, RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset, LoggerNameOffset;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventCallback(IntPtr record);

    [StructLayout(LayoutKind.Sequential)]
    private sealed class TraceOpenOptions
    {
        public uint Modes;
        public EventCallback? OnEvent;
        public IntPtr EventContext, OnBuffer, BufferContext;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyDescriptor
    {
        public ulong Name;
        public uint Index, Reserved;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint StartTraceW(out ulong handle, string session, IntPtr properties);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ControlTraceW(ulong handle, string? session, IntPtr properties, uint command);
    [DllImport("advapi32.dll")]
    private static extern uint EnableTraceEx2(ulong handle, in Guid provider, uint command, byte level,
        ulong keywordsAny, ulong keywordsAll, uint timeout, IntPtr parameters);
    [DllImport("sechost.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ulong OpenTraceFromRealTimeLogger(string loggerName, [In] TraceOpenOptions options, IntPtr header);
    [DllImport("advapi32.dll")]
    private static extern uint ProcessTrace(ulong[] handle, uint count, IntPtr start, IntPtr end);
    [DllImport("advapi32.dll")]
    private static extern uint CloseTrace(ulong handle);
    [DllImport("tdh.dll")]
    private static extern uint TdhGetEventInformation(IntPtr record, uint contextCount, IntPtr context,
        IntPtr buffer, ref uint bufferSize);
    [DllImport("tdh.dll")]
    private static extern uint TdhGetPropertySize(IntPtr record, uint contextCount, IntPtr context,
        uint propertyCount, in PropertyDescriptor descriptor, out uint size);
    [DllImport("tdh.dll")]
    private static extern uint TdhGetProperty(IntPtr record, uint contextCount, IntPtr context,
        uint propertyCount, in PropertyDescriptor descriptor, uint size, [Out] byte[] value);
}
