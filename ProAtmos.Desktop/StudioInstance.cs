using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed class StudioInstance : IDisposable
{
    private const int MaximumRequestBytes = 32 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(4);
    private readonly CancellationTokenSource stop = new();
    private readonly Mutex owner;
    private readonly Task listener;
    private bool disposed;

    private StudioInstance(Mutex owner, string pipeName, Action<string[]> activate)
    {
        this.owner = owner;
        var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        listener = ListenAsync(pipe, activate, stop.Token);
    }

    internal static StudioInstance? Acquire(string[] args, Action<string[]> activate)
    {
        var name = SessionName();
        var owner = new Mutex(false, name, new NamedWaitHandleOptions
        {
            CurrentUserOnly = true,
            CurrentSessionOnly = OperatingSystem.IsWindows()
        });
        var acquired = false;
        try
        {
            acquired = TryAcquire(owner);
            if (!acquired)
            {
                if (ForwardAsync(name, args).GetAwaiter().GetResult())
                {
                    owner.Dispose();
                    return null;
                }
                acquired = TryAcquire(owner);
                if (!acquired)
                    throw new InvalidOperationException(Text("StudioInstance.AlreadyOpen"));
            }
            return new StudioInstance(owner, name, activate);
        }
        catch
        {
            if (acquired)
                owner.ReleaseMutex();
            owner.Dispose();
            throw;
        }
    }

    private static string SessionName()
    {
        string user;
        string session;
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            user = identity.User!.Value;
            using var process = Process.GetCurrentProcess();
            session = process.SessionId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        else
        {
            user = Environment.UserName;
            session = Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")
                ?? Environment.GetEnvironmentVariable("DISPLAY")
                ?? Environment.GetEnvironmentVariable("XDG_SESSION_ID")
                ?? "desktop";
        }
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(user + "\0" + session));
        return "ProAtmos.Studio." + Convert.ToHexString(hash.AsSpan(0, 16));
    }

    private static bool TryAcquire(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    private static async Task<bool> ForwardAsync(string name, string[] args)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(args);
        if (payload.Length > MaximumRequestBytes)
            throw new ArgumentException(Text("StudioInstance.ArgumentsTooLong"), nameof(args));
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = new CancellationTokenSource(Timeout);
        try
        {
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint id))
                AllowSetForegroundWindow(id);
            await pipe.WriteAsync(header, deadline.Token).ConfigureAwait(false);
            await pipe.WriteAsync(payload, deadline.Token).ConfigureAwait(false);
            var reply = new byte[1];
            await pipe.ReadExactlyAsync(reply, deadline.Token).ConfigureAwait(false);
            return reply[0] == 1;
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task ListenAsync(NamedPipeServerStream pipe, Action<string[]> activate, CancellationToken stop)
    {
        using (pipe)
        {
            var header = new byte[sizeof(int)];
            var reply = new byte[] { 1 };
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    deadline.CancelAfter(Timeout);
                    try
                    {
                        await pipe.ReadExactlyAsync(header, deadline.Token).ConfigureAwait(false);
                        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
                        if (size is < 2 or > MaximumRequestBytes)
                            continue;
                        var payload = new byte[size];
                        await pipe.ReadExactlyAsync(payload, deadline.Token).ConfigureAwait(false);
                        var args = JsonSerializer.Deserialize<string[]>(payload);
                        if (args is null || Array.Exists(args, arg => arg is null))
                            continue;
                        activate(args);
                        await pipe.WriteAsync(reply, deadline.Token).ConfigureAwait(false);
                        await pipe.ReadAsync(header.AsMemory(0, 1), deadline.Token).ConfigureAwait(false);
                    }
                    catch (Exception error) when (error is IOException or JsonException or OperationCanceledException)
                    {
                        if (!stop.IsCancellationRequested)
                            Trace.TraceInformation("Pro-Atmos activation interrupted: {0}", error.Message);
                    }
                    finally
                    {
                        pipe.Disconnect();
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        stop.Cancel();
        try { listener.GetAwaiter().GetResult(); }
        finally
        {
            stop.Dispose();
            owner.ReleaseMutex();
            owner.Dispose();
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
