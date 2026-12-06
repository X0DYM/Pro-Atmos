using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.ComponentModel;
using System.Text.Json;
using Microsoft.Win32;
using ProAtmos.Audio;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

internal static class EqualizerApoSetup
{
    public const string Releases = "https://sourceforge.net/projects/equalizerapo/files/1.4.2/";
    private const string Component = "EqualizerAPO-component-1.4.2.exe";
    private const string EndpointHelper = "ProAtmosEndpoint.exe";
    private const string ReceiptKey = @"Software\Pro-Atmos\Setup";
    private const string ReceiptValue = "AudioComponentOwner";
    private const string MachineReceipt = @"SOFTWARE\Pro-Atmos\Components\EqualizerAPO-1.4.2-x64";

    private sealed class SetupFailure(int code, string message) : IOException(message)
    {
        public int Code { get; } = code;
    }

    public static async Task RunAsync(IProgress<string> progress, CancellationToken token)
        => await EnsureComponentAsync(progress, token);

    private static async Task<Guid?> EnsureComponentAsync(IProgress<string>? progress, CancellationToken token)
    {
        if (DirectWindowsEffect.InstallDirectory() is not null)
        {
            progress?.Report(Text("Setup.AlreadyInstalled"));
            return null;
        }
        if (RegisteredVersion() is not null)
            throw new InvalidOperationException(Text("Setup.Damaged"));
        progress?.Report(Text("Setup.OfflineInstall"));
        Guid owner;
        using (var receipt = Registry.CurrentUser.CreateSubKey(ReceiptKey))
        {
            if (!Guid.TryParse(receipt.GetValue(ReceiptValue) as string, out owner) || owner == Guid.Empty)
            {
                owner = Guid.NewGuid();
                receipt.SetValue(ReceiptValue, owner.ToString("B"));
                receipt.Flush();
            }
        }
        int result = await ExecuteAsync(Component, ["/S", $"/PROATMOSCOMPONENT={owner:B}"], true, token);
        if (result != 0 || !IsSupportedInstallation())
        {
            if (result == 16 && IsSupportedInstallation()) return null;
            await VerifyRollbackAsync(owner);
            throw new SetupFailure(result == 0 ? 17 : result, Text("Setup.InstallVerify", result));
        }
        progress?.Report(Text("Setup.Installed"));
        return owner;
    }

    public static Task<bool> AttachAsync(string endpointId, IProgress<string> progress, CancellationToken token)
    {
        if (!EndpointIdentity.TryGetGuid(endpointId, out var guid))
            throw new ArgumentException(Text("Setup.OutputMissing"), nameof(endpointId));
        return AttachGuidAsync(guid, progress, token);
    }

    private static async Task<bool> AttachGuidAsync(Guid guid, IProgress<string>? progress, CancellationToken token)
    {
        string sid = CallerSid();
        if (await ExecuteAsync(EndpointHelper, ["--probe", guid.ToString("B")], false, token) == 21)
            throw new SetupFailure(21, Text("Setup.OutputDisconnected"));
        Guid? fresh = await EnsureComponentAsync(progress, token);
        try
        {
            if (!IsSupportedInstallation())
                throw new SetupFailure(22, Text("Setup.DeviceSelectorVersion"));
            progress?.Report(Text("Setup.Attaching"));
            string[] args = ["--attach", guid.ToString("B"), sid];
            int result = await ExecuteAsync(EndpointHelper, args, false, token);
            if (result == 23) result = await ExecuteAsync(EndpointHelper, args, true, token);
            if (result is not (0 or 10))
                throw new SetupFailure(result, Text("Setup.AttachError", result));
            int readback = await ExecuteAsync(EndpointHelper, ["--probe", guid.ToString("B")], false, CancellationToken.None);
            if (readback != 0)
                throw new SetupFailure(readback, Text("Setup.AttachReadback", readback));
            progress?.Report(result == 10 ? Text("Setup.RequiresRestart")
                : Text("Setup.Attached"));
            return result == 10;
        }
        catch when (fresh is not null)
        {
            await VerifyRollbackAsync(fresh.Value);
            throw;
        }
    }

