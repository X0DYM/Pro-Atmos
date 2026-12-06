using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace ProAtmos.Direct;

internal static partial class DirectWindowsEffect
{
    private const string ComponentReceipt = @"SOFTWARE\Pro-Atmos\Components\EqualizerAPO-1.4.2-x64";
    private const string DeviceRoot = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio";
    private const string ProfileLockFile = "pro-atmos-profile.lock";
    private const string RootConfigFile = "config.txt";
    private static readonly byte[] NeutralInclude = Encoding.UTF8.GetBytes("\r\nDevice: all\r\n" + Include + "\r\n");
    private static readonly Guid[] EqualizerEffects =
        [new("eacd2258-fcac-4ff4-b36d-419e924a6d79"), new("ec1cc9ce-faed-4822-828a-82a81a6f018f")];

    internal static bool RemoveOwnedUserProfiles()
    {
        try
        {
            if (InstallDirectory() is not { } install)
                return true;
            using var caller = WindowsIdentity.GetCurrent();
            return caller.User is { } user && RemoveOwnedProfiles(ConfigDirectory(install), user.Value);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return false;
        }
    }

    internal static bool RemoveOwnedProfiles(string directory, string sid)
    {
        var managed = Path.Combine(directory, ManagedFile);
        if (!File.Exists(managed))
            return true;
        using var transaction = LockProfile(directory);
        if (IsReparse(directory) || IsReparse(managed))
            return false;
        var profiles = ParseProfiles(managed).ToList();
        if (!MatchesBytes(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles))))
            return false;
        if (profiles.RemoveAll(profile => profile.OwnerSid == sid) > 0)
            WriteAtomic(managed, Encoding.UTF8.GetBytes(FormatProfiles(profiles)));
        return true;
    }

    internal static bool RestoreFreshSetupConfig(Guid owner)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var receipt = machine.OpenSubKey(ComponentReceipt);
            if (receipt?.GetValue("Snapshot") is not string json)
                return false;
            using var snapshot = JsonDocument.Parse(json);
            if (!Guid.TryParseExact(snapshot.RootElement.GetProperty("owner").GetString(), "B", out var recorded)
                || recorded != owner || owner == Guid.Empty)
                return false;
            if (receipt.GetValue("Removing") is 1)
                return true;

            var install = InstallDirectory();
            string component = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO");
            string directory = Path.Combine(component, "config");
            if (!string.Equals(install, component, StringComparison.OrdinalIgnoreCase) || IsReparse(component)
                || !string.Equals(ConfigDirectory(component), directory, StringComparison.OrdinalIgnoreCase)
                || EqualizerIsAttached(machine))
                return false;

            var baseline = snapshot.RootElement.GetProperty("files").EnumerateObject()
                .Where(entry => entry.Name.StartsWith(@"config\", StringComparison.OrdinalIgnoreCase))
                .ToDictionary(entry => entry.Name[7..], entry => entry.Value.GetString()!, StringComparer.OrdinalIgnoreCase);
            if (!baseline.TryGetValue(RootConfigFile, out var neutral) || neutral != Hash([]))
                return false;
            return RestoreFreshConfigDirectory(directory, baseline);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    internal static bool RestoreFreshConfigDirectory(string directory, IReadOnlyDictionary<string, string> baseline)
    {
        string main = Path.Combine(directory, RootConfigFile);
        string profile = Path.Combine(directory, ManagedFile);
        string lockPath = Path.Combine(directory, ProfileLockFile);
        if (!File.Exists(main) || IsReparse(directory) || IsReparse(main)
            || File.Exists(lockPath) && IsReparse(lockPath))
            return false;
        bool hadLock = File.Exists(lockPath);
        bool restored = false;
        try
        {
            using var transaction = LockProfile(directory);
            if (transaction.Length != 0)
                return false;
            byte[] mainBytes = File.ReadAllBytes(main);
            byte[] emptyProfile = Encoding.UTF8.GetBytes(FormatProfiles([]));
            if (mainBytes.Length != 0 && !mainBytes.SequenceEqual(NeutralInclude))
                return false;
            if (File.Exists(profile) && (IsReparse(profile) || !MatchesBytes(profile, emptyProfile)))
                return false;
            var directories = new List<string>();
            var files = new Dictionary<string, string>();
            if (!CollectGeneratedConfig(directory, baseline, directories, files))
                return false;

            if (!MatchesBytes(main, mainBytes))
                return false;
            if (mainBytes.Length != 0)
                WriteAtomic(main, []);
            foreach (var (file, hash) in files)
            {
                if (!MatchesHash(file, hash))
                    return false;
                File.Delete(file);
            }
            foreach (string folder in directories)
                Directory.Delete(folder);
            if (File.Exists(profile))
            {
                if (!MatchesBytes(profile, emptyProfile))
                    return false;
                File.Delete(profile);
            }
            restored = true;
            return true;
        }
        finally
        {
            if ((restored || !hadLock) && File.Exists(lockPath) && MatchesBytes(lockPath, []))
                File.Delete(lockPath);
        }
    }

    private static bool CollectGeneratedConfig(string directory, IReadOnlyDictionary<string, string> baseline,
        List<string> directories, Dictionary<string, string> files)
    {
        foreach (string path in Directory.EnumerateFileSystemEntries(directory))
        {
            string name = Path.GetFileName(path);
            if (IsReparse(path))
                return false;
            if (name is RootConfigFile or ManagedFile or ProfileLockFile)
                continue;
            if (baseline.TryGetValue(name, out string? original) && (original == "dir" && Directory.Exists(path)
                || original != "dir" && File.Exists(path) && MatchesHash(path, original)))
                continue;
            if (!Directory.Exists(path) || !CollectRoomAssets(path, name, files))
                return false;
            directories.Add(path);
        }
        return true;
    }

    private static bool CollectRoomAssets(string path, string name, Dictionary<string, string> files)
    {
        int separator = name.LastIndexOf('-');
        if (separator <= 0 ||
            !int.TryParse(name.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int rate)
            || rate is < 1000 or > 1_536_000)
            return false;
        RoomStyle style = name.StartsWith("pro-atmos-room-wide-v1-", StringComparison.Ordinal) ? RoomStyle.Wide : RoomStyle.Natural;
        bool adjustable = !name.StartsWith("pro-atmos-v2-", StringComparison.Ordinal);
        if (name != HeadphoneApoProfile.AssetDirectory(rate, style, adjustable))
            return false;

        var expected = Directory.CreateTempSubdirectory("pro-atmos-room-");
        try
        {
            if (adjustable)
                HeadphoneApoProfile.WriteAdjustableProfile(expected.FullName, rate, style);
            else
                HeadphoneApoProfile.WriteProfile(expected.FullName, rate);
            foreach (string entry in Directory.EnumerateFileSystemEntries(path))
            {
                string reference = Path.Combine(expected.FullName, Path.GetFileName(entry));
                if (!File.Exists(reference) || IsReparse(entry) || !File.Exists(entry))
                    return false;
                string hash = FileHash(reference);
                if (!MatchesHash(entry, hash))
                    return false;
                files.Add(entry, hash);
            }
            return true;
        }
        finally
        {
            foreach (var file in expected.EnumerateFiles())
                file.Delete();
            expected.Delete();
        }
    }

    private static bool EqualizerIsAttached(RegistryKey machine)
    {
        foreach (string flow in new[] { "Render", "Capture" })
        {
            using var endpoints = machine.OpenSubKey(Path.Combine(DeviceRoot, flow));
            if (endpoints is null)
                return true;
            foreach (string endpoint in endpoints.GetSubKeyNames())
            {
                using var effects = endpoints.OpenSubKey($@"{endpoint}\FxProperties");
                if (effects is not null && effects.GetValueNames().Any(name => ContainsEqualizer(effects.GetValue(name))))
                    return true;
            }
        }
        return false;
    }

    private static bool ContainsEqualizer(object? value)
    {
        if (value is byte[] bytes)
        {
            if (EqualizerEffects.Any(id => bytes.AsSpan().IndexOf(id.ToByteArray()) >= 0))
                return true;
            value = Encoding.Unicode.GetString(bytes);
        }
        string? text = value as string ?? (value is string[] values ? string.Join(' ', values) : null);
        return text is not null && EqualizerEffects.Any(id => text.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsReparse(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool MatchesBytes(string path, byte[] bytes) =>
        !IsReparse(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);

    private static bool MatchesHash(string path, string hash) => !IsReparse(path) && FileHash(path) == hash;

    private static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
