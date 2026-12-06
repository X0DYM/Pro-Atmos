param(
    [string] $DotNet,
    [string] $Git,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$root = Split-Path $project

function Find-Executable([string] $name, [string[]] $candidates) {
    $application = Get-Command $name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($application) { return $application.Source }
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { return $candidate }
    }
    throw "Missing VST3 build tool: $name"
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$visualStudio = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $visualStudio) {
    $visualStudio = & $vswhere -all -latest -products '*' -property installationPath
}
if ($LASTEXITCODE -ne 0 -or -not $visualStudio) { throw 'VST3 requires Visual Studio Build Tools with x64 C++.' }
$devShell = Join-Path $visualStudio 'Common7\Tools\Microsoft.VisualStudio.DevShell.dll'
Import-Module -Name $devShell
Enter-VsDevShell -VsInstallPath $visualStudio -SkipAutomaticLocation -DevCmdArguments '-arch=x64 -host_arch=x64'
Find-Executable 'cl.exe' @() | Out-Null

$cmake = Find-Executable 'cmake.exe' @((Join-Path $visualStudio 'Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin\cmake.exe'))
$ctest = Join-Path (Split-Path $cmake) 'ctest.exe'
$ninja = Find-Executable 'ninja.exe' @((Join-Path $visualStudio 'Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja\ninja.exe'))
$python = Find-Executable 'python.exe' @()
if (-not $Git) {
    $gitApplications = @(Get-Command 'git.exe' -CommandType Application -All -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source)
    $desktopInstall = Join-Path $env:LOCALAPPDATA 'GitHubDesktop'
    if (Test-Path -LiteralPath $desktopInstall -PathType Container) {
        $gitApplications += @(Get-ChildItem -LiteralPath $desktopInstall -Filter 'app-*' -Directory |
            Sort-Object Name -Descending | ForEach-Object { Join-Path $_.FullName 'resources\app\git\cmd\git.exe' })
    }
    $gitApplications += Join-Path $env:ProgramFiles 'Git\cmd\git.exe'
    foreach ($candidate in $gitApplications) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            $gitVersion = & $candidate --version 2>$null
            if ($LASTEXITCODE -eq 0 -and $gitVersion -like 'git version *') {
                $Git = $candidate
                break
            }
        }
    }
    if (-not $Git) { throw 'A working git.exe is required for the VST3 vendor bundle.' }
}
if (-not $DotNet) {
    $version = (Get-Content -Raw -LiteralPath (Join-Path $root 'global.json') | ConvertFrom-Json).sdk.version
    $DotNet = Find-Executable 'dotnet.exe' @((Join-Path $env:LOCALAPPDATA "ProAtmosDeveloper\dotnet-$version\dotnet.exe"))
}
$vendors = Join-Path $root 'artifacts\vst3-dependencies'
$prepare = @((Join-Path $project 'prepare-vendors.py'), $vendors, '--git', $Git)
if ($Offline) { $prepare += '--offline' }
& $python @prepare
if ($LASTEXITCODE -ne 0) { throw 'VST3 vendor preparation failed.' }

Push-Location $project
$previousCompilerLanguage = $env:VSLANG
$env:VSLANG = '1033'
try {
    & $cmake --preset windows-x64 "-DCMAKE_MAKE_PROGRAM=$ninja" "-DPROATMOS_DOTNET=$DotNet"
    if ($LASTEXITCODE -ne 0) { throw 'VST3 configuration failed.' }
    & $cmake --build --preset windows-x64
    if ($LASTEXITCODE -ne 0) { throw 'VST3 build failed.' }
    & $ctest --preset windows-x64
    if ($LASTEXITCODE -ne 0) { throw 'VST3 checks failed.' }
} finally {
    $env:VSLANG = $previousCompilerLanguage
    Pop-Location
}