    public static async Task<int> RunInstallerCommandAsync(string[] args)
    {
        try
        {
            if (args is ["--setup-output", var id] && Guid.TryParseExact(id, "B", out var guid) && guid != Guid.Empty)
                return await AttachGuidAsync(guid, null, CancellationToken.None) ? 10 : 0;
            if (args is not ["--cleanup-setup"]) return 2;
            bool profilesDetached = DirectWindowsEffect.RemoveOwnedUserProfiles();
            string sid = CallerSid();
            int owned = await ExecuteAsync(EndpointHelper, ["--probe-owned", sid], false, CancellationToken.None);
            int detach = owned switch
            {
                20 => 0,
                0 => await ExecuteAsync(EndpointHelper, ["--detach-owned", sid], true, CancellationToken.None),
                _ => owned
            };
            if (detach is not (0 or 10)) return detach;
            if (!profilesDetached) return 16;
            using var receipt = Registry.CurrentUser.OpenSubKey(ReceiptKey);
            if (!Guid.TryParse(receipt?.GetValue(ReceiptValue) as string, out var owner)) return detach;
            int cleanup = await ReleaseComponentAsync(owner);
            return cleanup == 0 ? detach : cleanup;
        }
        catch (SetupFailure error) { return error.Code; }
        catch (Win32Exception error) { return error.NativeErrorCode; }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException) { return 17; }
    }

    private static async Task<int> ReleaseComponentAsync(Guid owner)
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var ownership = machine.OpenSubKey(MachineReceipt);
        int result = 0;
        if (ownership is not null)
        {
            if (ownership.GetValue("Snapshot") is not string snapshot) return 16;
            try
            {
                using var json = JsonDocument.Parse(snapshot);
                if (!json.RootElement.TryGetProperty("owner", out var value) || value.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(value.GetString(), out var recorded) || recorded != owner) return 16;
            }
            catch (JsonException) { return 16; }
            if (!DirectWindowsEffect.RestoreFreshSetupConfig(owner)) return 16;
            result = await ExecuteAsync(Component, ["/S", $"/PROATMOSCLEANIFUNUSED={owner:B}"], true, CancellationToken.None);
        }
        if (result is 0 or 10)
        {
            using var receipt = Registry.CurrentUser.OpenSubKey(ReceiptKey, true);
            if (Guid.TryParse(receipt?.GetValue(ReceiptValue) as string, out var recorded) && recorded == owner)
                receipt!.DeleteValue(ReceiptValue, false);
        }
        return result;
    }

    private static async Task VerifyRollbackAsync(Guid owner)
    {
        int result = await ReleaseComponentAsync(owner);
        if (result == 16)
            throw new SetupFailure(result, Text("Setup.SharedPreserved"));
        if (result is not (0 or 10))
            throw new SetupFailure(result, Text("Setup.RollbackError", result));
    }

    private static string CallerSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new InvalidOperationException(Text("Setup.CallerIdentity"));
    }

    private static bool IsSupportedInstallation() => RegisteredVersion() == "1.4.2" && DirectWindowsEffect.InstallDirectory() is not null;

    private static string? RegisteredVersion()
    {
        using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var entry = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EqualizerAPO");
        return entry?.GetValue("DisplayVersion") as string;
    }

    private static async Task<int> ExecuteAsync(string file, string[] arguments, bool elevate, CancellationToken token)
    {
        string name = $"AudioBackend/{file}";
        string path = Path.Combine(AppContext.BaseDirectory, "AudioBackend", file);
        using var image = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        string manifest = Path.Combine(AppContext.BaseDirectory, "BUILD.txt");
        var rows = File.ReadLines(manifest).SkipWhile(line => line != "Packaged files excluding BUILD.txt (SHA-256):").Skip(1);
        string? row = rows.SingleOrDefault(line => line.Length == 66 + name.Length && line[64..] == "  " + name);
        if (row is null || !Convert.ToHexString(await SHA256.HashDataAsync(image, token)).Equals(row[..64], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(Text("Setup.PayloadChecksum", file));
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(path)
        {
            UseShellExecute = elevate, CreateNoWindow = !elevate, WorkingDirectory = Environment.SystemDirectory,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        if (elevate) start.Verb = "runas";
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(Text("Setup.HelperLaunch"));
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
