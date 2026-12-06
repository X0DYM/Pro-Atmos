using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Media;

internal sealed record PlayerPayload(string Directory, string Executable, string Renderer, string[] Bridges);

internal static class PlayerPackage
{
    private const string VersionFolder = "mpv-0.7.0-bridge-0.9.0-r1";
    private const string Receipt = "verified-files.tsv";
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pro-Atmos", "Media");
    private static string DirectoryPath => Path.Combine(Root, VersionFolder);
    internal static string SpeakerConfigDirectory => Path.Combine(Root, "SpeakerLayouts");
    private static readonly string[] WindowsBridges = ["harletty_dolby_bridge.dll", "harletty_dts_bridge.dll", "harletty_iamf_bridge.dll"];
    private static readonly string[] LinuxBridges = ["libharletty_dolby_bridge.so", "libharletty_dts_bridge.so", "libharletty_iamf_bridge.so"];
    private const string LinuxExecutable = "mpv/usr/bin/mpv";
    private const string LinuxRenderer = "mpv/usr/bin/liborender.so.0";
    private static readonly string[] WindowsRequired = ["mpv.exe", "orender.dll", "pro_atmos.lua", "binaural.yaml", .. WindowsBridges];
    private static readonly string[] LinuxRequired = [LinuxExecutable, LinuxRenderer, "pro_atmos.lua", "binaural.yaml", .. LinuxBridges];

