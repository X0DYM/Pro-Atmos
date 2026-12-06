[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDir,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
$package = (Resolve-Path -LiteralPath $PackageDir).Path
$source = Join-Path $root 'installers/windows'
$component = Join-Path $package 'AudioBackend'
$notices = Join-Path $package 'licenses/EqualizerAPO'
foreach ($directory in $component, $notices) { [void][IO.Directory]::CreateDirectory($directory) }

& (Join-Path $source 'component-setup/Build-Component.ps1') -OutputDirectory $component -SourcesDirectory $notices -Offline:$Offline
& (Join-Path $source 'endpoint-helper/Build-EndpointHelper.ps1') -OutputDirectory $component
foreach ($file in 'ProAtmosEndpoint.exe','EqualizerAPO-component-1.4.2.exe') {
    if (!(Test-Path -LiteralPath (Join-Path $component $file) -PathType Leaf)) { throw "Missing $file" }
}

foreach ($name in 'component-setup','endpoint-helper','third-party') {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $notices -Recurse -Force
}
Copy-Item -LiteralPath (Join-Path $source 'NOTICE.txt') -Destination $notices -Force
$support = [IO.Directory]::CreateDirectory((Join-Path $package 'Support')).FullName
foreach ($name in 'Install-OemAudioDriver.ps1','OEM-AUDIO-DRIVERS.md') {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination $support -Force
}
