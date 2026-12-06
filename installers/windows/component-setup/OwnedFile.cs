using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public static class OwnedFile
{
    private static readonly Stopwatch RetryClock = new Stopwatch();
    private const int RetryWindowMilliseconds = 32000;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, IntPtr security,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder output,
        uint capacity, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        ref byte delete, int size);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static extern bool RenameFileInformation(SafeFileHandle handle, int informationClass, IntPtr info, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool MoveFileEx(string oldName, string newName, uint flags);

    public static void Remove(string path, string expected)
    {
        RemoveWithRetry(path, expected, null);
    }

    public static bool RemoveOrDefer(string source, string expected, Guid owner)
    {
        string path = Path.GetFullPath(source);
        string destination = ComponentQuarantinePath(path, owner);
        if (PathExists(destination))
            throw new IOException("A deferred copy already exists for the component file: " + path);
        return RemoveWithRetry(path, expected, destination);
    }

    public static bool FinishDeferred(string source, string expected, Guid owner)
    {
        string path = Path.GetFullPath(source);
        string destination = ComponentQuarantinePath(path, owner);
        if (!PathExists(destination)) return false;
        if (PathExists(path))
            throw new IOException("The component file and its deferred copy both exist: " + path);
        return RemoveOnce(destination, expected, destination);
    }

    private static bool PathExists(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool RemoveWithRetry(string path, string expected, string destination)
    {
        int delay = 100;
        while (true)
        {
            try
            {
                return RemoveOnce(path, expected, null);
            }
            catch (Win32Exception error)
            {
                if (!IsLocked(error.NativeErrorCode)) throw;
                RetryClock.Start();
                long remaining = RetryWindowMilliseconds - RetryClock.ElapsedMilliseconds;
                if (remaining <= 0)
                {
                    if (destination == null) throw;
                    return RemoveOnce(path, expected, destination);
                }
                Thread.Sleep((int)Math.Min(delay, remaining));
                delay = Math.Min(1000, delay * 2);
            }
        }
    }

    private static string ComponentQuarantinePath(string source, Guid owner)
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!Environment.Is64BitProcess || owner == Guid.Empty || !Path.IsPathRooted(root))
            throw new IOException("The component owner or installation root could not be verified.");
        string product = Path.Combine(root, "EqualizerAPO") + Path.DirectorySeparatorChar;
        if (!source.StartsWith(product, StringComparison.OrdinalIgnoreCase) ||
            !String.Equals(Path.GetExtension(source), ".dll", StringComparison.OrdinalIgnoreCase))
            throw new IOException("The retained file is outside the verified component: " + source);
        using (var hash = SHA256.Create())
        {
            string pathId = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(source.ToUpperInvariant()))).Replace("-", "");
            return Path.Combine(root, ".ProAtmos-remove-" + owner.ToString("N") + "-" + pathId + ".dll");
        }
    }

    private static bool RemoveOnce(string path, string expected, string destination)
    {
        bool directory = expected == "dir";
        const uint stampAndDelete = 0x10080;
        const uint backupSemantics = 0x02000000;
        const uint openReparsePoint = 0x00200000;
        using (var handle = CreateFile(path, stampAndDelete | (directory ? 0u : 0x80000000u), 1,
            IntPtr.Zero, 3, backupSemantics | openReparsePoint, IntPtr.Zero))
        {
            VerifyHandle(handle, path, directory);
            if (directory) return MarkDeleted(handle, path, null);
            using (var stream = new FileStream(handle, FileAccess.Read))
            using (var hash = SHA256.Create())
            {
                if (BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "") != expected)
                    throw new IOException("The content of a component file changed: " + path);
                return MarkDeleted(handle, path, destination);
            }
        }
    }

    private static void VerifyHandle(SafeFileHandle handle, string path, bool directory)
    {
        if (handle.IsInvalid) throw OperationError("CreateFile", path);
        VerifyPath(handle, path);
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0 ||
            ((attributes & FileAttributes.Directory) != 0) != directory)
            throw new IOException("The type of a component file changed: " + path);
    }

    private static void VerifyPath(SafeFileHandle handle, string path)
    {
        var actual = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(handle, actual, (uint)actual.Capacity, 0);
        if (length == 0) throw OperationError("GetFinalPathNameByHandle", path);
        if (length >= actual.Capacity ||
            !String.Equals(actual.ToString(), @"\\?\" + Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))
            throw new IOException("The file moved outside the verified installation: " + path);
    }

    private static bool MarkDeleted(SafeFileHandle handle, string path, string destination)
    {
        byte delete = 1;
        if (SetFileInformationByHandle(handle, 4, ref delete, 1)) return false;
        var error = OperationError("SetFileInformationByHandle", path);
        if (destination == null || !IsLocked(error.NativeErrorCode)) throw error;

        string root = Path.GetDirectoryName(destination);
        using (var parent = CreateFile(root, 0x80, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero))
        {
            VerifyHandle(parent, root, true);
            DeferVerified(handle, path, destination, QueueForReboot);
            return true;
        }
    }

    private static void DeferVerified(SafeFileHandle handle, string path, string destination, Action<string> queue)
    {
        bool renamed = !String.Equals(path, destination, StringComparison.OrdinalIgnoreCase);
        if (renamed) Rename(handle, path, destination);
        try
        {
            VerifyPath(handle, destination);
            queue(destination);
        }
        catch (Exception error)
        {
            if (!(error is Win32Exception) && !(error is IOException)) throw;
            if (renamed)
            {
                try { Rename(handle, destination, path); }
                catch (Win32Exception rollback)
                {
                    throw new IOException("Unable to queue or restore the verified component file: " + destination,
                        new AggregateException(error, rollback));
                }
            }
            throw;
        }
    }

    private static void Rename(SafeFileHandle handle, string source, string destination)
    {
        byte[] name = Encoding.Unicode.GetBytes(destination + "\0");
        int size = 20 + name.Length;
        IntPtr information = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.WriteInt32(information, 0, 0);
            Marshal.WriteIntPtr(information, 8, IntPtr.Zero);
            Marshal.WriteInt32(information, 16, name.Length - 2);
            Marshal.Copy(name, 0, IntPtr.Add(information, 20), name.Length);
            if (!RenameFileInformation(handle, 3, information, size))
                throw OperationError("SetFileInformationByHandle (rename)", source);
        }
        finally { Marshal.FreeHGlobal(information); }
    }

    private static void QueueForReboot(string path)
    {
        if (!MoveFileEx(path, null, 4))
            throw OperationError("MoveFileEx (defer removal)", path);
    }

    private static bool IsLocked(int code)
    {
        return code == 5 || code == 32 || code == 33;
    }

    private static Win32Exception OperationError(string operation, string path)
    {
        int code = Marshal.GetLastWin32Error();
        return new Win32Exception(code, operation + " failed for " + path + ": " + new Win32Exception(code).Message);
    }
}
