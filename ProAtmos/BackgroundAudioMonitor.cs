using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Principal;
using ProAtmos.Audio;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos;

internal static class BackgroundAudioMonitor
{
    private static readonly TimeSpan FallbackInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan DeviceSettleTime = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    private static string InstanceName
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return $@"Global\ProAtmos.AudioMonitor.{identity.User?.Value
                ?? throw new InvalidOperationException(Text("Setup.MonitorUser"))}";
        }
    }

    internal static bool IsRunning
    {
        get
        {
            if (!Mutex.TryOpenExisting(InstanceName, out var instance))
                return false;
            instance.Dispose();
            return true;
        }
    }

    internal static void Run()
    {
        string name = InstanceName;
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Stop");
        using var instance = new Mutex(false, name);
        if (!TryAcquire(instance, TimeSpan.Zero))
            return;

        try { WatchEndpoints(stop); }
        finally { instance.ReleaseMutex(); }
    }

    internal static int StopAndWait()
    {
        string name = InstanceName;
        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, name + ".Stop");
        stop.Set();
        var elapsed = Stopwatch.StartNew();
        bool observed = false;
        do
        {
            if (Mutex.TryOpenExisting(name, out var instance))
            {
                observed = true;
                using (instance)
                {
                    var remaining = StopTimeout - elapsed.Elapsed;
                    if (!TryAcquire(instance, remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero))
                        return 2;
                    instance.ReleaseMutex();
                }
            }
            if (!HasHiddenPeer())
                return observed ? 0 : 3;
            observed = true;
            Thread.Sleep(100);
        }
        while (elapsed.Elapsed < StopTimeout);
        return 2;
    }

    private static bool HasHiddenPeer()
    {
        if (Environment.ProcessPath is not { } executable)
            return false;
        bool found = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
            {
                if (process.Id == Environment.ProcessId || found)
                    continue;
                try
                {
                    found = process.MainWindowHandle == IntPtr.Zero &&
                        string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception)
                {
                    Trace.WriteLine(error);
                }
            }
        }
        return found;
    }

    private static bool TryAcquire(Mutex mutex, TimeSpan timeout)
    {
        try { return mutex.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private static void WatchEndpoints(WaitHandle stop)
    {
        using var changed = new AutoResetEvent(false);
        WaitHandle[] signals = [stop, changed];
        PlaybackDeviceWatcher? watcher = null;
        try
        {
            while (!stop.WaitOne(0))
            {
                TimeSpan wait = FallbackInterval;
                try
                {
                    watcher ??= new PlaybackDeviceWatcher(() => RequestRefresh(changed));
                    if (RefreshConfiguredOutputs())
                        wait = RetryInterval;
                }
                catch (Exception error) when (IsDeviceError(error))
                {
                    Trace.TraceWarning("Pro-Atmos could not check audio endpoints (0x{0:X8}).", error.HResult);
                    StopWatching(ref watcher);
                    wait = RetryInterval;
                }

                int signal = WaitHandle.WaitAny(signals, wait);
                if (signal == 0 || signal == 1 && stop.WaitOne(DeviceSettleTime))
                    break;
            }
        }
        finally { StopWatching(ref watcher); }
    }

    private static void RequestRefresh(EventWaitHandle signal)
    {
        try { signal.Set(); }
        catch (ObjectDisposedException) { }
    }

    private static void StopWatching(ref PlaybackDeviceWatcher? watcher)
    {
        try { watcher?.Dispose(); }
        catch (Exception error) when (IsDeviceError(error))
        {
            Trace.TraceWarning("Pro-Atmos could not unregister the audio endpoint watcher (0x{0:X8}).", error.HResult);
        }
        finally { watcher = null; }
    }

    private static bool RefreshConfiguredOutputs()
    {
        if (!DirectWindowsEffect.IsAnyConfigured())
            return false;

        bool retry = false;
        foreach (var endpoint in PlaybackDevices.GetOutputs())
        {
            var attachment = DirectEffectProbe.ReadAttachment(endpoint.Id);
            if (attachment.EqualizerPostMixAttached is not true || attachment.EnhancementsDisabled is true)
                continue;
            try { DirectWindowsEffect.RefreshChangedLayout(endpoint.Id); }
            catch (Exception error) when (IsDeviceError(error))
            {
                Trace.TraceWarning("Pro-Atmos could not refresh a configured endpoint (0x{0:X8}).", error.HResult);
                retry |= error is COMException || error is IOException && (error.HResult & 0xFFFF) == 32;
            }
        }
        return retry;
    }

    private static bool IsDeviceError(Exception error) => error is COMException or InvalidOperationException
        or SecurityException or IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException;
}
