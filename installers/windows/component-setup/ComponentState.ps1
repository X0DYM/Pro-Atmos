[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Prepare','Verify','Remove')][string]$Action,
    [Parameter(Mandatory)][string]$Owner
)

$ErrorActionPreference = 'Stop'
$receiptKey = 'SOFTWARE\Pro-Atmos\Components\EqualizerAPO-1.4.2-x64'
$apoKey = 'SOFTWARE\EqualizerAPO'
$arpKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\EqualizerAPO'
$policyKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Audio'
$policyValue = 'DisableProtectedAudioDG'
$effects = @('{eacd2258-fcac-4ff4-b36d-419e924a6d79}','{ec1cc9ce-faed-4822-828a-82a81a6f018f}')
$product = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'EqualizerAPO'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'Equalizer APO 1.4.2'
$registry = [Microsoft.Win32.Registry]::LocalMachine

function Retain { throw [InvalidOperationException]::new('Keep the shared or changed Equalizer APO installation.') }

function Read-Tree([string]$Root) {
    $files = [ordered]@{}
    if (![IO.Directory]::Exists($Root)) { return $files }
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push($Root)
    while ($pending.Count -gt 0) {
        $folder = $pending.Pop()
        if (([IO.File]::GetAttributes($folder) -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Retain }
        foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($folder)) {
            $attributes = [IO.File]::GetAttributes($entry)
            if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Retain }
            $name = $entry.Substring($Root.Length + 1)
            if (($attributes -band [IO.FileAttributes]::Directory) -ne 0) {
                $files[$name] = 'dir'
                $pending.Push($entry)
            } else {
                $files[$name] = (Get-FileHash -LiteralPath $entry -Algorithm SHA256).Hash
            }
        }
    }
    return $files
}

function Fingerprint-Key([string]$Path) {
    $key = $registry.OpenSubKey($Path)
    if (!$key) { return '' }
    try {
        $entries = foreach ($name in @($key.GetValueNames() | Sort-Object -CaseSensitive)) {
            if ($Path -eq $apoKey -and $name -eq 'ProAtmosProtectedAudioPolicyBefore') { continue }
            $value = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
            [ordered]@{ name=$name; type=$key.GetValueKind($name).ToString(); value=$value }
        }
        $children = foreach ($name in @($key.GetSubKeyNames() | Sort-Object -CaseSensitive)) {
            $child = Fingerprint-Key ($Path + '\' + $name)
            if ($Path -eq $apoKey -and $name -eq 'Child APOs' -and !$child) { continue }
            [ordered]@{ name=$name; contents=$child }
        }
        if (!$entries -and !$children) { return '' }
        return (ConvertTo-Json -Depth 10 -Compress -InputObject ([ordered]@{values=@($entries); children=@($children)}))
    } finally { $key.Dispose() }
}

function Check-EndpointUse {
    $pattern = (($effects | ForEach-Object { [regex]::Escape($_.Trim('{}')) }) -join '|')
    foreach ($flow in 'Render','Capture') {
        $devices = $registry.OpenSubKey("SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\$flow")
        if (!$devices) { continue }
        try {
            foreach ($endpoint in $devices.GetSubKeyNames()) {
                $fx = $devices.OpenSubKey($endpoint + '\FxProperties')
                if (!$fx) { continue }
                try {
                    foreach ($name in $fx.GetValueNames()) {
                        $value = $fx.GetValue($name)
                        if ($value -is [byte[]]) {
                            $hex = [BitConverter]::ToString($value)
                            foreach ($id in $effects) {
                                if ($hex.Contains([BitConverter]::ToString(([guid]$id).ToByteArray()))) { Retain }
                            }
                            if ([Text.Encoding]::Unicode.GetString($value) -match $pattern) { Retain }
                        } elseif (($value -join ' ') -match $pattern) { Retain }
                    }
                } finally { $fx.Dispose() }
            }
        } finally { $devices.Dispose() }
    }
    foreach ($prefix in 'SOFTWARE','SOFTWARE\WOW6432Node') {
        $installed = $registry.OpenSubKey("$prefix\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}")
        if ($installed) { $installed.Dispose(); Retain }
    }
    foreach ($app in 'Editor','DeviceSelector','VoicemeeterClient','Benchmark','UpdateChecker') {
        foreach ($running in @(Get-Process -Name $app -ErrorAction SilentlyContinue)) {
            try { if (!$running.Path -or $running.Path.StartsWith($product + '\', [StringComparison]::OrdinalIgnoreCase)) { Retain } }
            finally { $running.Dispose() }
        }
    }
}

function Check-Tree($Current, $Expected, [bool]$AllowMissing) {
    $properties = @($Expected.PSObject.Properties)
    if (!$AllowMissing -and $Current.Count -ne $properties.Count) { Retain }
    foreach ($name in $Current.Keys) {
        $match = $Expected.PSObject.Properties[$name]
        if (!$match -or $match.Value -cne $Current[$name]) { Retain }
    }
}

function Read-UninstallLink([string]$Root, [string]$ExpectedHash) {
    $path = Join-Path $Root 'Uninstall.lnk'
    $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        if ((Get-FileHash -InputStream $stream -Algorithm SHA256).Hash -cne $ExpectedHash) { Retain }
        $stream.Position = 0
        $header = New-Object byte[] 76
        if ($stream.Read($header, 0, $header.Length) -ne $header.Length -or [BitConverter]::ToUInt32($header, 0) -ne 76) { Retain }
        $runAsUser = 0x2000
        $installerLink = 0x1000
        $compatibilityLayer = 0x20000
        $launchFlags = [BitConverter]::ToUInt32($header, 20) -band ($runAsUser -bor $installerLink -bor $compatibilityLayer)
        $shell = New-Object -ComObject WScript.Shell
        try {
            $shortcut = $shell.CreateShortcut($path)
            try {
                if ($shortcut.TargetPath -ine (Join-Path $product 'Uninstall.exe') -or $shortcut.Arguments) { Retain }
                return (ConvertTo-Json -Compress -InputObject ([ordered]@{
                    target=$shortcut.TargetPath; arguments=$shortcut.Arguments; directory=$shortcut.WorkingDirectory
                    icon=$shortcut.IconLocation; description=$shortcut.Description; hotkey=$shortcut.Hotkey
                    style=$shortcut.WindowStyle; launchFlags=$launchFlags
                }))
            } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shortcut) }
        } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($shell) }
    } finally { $stream.Dispose() }
}

