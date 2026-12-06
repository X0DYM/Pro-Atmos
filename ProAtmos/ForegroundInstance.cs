using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace ProAtmos;

internal sealed class ForegroundInstance : IDisposable
{
    private const byte ActivateRequest = 1;
    private const int RestorePreviousPlacement = 9;
    private const uint FlashTaskbar = 2;
    private static readonly TimeSpan ActivationTimeout = TimeSpan.FromSeconds(4);
    private const string NamePrefix = "ProAtmos.Foreground";
    private readonly Mutex ownership;
    private readonly CancellationTokenSource stop = new();
    private readonly Task listener;

    private ForegroundInstance(Mutex ownership, NamedPipeServerStream pipe, Dispatcher dispatcher, Action activate)
    {
        this.ownership = ownership;
        listener = ListenAsync(pipe, dispatcher, activate, stop.Token);
    }

    internal static ForegroundInstance? AcquireOrActivate(Dispatcher dispatcher, Action activate)
    {
        using var identity = WindowsIdentity.GetCurrent();
        string user = identity.User?.Value
            ?? throw new InvalidOperationException("Не удалось определить текущего пользователя Windows.");
        using var process = Process.GetCurrentProcess();
        string pipeName = $"{NamePrefix}.{process.SessionId}.{user}";
        Mutex? mutex = new(false, $@"Local\{NamePrefix}.{user}");

        try
        {
            if (!TryTake(mutex))
            {
                if (RequestActivationAsync(pipeName).GetAwaiter().GetResult())
                    return null;
                if (!TryTake(mutex))
                    throw new InvalidOperationException("Pro-Atmos уже открыт, но окно не ответило на запрос.");
            }

            var heldMutex = mutex;
            try
            {
                var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                var instance = new ForegroundInstance(heldMutex, pipe, dispatcher, activate);
                mutex = null;
                return instance;
            }
            catch
            {
                heldMutex.ReleaseMutex();
                throw;
            }
        }
        finally { mutex?.Dispose(); }
    }

    private static bool TryTake(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static async Task<bool> RequestActivationAsync(string name)
    {
        using var deadline = new CancellationTokenSource(ActivationTimeout);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var message = new byte[] { ActivateRequest };
        try
        {
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if (GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint processId) && processId != 0)
                AllowSetForegroundWindow(processId);
            await pipe.WriteAsync(message, deadline.Token).ConfigureAwait(false);
            return await pipe.ReadAsync(message, deadline.Token).ConfigureAwait(false) == 1
                && message[0] == ActivateRequest;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task ListenAsync(NamedPipeServerStream pipe, Dispatcher dispatcher, Action activate,
        CancellationToken stop)
    {
        using (pipe)
        {
            var message = new byte[1];
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(ActivationTimeout);
                    try
                    {
                        if (await pipe.ReadAsync(message, deadline.Token).ConfigureAwait(false) == 1 &&
                            message[0] == ActivateRequest && !dispatcher.HasShutdownStarted)
                        {
                            await dispatcher.InvokeAsync(activate, DispatcherPriority.Send, deadline.Token)
                                .Task.ConfigureAwait(false);
                            await pipe.WriteAsync(message, deadline.Token).ConfigureAwait(false);
                            await pipe.ReadAsync(message, deadline.Token).ConfigureAwait(false);
                        }
                    }
                    catch (IOException) { }
                    catch (OperationCanceledException) when (deadline.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
                    finally { pipe.Disconnect(); }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (IOException error) { Trace.TraceWarning("Pro-Atmos window activation unavailable: {0}", error.Message); }
        }
    }

    internal static void Activate(Window root)
    {
        if (root.WindowState == WindowState.Minimized)
            ShowWindow(new WindowInteropHelper(root).Handle, RestorePreviousPlacement);
        var target = root.OwnedWindows.Cast<Window>().LastOrDefault(window => window.IsVisible) ?? root;
        var handle = new WindowInteropHelper(target).Handle;
        if (target.WindowState == WindowState.Minimized)
            ShowWindow(handle, RestorePreviousPlacement);
        if (!target.Activate())
        {
            var flash = new FlashInfo
            {
                Size = (uint)Marshal.SizeOf<FlashInfo>(),
                Window = handle,
                Flags = FlashTaskbar,
                Count = 3
            };
            FlashWindowEx(ref flash);
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { listener.GetAwaiter().GetResult(); }
        finally
        {
            stop.Dispose();
            ownership.ReleaseMutex();
            ownership.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        internal uint Size;
        internal nint Window;
        internal uint Flags;
        internal uint Count;
        internal uint Timeout;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(ref FlashInfo info);
}
