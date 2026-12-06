[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'High')]
param(
    [Parameter(Mandatory)][string]$InfPath,
    [Parameter(Mandatory)][string]$DeviceInstanceId,
    [ValidateSet('Check', 'Stage', 'Install')][string]$Action = 'Check'
)

$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess -or [Environment]::OSVersion.Version.Build -lt 22000) {
    throw 'Запустите 64-разрядный PowerShell в Windows 11.'
}

$inf = Get-Item -LiteralPath $InfPath
if ($inf -isnot [IO.FileInfo] -or $inf.Extension -ne '.inf' -or
    $inf.FullName -match '[?*]' -or $inf.FullName.Length -ge 260) {
    throw 'Укажите один файл INF из распакованного официального пакета в локальной папке.'
}
if ($inf.FullName.StartsWith('\\')) {
    throw 'Скопируйте распакованный пакет производителя в локальную папку.'
}

$device = Get-PnpDevice -Class Media -PresentOnly |
    Where-Object InstanceId -EQ $DeviceInstanceId | Select-Object -First 1
if ($null -eq $device) { throw 'Указанный аудиоконтроллер класса Media сейчас отсутствует в Windows.' }

if (-not ('ProAtmos.OemDriverInspection' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace ProAtmos
{
    public static class OemDriverInspection
    {
        private static readonly Guid Media = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");
        private const uint EnumerateSingleInf = 0x10000;
        private const uint IncludeExcludedDrivers = 0x800;
        private const uint CompatibleDriverList = 2;
        private const int NoMoreItems = 259;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SignerInfo
        {
            public uint Size;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Catalog;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Signer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string SignerVersion;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfo
        {
            public uint Size;
            public Guid ClassGuid;
            public uint DeviceInstance;
            public UIntPtr Reserved;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct InstallParameters
        {
            public uint Size, Flags, FlagsEx;
            public IntPtr Parent, FileCallback, FileContext, FileQueue, ClassInstallReserved;
            public uint Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DriverPath;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DriverInfo
        {
            public uint Size, DriverType;
            public UIntPtr Reserved;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Description;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Manufacturer;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Provider;
            public System.Runtime.InteropServices.ComTypes.FILETIME Date;
            public ulong Version;
        }

        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupDiGetINFClassW(string path, out Guid classGuid, StringBuilder className,
            uint capacity, IntPtr required);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupVerifyInfFileW(string path, IntPtr platform, ref SignerInfo signer);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern IntPtr SetupDiCreateDeviceInfoList(IntPtr classGuid, IntPtr parent);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr list);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupDiOpenDeviceInfoW(IntPtr list, string id, IntPtr parent, uint flags,
            ref DeviceInfo device);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupDiGetDeviceInstallParamsW(IntPtr list, ref DeviceInfo device,
            ref InstallParameters parameters);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupDiSetDeviceInstallParamsW(IntPtr list, ref DeviceInfo device,
            ref InstallParameters parameters);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiBuildDriverInfoList(IntPtr list, ref DeviceInfo device, uint type);
        [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool SetupDiEnumDriverInfoW(IntPtr list, ref DeviceInfo device, uint type, uint index,
            ref DriverInfo driver);

        public static string VerifySignature(string infPath)
        {
            var name = new StringBuilder(32);
            Guid classGuid;
            Ensure(SetupDiGetINFClassW(infPath, out classGuid, name, 32, IntPtr.Zero), "Class");
            if (classGuid != Media)
                throw new InvalidOperationException("Пакет INF не относится к классу Media.");
            var info = new SignerInfo { Size = (uint)Marshal.SizeOf(typeof(SignerInfo)) };
            Ensure(SetupVerifyInfFileW(infPath, IntPtr.Zero, ref info), "Catalog signature");
            return info.Signer;
        }

        public static bool IsCompatible(string infPath, string deviceId)
        {
            IntPtr list = SetupDiCreateDeviceInfoList(IntPtr.Zero, IntPtr.Zero);
            Ensure(list != new IntPtr(-1), "Create device list");
            try
            {
                var device = new DeviceInfo { Size = (uint)Marshal.SizeOf(typeof(DeviceInfo)) };
                Ensure(SetupDiOpenDeviceInfoW(list, deviceId, IntPtr.Zero, 0, ref device), "Open device");
                var parameters = new InstallParameters { Size = (uint)Marshal.SizeOf(typeof(InstallParameters)) };
                Ensure(SetupDiGetDeviceInstallParamsW(list, ref device, ref parameters), "Read driver search parameters");
                parameters.Flags |= EnumerateSingleInf;
                parameters.FlagsEx |= IncludeExcludedDrivers;
                parameters.DriverPath = infPath;
                Ensure(SetupDiSetDeviceInstallParamsW(list, ref device, ref parameters), "Set driver search parameters");
                Ensure(SetupDiBuildDriverInfoList(list, ref device, CompatibleDriverList), "Build compatible driver list");
                var driver = new DriverInfo { Size = (uint)Marshal.SizeOf(typeof(DriverInfo)) };
                bool compatible = SetupDiEnumDriverInfoW(list, ref device, CompatibleDriverList, 0, ref driver);
                if (!compatible && Marshal.GetLastWin32Error() != NoMoreItems)
                    Ensure(false, "Enumerate compatible drivers");
                return compatible;
            }
            finally { SetupDiDestroyDeviceInfoList(list); }
        }

        private static void Ensure(bool succeeded, string operation)
        {
            if (succeeded) return;
            int error = Marshal.GetLastWin32Error();
            throw new InvalidOperationException(operation + " (Windows 0x" + error.ToString("X8") + ")",
                new Win32Exception(error));
        }
    }
}
'@
}

$signer = [ProAtmos.OemDriverInspection]::VerifySignature($inf.FullName)
if (![ProAtmos.OemDriverInspection]::IsCompatible($inf.FullName, $device.InstanceId)) {
    throw 'Windows не подтвердила соответствие INF выбранному аудиоконтроллеру.'
}
$digest = (Get-FileHash -LiteralPath $inf.FullName -Algorithm SHA256).Hash
[pscustomobject]@{
    Device = $device.FriendlyName
    Package = $inf.Name
    Signer = $signer
    InfSha256 = $digest
    Status = 'Подпись INF и соответствие контроллеру проверены Windows.'
}
if ($Action -eq 'Check') { return }

$operation = if ($Action -eq 'Install') {
    'Добавить пакет в хранилище и установить на всех совместимых контроллерах по ранжированию Windows'
} else { 'Добавить пакет в хранилище драйверов' }
if (!$PSCmdlet.ShouldProcess($inf.FullName, $operation)) { return }
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Для этого действия запустите PowerShell от имени администратора.'
    }
} finally { $identity.Dispose() }

if ((Get-FileHash -LiteralPath $inf.FullName -Algorithm SHA256).Hash -cne $digest) {
    throw 'Файл INF изменился после проверки.'
}
[void][ProAtmos.OemDriverInspection]::VerifySignature($inf.FullName)
$arguments = @('/add-driver', $inf.FullName)
if ($Action -eq 'Install') { $arguments += '/install' }
& (Join-Path ([Environment]::SystemDirectory) 'pnputil.exe') @arguments
if ($LASTEXITCODE -eq 3010) {
    Write-Output 'Операция завершена. Для применения изменений требуется перезагрузка.'
} elseif ($LASTEXITCODE -ne 0) {
    throw "PnPUtil вернул код $LASTEXITCODE."
} elseif ($Action -eq 'Install') {
    Get-PnpDeviceProperty -InstanceId $device.InstanceId -KeyName 'DEVPKEY_Device_DriverInfPath' |
        Select-Object @{ Name = 'ActiveInf'; Expression = { $_.Data } }
}
