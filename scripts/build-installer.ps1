[CmdletBinding()]
param(
    [string]$Iscc = (Join-Path $env:LOCALAPPDATA 'ProAtmosDeveloper/InnoSetup-7.1.1/ISCC.exe')
)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildManifest.ps1')
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$published = Join-Path $artifacts 'publish/win-x64'
$destination = Join-Path $artifacts 'ProAtmos-Setup-x64.exe'
$stage = Join-Path $artifacts ('.setup-' + [Guid]::NewGuid().ToString('N'))
$backup = Join-Path $stage 'previous.exe'

$compiler = Get-Command -Name $Iscc -CommandType Application | Select-Object -First 1
$signature = Get-AuthenticodeSignature -LiteralPath $compiler.Source
if ($signature.Status -ne 'Valid' -or
    $signature.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName, $false) -ne 'Pyrsys B.V.') {
    throw 'The Inno Setup compiler must have a valid Pyrsys B.V. signature.'
}
$compilerVersion = & $compiler.Source --version
if ($LASTEXITCODE -ne 0 -or $compilerVersion -notmatch '^7\.1\.1(?:\D|$)') {
    throw "Inno Setup 7.1.1 is required. Detected: $compilerVersion"
}

if (!(Test-Path -LiteralPath $artifacts -PathType Container)) {
    throw 'Publish Pro-Atmos with scripts/publish.ps1 before building the installer.'
}

$lock = [IO.File]::Open((Join-Path $artifacts '.publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
try {
    $exe = Get-Item -LiteralPath (Join-Path $published 'ProAtmos.Desktop.exe')
    $runtimePath = Join-Path $published 'ProAtmos.Desktop.runtimeconfig.json'
    $runtime = Get-Content -LiteralPath $runtimePath -Raw | ConvertFrom-Json
    if (!$runtime.runtimeOptions.includedFrameworks -or !(Test-Path -LiteralPath (Join-Path $published 'BUILD.txt') -PathType Leaf)) {
        throw 'Expected the verified self-contained win-x64 output from scripts/publish.ps1.'
    }
    $manifest = [IO.File]::ReadAllLines((Join-Path $published 'BUILD.txt'))
    Assert-Payload $published $manifest
    foreach ($inputName in 'scripts/setup/ProAtmos.iss','scripts/setup/ProAtmos.ico','scripts/build-installer.ps1','scripts/BuildManifest.ps1','scripts/windows/win-x64.files') {
        $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $root $inputName)).Hash
        if ($manifest -cnotcontains "$hash  $inputName") { throw "Installer input changed since publication: $inputName" }
    }

    $productVersion = $exe.VersionInfo.ProductVersion -replace '\+.*$', ''
    $fileVersion = $exe.VersionInfo.FileVersion
    if ($productVersion -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$' -or $fileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
        throw 'The published app has an unrecognized version.'
    }

    [void][IO.Directory]::CreateDirectory($stage)
    & $compiler.Source '--quiet' "--define=PackageDir=$published" "--define=AppVersion=$productVersion" "--define=FileVersion=$fileVersion" "--output-dir=$stage" (Join-Path $PSScriptRoot 'setup/ProAtmos.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }

    $built = Join-Path $stage 'ProAtmos-Setup-x64.exe'
    $digest = (Get-FileHash -LiteralPath $built -Algorithm SHA256).Hash
    if ([IO.File]::Exists($destination)) {
        [IO.File]::Replace($built, $destination, $backup)
    } else {
        [IO.File]::Move($built, $destination)
    }
    Write-Host "Pro-Atmos $productVersion | Inno Setup $compilerVersion | SHA-256 $digest"
    Write-Output $destination
} finally {
    $lock.Dispose()
    if ([IO.Directory]::Exists($stage)) {
        $stagedInstaller = Join-Path $stage 'ProAtmos-Setup-x64.exe'
        if ([IO.File]::Exists($stagedInstaller)) { [IO.File]::Delete($stagedInstaller) }
        if ([IO.File]::Exists($backup)) { [IO.File]::Delete($backup) }
        [IO.Directory]::Delete($stage)
    }
}
