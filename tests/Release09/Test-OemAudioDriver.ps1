[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$tool = Join-Path $root 'installers/windows/Install-OemAudioDriver.ps1'
$devices = @(Get-PnpDevice -Class Media -PresentOnly)
$candidate = Get-CimInstance Win32_PnPSignedDriver | Where-Object {
    $_.DeviceID -in $devices.InstanceId -and $_.InfName -match '^oem\d+\.inf$'
} | Select-Object -First 1
if (!$candidate) {
    Write-Output 'SKIP signed OEM media preflight: this machine has no matching installed OEM fixture.'
    return
}
$installed = Get-Item -LiteralPath (Join-Path $env:SystemRoot "INF/$($candidate.InfName)")
$hash = (Get-FileHash -LiteralPath $installed.FullName).Hash
$driverStore = Join-Path ([Environment]::SystemDirectory) 'DriverStore/FileRepository'
$package = Get-ChildItem -LiteralPath $driverStore -Filter *.inf -Recurse | Where-Object {
    $_.Length -eq $installed.Length -and (Get-FileHash -LiteralPath $_.FullName).Hash -eq $hash
} | Select-Object -First 1
if (!$package) { throw 'Installed OEM INF does not match an INF in a signed source package.' }

function Read-ActiveInf {
    (Get-PnpDeviceProperty -InstanceId $candidate.DeviceID -KeyName 'DEVPKEY_Device_DriverInfPath').Data
}

$active = Read-ActiveInf
$result = & $tool -InfPath $package.FullName -DeviceInstanceId $candidate.DeviceID
if (!$result.Signer -or $result.InfSha256 -ne $hash) { throw 'Failed to verify the OEM package.' }
& $tool -InfPath $package.FullName -DeviceInstanceId $candidate.DeviceID -Action Install -WhatIf | Out-Null
if ((Read-ActiveInf) -cne $active) { throw 'The dry run changed the selected driver.' }
Write-Output 'PASS signed driver, compatible device and no driver switch during WhatIf.'

$workspace = Join-Path ([IO.Path]::GetTempPath()) "pro-atmos-oem-check-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $workspace | Out-Null
$altered = Join-Path $workspace $package.Name
try {
    Copy-Item -LiteralPath $package.FullName -Destination $altered
    Add-Content -LiteralPath $altered -Value '[ProAtmosInvalid]', 'Altered=1'
    $rejected = $false
    try { & $tool -InfPath $altered -DeviceInstanceId $candidate.DeviceID | Out-Null }
    catch {
        if ($_.Exception.Message -notmatch 'Catalog signature') { throw }
        $rejected = $true
    }
    if (!$rejected) { throw 'An altered INF without a matching catalog was accepted.' }
} finally {
    if (Test-Path -LiteralPath $altered -PathType Leaf) { Remove-Item -LiteralPath $altered }
    Remove-Item -LiteralPath $workspace
}

$other = $devices | Where-Object { $_.InstanceId -ne $candidate.DeviceID } | Select-Object -First 1
if ($other) {
    $rejected = $false
    try { & $tool -InfPath $package.FullName -DeviceInstanceId $other.InstanceId | Out-Null }
    catch { $rejected = $true }
    if (!$rejected) { Write-Output 'Second present controller also matches this driver.' }
    else { Write-Output 'PASS incompatible controller rejected.' }
}
Write-Output 'PASS no matching signature rejected.'
