[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)] [string] $PackageDirectory,
    [string] $EvidenceDirectory,
    [switch] $CheckWindow
)

$ErrorActionPreference = 'Stop'
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$products = @('ProAtmos.Desktop.exe', 'ProAtmos.exe')
$manifest = Join-Path $package 'BUILD.txt'
$reportRoot = if ($EvidenceDirectory) {
    [IO.Directory]::CreateDirectory($EvidenceDirectory).FullName
} else {
    Join-Path ([IO.Path]::GetTempPath()) ('ProAtmos-Release09-' + [Guid]::NewGuid().ToString('N'))
}
$null = [IO.Directory]::CreateDirectory($reportRoot)

function Invoke-PackageApplication([string] $Name, [string[]] $ArgumentList) {
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $package $Name))
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $reportRoot
    $start.Arguments = ($ArgumentList | ForEach-Object { '"' + $_ + '"' }) -join ' '
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(30000)) {
            $process.Kill()
            $process.WaitForExit()
            throw "$Name timed out."
        }
        if ($process.ExitCode -ne 0) { throw "$Name returned $($process.ExitCode). $($stderr.Result)" }
        return $stdout.Result.Trim()
    } finally { $process.Dispose() }
}

$verify = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'scripts\BuildManifest.ps1'
. $verify
Assert-Payload $package ([IO.File]::ReadAllLines($manifest))

$statePaths = @(
    (Join-Path $env:LOCALAPPDATA 'ProAtmos\preferences.json'),
    (Join-Path $env:LOCALAPPDATA 'ProAtmos\user-interface.json')
)
$apo = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\EqualizerAPO' -ErrorAction SilentlyContinue
if ($apo) {
    $config = if ($apo.ConfigPath) { $apo.ConfigPath } elseif ($apo.InstallPath) { Join-Path $apo.InstallPath 'config' }
    if ($config -and (Test-Path -LiteralPath $config -PathType Container)) {
        $statePaths += Get-ChildItem -LiteralPath $config -Filter '*.txt' -File | Select-Object -ExpandProperty FullName
    }
}
function State-Hashes {
    foreach ($path in $statePaths) {
        if (Test-Path -LiteralPath $path -PathType Leaf) { (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
        else { '(missing)' }
    }
}
$before = @(State-Hashes)
$version = Invoke-PackageApplication $products[0] @('--version')
$actualVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $package $products[0])).ProductVersion
$expected = ($actualVersion -split '\+', 2)[0]
if ($version -ne $expected) { throw "Desktop executable returned '$version'. Expected '$expected'." }
$report = Join-Path $reportRoot 'windows-endpoints.txt'
$null = Invoke-PackageApplication $products[1] @('--diagnostics', $report)
if (!(Test-Path -LiteralPath $report -PathType Leaf)) { throw 'Packaged diagnostic report is missing.' }
$text = [IO.File]::ReadAllText($report, [Text.UTF8Encoding]::new($false, $true))
if (!$text.Contains($expected) -or $text.Length -lt 50) { throw 'Packaged diagnostic report is incomplete.' }
if ($CheckWindow) {
    . (Join-Path $PSScriptRoot 'NativeDesktop.ps1')
    Test-NativeDesktop (Join-Path $package $products[0])
}
$after = @(State-Hashes)
if (Compare-Object $before $after -SyncWindow 0) { throw 'User preferences or APO configuration changed during read-only verification.' }
Write-Output "PASS $expected package manifest, desktop executable, native Windows endpoint diagnostic, preference/APO hashes unchanged."
Write-Output $report
