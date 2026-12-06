[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ApplicationDirectory,
    [Parameter(Mandatory)][ValidateSet('win-x64', 'linux-x64')][string]$Platform,
    [Parameter(Mandatory)][string]$CacheDirectory,
    [switch]$Offline
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Set-StrictMode -Version Latest

if ($Platform -eq 'linux-x64' -and [Environment]::OSVersion.Platform -ne [PlatformID]::Unix) {
    throw 'The Linux payload must be staged on Linux to extract the verified AppImage.'
}

$application = (Resolve-Path -LiteralPath $ApplicationDirectory).ProviderPath
$cache = [System.IO.Path]::GetFullPath($CacheDirectory)
$media = Join-Path $application 'Media'
$null = New-Item -ItemType Directory -Force -Path $media,$cache
$version = 'mpv-0.7.0-bridge-0.9.0-r1'
$staged = Join-Path $media ('.player-stage-' + [Guid]::NewGuid().ToString('N'))
$destination = Join-Path $media $version
$backup = $null

function Get-VerifiedFile {
    param([string]$Name, [string]$Url, [string]$Sha256)

    $target = Join-Path $cache $Name
    if ((Test-Path -LiteralPath $target -PathType Leaf) -and (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $Sha256) {
        return $target
    }
    if ($Offline) { throw "Verified $Name is missing from the offline cache $cache." }

    $temporary = $target + '.' + [Guid]::NewGuid().ToString('N') + '.download'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $temporary
        if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $Sha256) {
            throw "SHA-256 mismatch for $Name."
        }
        Move-Item -LiteralPath $temporary -Destination $target -Force
        return $target
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
    }
}