function Check-Links([string]$Root, $Current, $Record, [bool]$AllowMissing) {
    $name = 'Uninstall.lnk'
    $stored = $Record.links.PSObject.Properties[$name]
    if ($stored -and $stored.Name -ceq $name -and $Current.Keys -ccontains $name -and $Current[$name] -cne $stored.Value -and $Record.uninstallLink) {
        if ((Read-UninstallLink $Root $Current[$name]) -cne $Record.uninstallLink) { Retain }
        $comparison = [ordered]@{}
        foreach ($entry in $Current.Keys) { $comparison[$entry] = $Current[$entry] }
        $comparison[$name] = $stored.Value
        Check-Tree $comparison $Record.links $AllowMissing
    } else {
        Check-Tree $Current $Record.links $AllowMissing
    }
}

function Remove-TreeEntries([string]$Root, $Inventory) {
    if (![IO.Directory]::Exists($Root)) { return }
    foreach ($name in @($Inventory.Keys | Sort-Object Length -Descending)) {
        $target = [IO.Path]::GetFullPath([IO.Path]::Combine($Root, $name))
        if (!$target.StartsWith($Root + '\', [StringComparison]::OrdinalIgnoreCase)) { Retain }
        [OwnedFile]::Remove($target, $Inventory[$name])
    }
    [OwnedFile]::Remove($Root, 'dir')
}

function Remove-ComponentTree([string]$Root, $Inventory, $SnapshotFiles, [guid]$Owner) {
    $restart = $false
    foreach ($entry in $SnapshotFiles.PSObject.Properties) {
        if ($entry.Name -like '*.dll' -and !$Inventory.Contains($entry.Name)) {
            $source = Join-Path $Root $entry.Name
            if ([OwnedFile]::FinishDeferred($source, $entry.Value, $Owner)) { $restart = $true }
        }
    }
    foreach ($name in @($Inventory.Keys | Where-Object { $_ -like '*.dll' })) {
        $source = Join-Path $Root $name
        if ([OwnedFile]::RemoveOrDefer($source, $Inventory[$name], $Owner)) { $restart = $true }
        $Inventory.Remove($name)
    }
    Remove-TreeEntries $Root $Inventory
    return $restart
}

try {
    $parsed = [guid]::Empty
    if (![Environment]::Is64BitProcess -or ![guid]::TryParseExact($Owner, 'B', [ref]$parsed) -or $parsed -eq [guid]::Empty) { exit 17 }
    $ownerId = $parsed.ToString('B')
    $key = $registry.OpenSubKey($receiptKey, $Action -eq 'Remove')
    try {
        if ($Action -ne 'Prepare') {
            if (!$key) { exit 16 }
            $record = ConvertFrom-Json -InputObject ($key.GetValue('Snapshot', ''))
            if ($record.owner -ne $ownerId -or $record.menu -ne $menu) { Retain }
        }
        $files = Read-Tree $product
        $links = Read-Tree $menu
        $productState = Fingerprint-Key $apoKey
        $uninstallerState = Fingerprint-Key $arpKey
        if ($Action -eq 'Prepare') {
            if ($key) { Retain }
            $expected = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'payload.json') -Raw | ConvertFrom-Json
            $comparison = [ordered]@{}
            foreach ($entry in $files.Keys) {
                if ($entry -ne 'Uninstall.exe') { $comparison[$entry] = $files[$entry] }
            }
            Check-Tree $comparison $expected $false
            if (!$files.Contains('Uninstall.exe') -or !$links.Count) { Retain }
            foreach ($name in $links.Keys) {
                if ($name -notin @('Equalizer APO Configuration Editor.lnk','Configuration tutorial (online).lnk',
                        'Configuration reference (online).lnk','Equalizer APO Device Selector.lnk','Benchmark.lnk','Uninstall.lnk')) { Retain }
            }
            $protection = $registry.OpenSubKey($policyKey)
            try {
                $old = $protection.GetValue($policyValue, $null)
                if ($null -ne $old -and $protection.GetValueKind($policyValue) -ne 'DWord') { Retain }
            } finally { $protection.Dispose() }
            $record = [ordered]@{ owner=$ownerId; files=$files; links=$links; menu=$menu; apo=$productState; arp=$uninstallerState; policy=$old }
            if ($links.Contains('Uninstall.lnk')) {
                $record['uninstallLink'] = Read-UninstallLink $menu $links['Uninstall.lnk']
            }
            $json = ConvertTo-Json -InputObject $record -Depth 10 -Compress
            $key = $registry.CreateSubKey($receiptKey)
            $key.SetValue('Snapshot', $json)
            $key.Flush()
            exit 0
        }
        $started = $key.GetValue('Removing', 0) -eq 1
        Check-Tree $files $record.files $started
        Check-Links $menu $links $record $started
        if ($productState -cne $record.apo -and !($started -and !$productState)) { Retain }
        if ($uninstallerState -cne $record.arp -and !($started -and !$uninstallerState)) { Retain }
        Check-EndpointUse
        $registered = $false
        $registrations = @()
        foreach ($id in $effects) {
            $registrations += "SOFTWARE\Classes\CLSID\$id","SOFTWARE\Classes\AudioEngine\AudioProcessingObjects\$id"
            $registration = $registry.OpenSubKey("SOFTWARE\Classes\CLSID\$id\InprocServer32")
            if ($registration) {
                try { if ($registration.GetValue('') -ine (Join-Path $product 'EqualizerAPO.dll')) { Retain } }
                finally { $registration.Dispose() }
            }
        }
        if ($Action -eq 'Verify') { exit 0 }
        Add-Type -Path (Join-Path $PSScriptRoot 'OwnedFile.cs')
        $key.SetValue('Removing', 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        $key.Flush()
        $protection = $registry.OpenSubKey($policyKey, $true)
        try {
            if ($protection.GetValue($policyValue, $null) -eq 1 -and $protection.GetValueKind($policyValue) -eq 'DWord') {
                if ($null -eq $record.policy) { $protection.DeleteValue($policyValue, $false) }
                else { $protection.SetValue($policyValue, [int]$record.policy, [Microsoft.Win32.RegistryValueKind]::DWord) }
            }
        } finally { $protection.Dispose() }
        foreach ($path in $registrations) {
            $entry = $registry.OpenSubKey($path)
            if ($entry) { $entry.Dispose(); $registered = $true }
        }
        if ($registered) {
            $dll = Join-Path $product 'EqualizerAPO.dll'
            if (![IO.File]::Exists($dll)) { exit 17 }
            $regsvr = Start-Process -FilePath (Join-Path ([Environment]::SystemDirectory) 'regsvr32.exe') -ArgumentList @('/u','/s',('"' + $dll + '"')) -WindowStyle Hidden -Wait -PassThru
            $regsvr.Dispose()
            foreach ($path in $registrations) {
                $entry = $registry.OpenSubKey($path)
                if ($entry) { $entry.Dispose(); exit 17 }
            }
        }
        Remove-TreeEntries $menu $links
        $restart = Remove-ComponentTree $product $files $record.files $parsed
        $registry.DeleteSubKey($arpKey, $false)
        $registry.DeleteSubKey(($apoKey + '\Child APOs'), $false)
        $registry.DeleteSubKey($apoKey, $false)
    } finally { if ($key) { $key.Dispose() } }
    $registry.DeleteSubKeyTree($receiptKey, $false)
    if ($restart) { exit 10 }
    exit 0
} catch [InvalidOperationException] { exit 16 } catch { [Console]::Error.WriteLine($_.Exception.Message); exit 17 }