    private const string PlayerRelease = "https://github.com/mgth/Omniphony/releases/download/mpv-v0.7.0/";
    private const string BridgeRelease = "https://github.com/harletty/harletty-bridge/releases/download/v0.9.0/";
    private sealed record Archive(string Url, string Hash, long Bytes);
    private static readonly Archive WindowsPlayer = new(PlayerRelease + "mpv-omniphony-v0.7.0-windows-x86_64.zip",
        "26515E3E5A35F0990AA3D34F31AC0F1E2B46BB7BCEDFE8AFA40C38A2ECEBD315", 75242081);
    private static readonly Archive LinuxPlayer = new(PlayerRelease + "mpv-omniphony-v0.7.0-linux-x86_64.AppImage",
        "91DA9EAD41654F0FCDFDA0D9082CBA64F3771B72051A94836394131180FC8946", 95513080);
    private static readonly Archive WindowsBridge = new(BridgeRelease + "harletty-bridge-v0.9.0-windows-x86_64.zip",
        "97D01AAA324BFD24D24608764A4FA1DC3ECB5725EC1C755093E33DE7E5030291", 2115895);
    private static readonly Archive LinuxBridge = new(BridgeRelease + "harletty-bridge-v0.9.0-linux-x86_64.zip",
        "46F506371E53BC27999D700F76E88DD12674AF251D4E556DECD5D19042403E2D", 2343492);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };

    internal static bool IsReady => FindPayload() is { } payload &&
        (payload.Directory != DirectoryPath || InventoryMatches());

    internal static PlayerPayload Resolve() => FindPayload() ??
        throw new FileNotFoundException(Text("Media.MissingPlayer"));

    private static PlayerPayload? FindPayload()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "Media", VersionFolder);
        foreach (var directory in new[] { bundled, DirectoryPath })
        {
            if (!PresentFile(Path.Combine(directory, Receipt))) continue;
            if (OperatingSystem.IsWindows() && WindowsRequired.All(name => PresentFile(Path.Combine(directory, name))))
                return new(directory, Path.Combine(directory, "mpv.exe"), Path.Combine(directory, "orender.dll"), WindowsBridges);
            if (OperatingSystem.IsLinux() && LinuxRequired.All(name => PresentFile(Path.Combine(directory, name))))
                return new(directory, Path.Combine(directory, LinuxExecutable), Path.Combine(directory, LinuxRenderer), LinuxBridges);
        }
        return null;
    }

    private static bool PresentFile(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: > 0 }; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal static async Task EnsureInstalledAsync(IProgress<string>? progress, CancellationToken token, bool allowDownload)
    {
        if (IsReady) return;
        if (!allowDownload) throw new FileNotFoundException(Text("Media.MissingPlayer"));
        if ((!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) || RuntimeInformation.OSArchitecture != Architecture.X64)
            throw new InvalidOperationException(Text("Media.RestorePlayer"));
        Directory.CreateDirectory(Root);
        using var installationLock = await AcquireLockAsync(token).ConfigureAwait(false);
        if (IsReady) return;
        var stage = Path.Combine(Root, ".install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        string? backup = null;
        try
        {
            progress?.Report(Text("Media.LoadOmniphony"));
            if (OperatingSystem.IsLinux())
                await ExtractAppImageAsync(stage, token).ConfigureAwait(false);
            else
                await UnpackAsync(WindowsPlayer, stage, token).ConfigureAwait(false);
            progress?.Report(Text("Media.LoadHarletty"));
            await UnpackAsync(OperatingSystem.IsLinux() ? LinuxBridge : WindowsBridge, stage, token).ConfigureAwait(false);
            await WriteAssetAsync(stage, "binaural.yaml", token).ConfigureAwait(false);
            await WriteAssetAsync(stage, "pro_atmos.lua", token).ConfigureAwait(false);
            string[] required = OperatingSystem.IsLinux() ? LinuxRequired : WindowsRequired;
            if (!required.All(name => PresentFile(Path.Combine(stage, name))))
                throw new InvalidDataException(Text("Media.BadArchive"));
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var files = Directory.EnumerateFiles(stage, "*", options).Select(file => Path.GetRelativePath(stage, file));
            var inventory = files.Concat(required).Distinct(StringComparer.Ordinal)
                .Select(name => $"{new FileInfo(Path.Combine(stage, name)).Length}\t{name}").ToArray();
            await File.WriteAllLinesAsync(Path.Combine(stage, Receipt), inventory, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(DirectoryPath))
            {
                backup = Path.Combine(Root, ".previous-" + Guid.NewGuid().ToString("N"));
                Directory.Move(DirectoryPath, backup);
            }
            Directory.Move(stage, DirectoryPath);
            if (backup is not null) TryDeletePrevious(backup);
            progress?.Report(Text("Media.PlayerReady"));
        }
        catch
        {
            if (backup is not null && Directory.Exists(backup) && !Directory.Exists(DirectoryPath))
                Directory.Move(backup, DirectoryPath);
            throw;
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
        }
    }

    private static bool InventoryMatches()
    {
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(DirectoryPath, Receipt)))
            {
                var fields = line.Split('\t');
                if (fields.Length != 2 || !long.TryParse(fields[0], out long length) || length < 0)
                    return false;
                string path = fields[1];
                if (Path.IsPathRooted(path) || path.Split('/', '\\').Any(segment => segment is "" or "." or "..")) return false;
                var file = new FileInfo(Path.Combine(DirectoryPath, path));
                if (!file.Exists || file.Length != length) return false;
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void TryDeletePrevious(string directory)
    {
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static async Task WriteAssetAsync(string stage, string name, CancellationToken token)
    {
        await using var source = typeof(PlayerPackage).Assembly.GetManifestResourceStream("ProAtmos.Media." + name)
            ?? throw new InvalidDataException(Text("Media.MissingSettings", name));
        await using var target = File.Create(Path.Combine(stage, name));
        await source.CopyToAsync(target, token).ConfigureAwait(false);
    }

    private static async Task<FileStream> AcquireLockAsync(CancellationToken token)
    {
        for (;;)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(Path.Combine(Root, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (OperatingSystem.IsLinux() ? ex.HResult == 11 : (ex.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task ExtractAppImageAsync(string stage, CancellationToken token)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        string image = Path.Combine(stage, "download.AppImage");
        await DownloadAsync(LinuxPlayer, image, token).ConfigureAwait(false);
        File.SetUnixFileMode(image, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        var start = new ProcessStartInfo(image)
        {
            WorkingDirectory = stage, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false
        };
        start.ArgumentList.Add("--appimage-extract");
        using var process = Process.Start(start) ?? throw new IOException(Text("Media.LaunchFailed"));
        try
        {
            await Task.WhenAll(process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token),
                process.StandardError.BaseStream.CopyToAsync(Stream.Null, token), process.WaitForExitAsync(token)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        string unpacked = Path.Combine(stage, "squashfs-root");
        if (process.ExitCode != 0 || !Directory.Exists(unpacked)) throw new InvalidDataException(Text("Media.BadArchive"));
        Directory.Move(unpacked, Path.Combine(stage, "mpv"));
        File.Delete(image);
    }

    private static async Task UnpackAsync(Archive archive, string stage, CancellationToken token)
    {
        string zip = Path.Combine(stage, "download.tmp");
        await DownloadAsync(archive, zip, token).ConfigureAwait(false);
        await Task.Run(() => ZipFile.ExtractToDirectory(zip, stage), token).ConfigureAwait(false);
        File.Delete(zip);
    }

    private static async Task DownloadAsync(Archive archive, string file, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        using var response = await Http.GetAsync(archive.Url, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var remote = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
        await using (var local = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
        {
            byte[] buffer = new byte[81920];
            int read;
            long received = 0;
            while ((read = await remote.ReadAsync(buffer, deadline.Token).ConfigureAwait(false)) > 0)
            {
                received += read;
                if (received > archive.Bytes) throw new InvalidDataException(Text("Media.DownloadLarge"));
                await local.WriteAsync(buffer.AsMemory(0, read), deadline.Token).ConfigureAwait(false);
            }
            if (received != archive.Bytes) throw new InvalidDataException(Text("Media.DownloadIncomplete"));
        }
        await using var source = File.OpenRead(file);
        byte[] actual = await SHA256.HashDataAsync(source, token).ConfigureAwait(false);
        if (!actual.AsSpan().SequenceEqual(Convert.FromHexString(archive.Hash)))
            throw new InvalidDataException(Text("Media.DownloadHash"));
    }

}
