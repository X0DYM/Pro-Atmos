function Test-NativeDesktop([string] $Executable) {
    if (Get-Process -Name 'ProAtmos.Desktop' -ErrorAction SilentlyContinue) {
        throw 'Close existing Pro-Atmos Studio windows before running the native launcher check.'
    }

    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

public static class ProAtmosReleaseDesktop
{
    public static string Check(string executable)
    {
        string name = "ProAtmosRelease_" + Guid.NewGuid().ToString("N");
        IntPtr desktop = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
        if (desktop == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error());

        try
        {
            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf(typeof(StartupInfo)),
                Desktop = @"WinSta0\" + name
            };
            var command = new StringBuilder("\"" + executable + "\"");
            ProcessInfo launched;
            if (!CreateProcessW(executable, command, IntPtr.Zero, IntPtr.Zero, false,
                    0, IntPtr.Zero, null, ref startup, out launched))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(launched.Thread);
            try
            {
                using (var process = Process.GetProcessById(launched.Pid))
                try
                {
                    var timeout = Stopwatch.StartNew();
                    while (!process.HasExited && timeout.Elapsed < TimeSpan.FromSeconds(15))
                    {
                        IntPtr window = FindWindow(desktop, (uint)process.Id);
                        if (window != IntPtr.Zero)
                        {
                            uint dpi = GetDpiForWindow(window);
                            if (!PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero) || !process.WaitForExit(7000))
                                throw new InvalidOperationException("The desktop window did not close normally.");
                            uint code;
                            if (!GetExitCodeProcess(launched.Process, out code))
                                throw new Win32Exception(Marshal.GetLastWin32Error());
                            if (code != 0)
                                throw new InvalidOperationException("Desktop terminated with code " + code);
                            return "PASS desktop executable opened a native Windows window (DPI " + dpi + ") on a private desktop and exited cleanly.";
                        }
                        Thread.Sleep(100);
                    }
                    throw new InvalidOperationException("No visible Pro-Atmos window from the launched process.");
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        process.Kill();
                        process.WaitForExit();
                    }
                }
            }
            finally { CloseHandle(launched.Process); }
        }
        finally { CloseDesktop(desktop); }
    }

    private static IntPtr FindWindow(IntPtr desktop, uint process)
    {
        IntPtr result = IntPtr.Zero;
        EnumDesktopWindows(desktop, delegate(IntPtr window, IntPtr parameter)
        {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != process || !IsWindowVisible(window))
                return true;
            var title = new StringBuilder(128);
            GetWindowTextW(window, title, title.Capacity);
            if (title.ToString() != "Pro-Atmos")
                return true;
            result = window;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    private delegate bool EnumWindow(IntPtr window, IntPtr parameter);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, XChars, YChars, FillColor, Flags;
        public short ShowWindow, ReservedBytes;
        public IntPtr ReservedPointer, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int Pid, Tid;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindow callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(IntPtr window, StringBuilder title, int length);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr pa, IntPtr ta,
        bool inherit, uint flags, IntPtr environment, string directory, ref StartupInfo startup, out ProcessInfo result);
}
'@
    [ProAtmosReleaseDesktop]::Check($Executable)
}