function Save-Notice {
    param([string]$Name, [string]$Url, [string]$Sha256)
    $notice = Get-VerifiedFile $Name $Url $Sha256
    Copy-Item -LiteralPath $notice -Destination (Join-Path $staged "licenses/$Name")
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$mpvRelease = 'https://github.com/mgth/Omniphony/releases/download/mpv-v0.7.0/'
$bridgeRelease = 'https://github.com/harletty/harletty-bridge/releases/download/v0.9.0/'
$mpvSource = 'https://raw.githubusercontent.com/mgth/mpv/orender-v0.7.0.1/'
$mpvIntegrationSource = 'https://raw.githubusercontent.com/mgth/mpv-omniphony/e7cc05acc116ecfa88d6e38bea81388552daafe5/'
try {
    $null = New-Item -ItemType Directory -Path $staged,(Join-Path $staged 'licenses')
    if ($Platform -eq 'win-x64') {
        $mpvName = 'mpv-omniphony-v0.7.0-windows-x86_64.zip'
        $mpv = Get-VerifiedFile $mpvName ($mpvRelease + $mpvName) '26515E3E5A35F0990AA3D34F31AC0F1E2B46BB7BCEDFE8AFA40C38A2ECEBD315'
        [System.IO.Compression.ZipFile]::ExtractToDirectory($mpv, $staged)
        $bridgeName = 'harletty-bridge-v0.9.0-windows-x86_64.zip'
        $bridge = Get-VerifiedFile $bridgeName ($bridgeRelease + $bridgeName) '97D01AAA324BFD24D24608764A4FA1DC3ECB5725EC1C755093E33DE7E5030291'
        $required = @('mpv.exe', 'orender.dll', 'harletty_dolby_bridge.dll', 'harletty_dts_bridge.dll', 'harletty_iamf_bridge.dll')
    } else {
        $mpvName = 'mpv-omniphony-v0.7.0-linux-x86_64.AppImage'
        $mpv = Get-VerifiedFile $mpvName ($mpvRelease + $mpvName) '91DA9EAD41654F0FCDFDA0D9082CBA64F3771B72051A94836394131180FC8946'
        & chmod u+x -- $mpv
        if ($LASTEXITCODE -ne 0) { throw 'Could not set AppImage permissions.' }
        Push-Location -LiteralPath $staged
        try {
            & $mpv --appimage-extract | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Could not extract the verified mpv AppImage.' }
            Move-Item -LiteralPath 'squashfs-root' -Destination 'mpv'
        } finally {
            Pop-Location
        }
        $bridgeName = 'harletty-bridge-v0.9.0-linux-x86_64.zip'
        $bridge = Get-VerifiedFile $bridgeName ($bridgeRelease + $bridgeName) '46F506371E53BC27999D700F76E88DD12674AF251D4E556DECD5D19042403E2D'
        $required = @('mpv/usr/bin/mpv', 'mpv/usr/bin/liborender.so.0', 'libharletty_dolby_bridge.so', 'libharletty_dts_bridge.so', 'libharletty_iamf_bridge.so')
    }
    [System.IO.Compression.ZipFile]::ExtractToDirectory($bridge, $staged)
    foreach ($asset in 'binaural.yaml','pro_atmos.lua') {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "Assets/$asset") -Destination $staged
        $required += $asset
    }
    Save-Notice 'Omniphony-LICENSE.txt' 'https://raw.githubusercontent.com/mgth/Omniphony/mpv-v0.7.0/LICENSE' '3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986'
    Save-Notice 'Harletty-LICENSE.txt' 'https://raw.githubusercontent.com/harletty/harletty-bridge/v0.9.0/LICENSE' '0B137648922EBBB5E5D1188EC08B5E2E7873E7EAB282D039D8DB740CBA5BD805'
    Save-Notice 'mpv-Copyright.txt' ($mpvSource + 'Copyright') '95D6D8B6A0AF0AAAC23FADF922C2C7BB6E91B939D0912F2C8A40FAE6BC416B90'
    Save-Notice 'mpv-LICENSE.GPL.txt' ($mpvSource + 'LICENSE.GPL') 'EDAEF632CBB643E4E7A221717A6C441A4C1A7C918E6E4D56DEBC3D8739B233F6'
    Save-Notice 'mpv-LICENSE.LGPL.txt' ($mpvSource + 'LICENSE.LGPL') '72B672113D642CBB8EF5DCC76938DB801983C56E50B1400AB930F1A64D6DC8D9'
    $noticeName = 'THIRD-PARTY-NOTICES.md'
    $thirdParty = Get-VerifiedFile $noticeName ($mpvIntegrationSource + $noticeName) '78CCE2EECDC9B748167DD74B7CA28A9D08A339DF4FD72B32BFE435C96E3E0BFF'
    Copy-Item -LiteralPath $thirdParty -Destination (Join-Path $staged $noticeName)
    Copy-Item -LiteralPath (Join-Path $staged 'licenses/Omniphony-LICENSE.txt') -Destination (Join-Path $staged 'COPYING')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SOURCE.md') -Destination (Join-Path $staged 'licenses')

    $inventory = foreach ($name in $required) {
        $entry = Get-Item -LiteralPath (Join-Path $staged $name)
        if ($entry.PSIsContainer -or $entry.Length -eq 0) { throw "Invalid bundled player file: $name" }
        "{0}`t{1}" -f $entry.Length, $name
    }
    [System.IO.File]::WriteAllLines((Join-Path $staged 'verified-files.tsv'), [string[]]$inventory)
    if (Test-Path -LiteralPath $destination) {
        if (-not (Test-Path -LiteralPath (Join-Path $destination 'verified-files.tsv') -PathType Leaf)) {
            throw "Refusing to replace unrecognized player payload at $destination."
        }
        $backup = Join-Path $media ('.player-backup-' + [Guid]::NewGuid().ToString('N'))
        Move-Item -LiteralPath $destination -Destination $backup
    }
    Move-Item -LiteralPath $staged -Destination $destination
    if ($backup) { Remove-Item -LiteralPath $backup -Force -Recurse }
} catch {
    if ($backup -and (Test-Path -LiteralPath $backup) -and -not (Test-Path -LiteralPath $destination)) {
        Move-Item -LiteralPath $backup -Destination $destination
    }
    throw
} finally {
    if (Test-Path -LiteralPath $staged) { Remove-Item -LiteralPath $staged -Force -Recurse }
}
