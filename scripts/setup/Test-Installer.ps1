[CmdletBinding()]
param(
    [string]$Installer = (Join-Path $PSScriptRoot '../../artifacts/ProAtmos-Setup-x64.exe'),
    [string]$PublishedExe = (Join-Path $PSScriptRoot '../../artifacts/publish/win-x64/ProAtmos.exe'),
    [string]$PreviousInstaller,
    [ValidateSet('russian','english','chinesesimplified')] [string]$Language = 'russian'
)

$ErrorActionPreference = 'Stop'
$installerPath = (Resolve-Path -LiteralPath $Installer).Path
$publishedPath = (Resolve-Path -LiteralPath $PublishedExe).Path
$previousPath = if ($PreviousInstaller) { (Resolve-Path -LiteralPath $PreviousInstaller).Path }
$temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$testRoot = Join-Path $temporaryRoot ("ProAtmos setup test " + [guid]::NewGuid().ToString('N'))
$installationPath = Join-Path $testRoot 'application'
$installedExe = Join-Path $installationPath 'ProAtmos.exe'
$desktopExe = Join-Path $installationPath 'ProAtmos.Desktop.exe'
$vstBundle = Join-Path $env:LOCALAPPDATA 'Programs/Common/VST3/ProAtmos.vst3'
$registryBranch = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'
$productKey = '{DA10203E-E123-4D56-8212-39E9901CCEEE}_is1'
$runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$runValue = 'ProAtmosAudioMonitor'
$programs = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$desktop = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$shortcutPath = Join-Path $programs 'Pro-Atmos.lnk'
$desktopShortcut = Join-Path $desktop 'Pro-Atmos.lnk'

function Get-ProductEntries([string]$hive) {
    Get-ChildItem -LiteralPath "${hive}:\$registryBranch" -ErrorAction SilentlyContinue |
        ForEach-Object { Get-ItemProperty -LiteralPath $_.PSPath } |
        Where-Object { $_.PSChildName -eq $productKey -or $_.DisplayName -eq 'Pro-Atmos' }
}

function Get-UserDataSnapshot {
    $paths = @(
        (Join-Path $env:LOCALAPPDATA 'ProAtmos/preferences.json'),
        (Join-Path $env:LOCALAPPDATA 'ProAtmos/user-interface.json'),
        (Join-Path $env:LOCALAPPDATA 'ProAtmos/variants.json'),
        (Join-Path $env:LOCALAPPDATA 'Pro-Atmos/Media')
    )
    foreach ($path in $paths) {
        if (Test-Path -LiteralPath $path -PathType Leaf) {
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        } elseif (Test-Path -LiteralPath $path -PathType Container) {
            $files = Get-ChildItem -LiteralPath $path -Recurse -File | Sort-Object -Property FullName
            foreach ($file in $files) {
                '{0}|{1}' -f $file.FullName.Substring($path.Length), (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            }
        } else {
            'absent'
        }
    }
}

function Invoke-CheckedProcess([string]$Path, [string[]]$Arguments) {
    $process = Start-Process -FilePath $Path -ArgumentList $Arguments -WindowStyle Hidden -PassThru
    try {
        if (!$process.WaitForExit(60000)) {
            throw "$([IO.Path]::GetFileName($Path)) did not exit within 60 seconds."
        }
        if ($process.ExitCode -ne 0) {
            throw "$([IO.Path]::GetFileName($Path)) exited with code $($process.ExitCode)."
        }
    } finally {
        $process.Dispose()
    }
}

function Invoke-TestInstall([string]$LogName, [string]$SetupPath = $installerPath, [string[]]$ExtraArguments = @()) {
    $log = Join-Path $testRoot $LogName
    $setupLanguage = if ($SetupPath -eq $previousPath -and $Language -eq 'chinesesimplified') { 'english' } else { $Language }
    $arguments = @(
        '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', "/LANG=$setupLanguage",
        "/DIR=`"$installationPath`"", "/LOG=`"$log`""
    ) + $ExtraArguments
    Invoke-CheckedProcess $SetupPath $arguments
}

function Get-TestBackground {
    Get-CimInstance Win32_Process -Filter "Name = 'ProAtmos.exe'" | Where-Object {
        [string]::Equals($_.ExecutablePath, $installedExe, [StringComparison]::OrdinalIgnoreCase) -and
        $_.CommandLine -match '\s--background\s*$'
    }
}

function Assert-TestBackground([bool]$Enabled) {
    $command = (Get-ItemProperty -LiteralPath $runKey -Name $runValue -ErrorAction SilentlyContinue).$runValue
    $expectedCommand = if ($Enabled) { '"{0}" --background' -f $installedExe }
    if ($command -cne $expectedCommand) {
        throw 'Setup did not preserve the expected current-user background startup command.'
    }

    $deadline = [Diagnostics.Stopwatch]::StartNew()
    do {
        $processes = @(Get-TestBackground)
        if ($processes.Count -eq [int]$Enabled) {
            if ($Enabled) {
                $process = Get-Process -Id $processes[0].ProcessId
                try {
                    if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
                        throw 'Background audio monitor opened a window.'
                    }
                } finally {
                    $process.Dispose()
                }
            }
            return
        }
        Start-Sleep -Milliseconds 200
    } while ($deadline.Elapsed.TotalSeconds -lt 15)
    throw 'The expected number of background audio monitors did not start or stop.'
}

function Get-TestEntry {
    $matchingEntry = @(Get-ProductEntries HKCU | Where-Object {
        $_.PSChildName -eq $productKey -and $_.InstallLocation -and [string]::Equals(
            $_.InstallLocation.TrimEnd('\'), $installationPath,
            [StringComparison]::OrdinalIgnoreCase)
    })
    if ($matchingEntry.Count -ne 1) {
        throw 'Expected one Windows uninstaller entry for the temporary installation.'
    }

    $matchingEntry[0]
}

function Get-TestUninstaller {
    $uninstaller = (Get-TestEntry).UninstallString.Trim('"')
    if (![string]::Equals([IO.Path]::GetDirectoryName($uninstaller), $installationPath, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetFileName($uninstaller) -notmatch '^unins[0-9]+\.exe$' -or
        !(Test-Path -LiteralPath $uninstaller -PathType Leaf)) {
        throw 'The Windows entry does not reference an uninstaller within the isolated test directory.'
    }
    $uninstaller
}

$audioComponentPaths = @('HKLM:\SOFTWARE\EqualizerAPO', (Join-Path $env:ProgramFiles 'EqualizerAPO'))
if (Test-Path -LiteralPath $vstBundle) { throw 'Use an isolated Windows user without an existing ProAtmos.vst3 bundle.' }
if ($env:ProgramW6432) { $audioComponentPaths += Join-Path $env:ProgramW6432 'EqualizerAPO' }
if ($audioComponentPaths | Where-Object { Test-Path -LiteralPath $_ }) {
    throw 'The uninstall hook changes machine-wide Equalizer APO profiles. Run this smoke test on a disposable Windows VM without Equalizer APO.'
}
if (@(Get-ProductEntries HKCU).Count -or @(Get-ProductEntries HKLM).Count -or
    (Test-Path -LiteralPath $shortcutPath) -or (Test-Path -LiteralPath $desktopShortcut) -or
    (Get-ItemProperty -LiteralPath $runKey -Name $runValue -ErrorAction SilentlyContinue)) {
    throw 'Pro-Atmos is already installed or has existing shortcuts. Run this smoke test on a fresh Windows VM.'
}

$initialUserData = @(Get-UserDataSnapshot)
$expectedHash = (Get-FileHash -LiteralPath $publishedPath -Algorithm SHA256).Hash
$expectedVersion = (Get-Item -LiteralPath $publishedPath).VersionInfo.ProductVersion -replace '\+.*$', ''
New-Item -ItemType Directory -Path $testRoot | Out-Null
$uninstalled = $false
try {
    if ($previousPath) {
        Invoke-TestInstall 'previous-version.log' $previousPath
        $previousVersion = (Get-TestEntry).DisplayVersion
        if (!$previousVersion -or $previousVersion -eq $expectedVersion) {
            throw 'The previous installer did not register a different version.'
        }
    }

    Invoke-TestInstall 'install.log'
    $uninstaller = Get-TestUninstaller
    if (@(Get-ProductEntries HKCU).Count -ne 1 -or (Get-TestEntry).DisplayVersion -ne $expectedVersion) {
        throw 'Setup did not register exactly one copy of the expected version.'
    }
    if (!(Test-Path -LiteralPath $installedExe -PathType Leaf) -or
        (Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -ne $expectedHash) {
        throw 'Installed executable does not match the published executable.'
    }
    if (!(Test-Path -LiteralPath $shortcutPath -PathType Leaf)) {
        throw 'The Start menu shortcut was not created.'
    }
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    if (![string]::Equals($shortcut.TargetPath, $desktopExe, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The Start menu shortcut targets a different executable.'
    }
    $publishDirectory = Split-Path -Parent $publishedPath
    foreach ($relative in 'ProAtmos.Desktop.exe','AudioBackend/ProAtmosEndpoint.exe','AudioBackend/EqualizerAPO-component-1.4.2.exe') {
        $installed = Join-Path $installationPath $relative
        $published = Join-Path $publishDirectory $relative
        if ((Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $published -Algorithm SHA256).Hash) {
            throw "Installed file does not match the published artifact: $relative"
        }
    }
    $module = 'Contents/x86_64-win/ProAtmos.vst3'
    if ((Get-FileHash -LiteralPath (Join-Path $vstBundle $module)).Hash -cne
        (Get-FileHash -LiteralPath (Join-Path $installationPath "VST3/ProAtmos.vst3/$module")).Hash) {
        throw 'The installed per-user VST3 module differs from the verified application payload.'
    }
    $font = 'Contents/Resources/fonts/NotoSansSC-Regular.otf'
    $fontLicense = 'licenses/OFL-NotoSansSC.txt'
    $publishedFont = Join-Path $publishDirectory "VST3/ProAtmos.vst3/$font"
    if (Test-Path -LiteralPath $publishedFont -PathType Leaf) {
        $fontHash = (Get-FileHash -LiteralPath $publishedFont -Algorithm SHA256).Hash
        if ((Get-FileHash -LiteralPath (Join-Path $vstBundle $font) -Algorithm SHA256).Hash -cne $fontHash -or
            !(Test-Path -LiteralPath (Join-Path $vstBundle "Contents/Resources/$fontLicense") -PathType Leaf) -or
            !(Test-Path -LiteralPath (Join-Path $installationPath $fontLicense) -PathType Leaf)) {
            throw 'The bundled CJK font or its license was not installed.'
        }
        Write-Output 'PASS install: bundled CJK font and license are present.'
    }
    if (Test-Path -LiteralPath $desktopShortcut) {
        throw 'Setup created a desktop shortcut by default.'
    }
    Write-Output 'PASS install: Windows per-user registration and Start menu shortcut.'
    if ($previousPath) {
        Write-Output "PASS upgrade: $previousVersion to $expectedVersion in the same directory and Windows entry."
    }
    Assert-TestBackground $true
    $duplicate = Start-Process -FilePath $installedExe -ArgumentList '--background' -WindowStyle Hidden -PassThru
    try {
        if (!$duplicate.WaitForExit(10000)) {
            $duplicate.Kill()
            throw 'A second audio monitor did not exit.'
        }
        if ($duplicate.ExitCode -ne 0) { throw 'Duplicate audio monitor failed.' }
    } finally {
        $duplicate.Dispose()
    }
    Assert-TestBackground $true
    Write-Output 'PASS background: one hidden monitor and a correctly quoted sign-in command.'

    $report = Join-Path $testRoot 'diagnostics report.txt'
    Invoke-CheckedProcess $installedExe @('--diagnostics', "`"$report`"")
    if (!(Test-Path -LiteralPath $report -PathType Leaf) -or
        (Get-Content -LiteralPath $report -Raw -Encoding UTF8) -notmatch 'Pro-Atmos') {
        throw 'Installed application did not write the diagnostic report.'
    }
    Write-Output 'PASS launch: diagnostics ran from the installed executable.'

    Invoke-TestInstall 'reinstall.log'
    $uninstaller = Get-TestUninstaller
    if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -ne $expectedHash -or
        (Compare-Object @($initialUserData) @(Get-UserDataSnapshot))) {
        throw 'Rerunning Setup changed application user data or did not retain the expected executable.'
    }
    Write-Output 'PASS reinstall: repeated Setup kept the executable and user data.'

    Invoke-TestInstall 'disable-background.log' $installerPath @('/MERGETASKS=!background')
    Assert-TestBackground $false
    Invoke-TestInstall 'keep-background-disabled.log'
    Assert-TestBackground $false
    Write-Output 'PASS opt-out: reinstall preserves the disabled background task.'

    Invoke-TestInstall 'enable-background.log' $installerPath @('/MERGETASKS=background')
    Assert-TestBackground $true
    $uninstaller = Get-TestUninstaller
    $uninstallLog = Join-Path $testRoot 'uninstall.log'
    Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=`"$uninstallLog`"")
    $uninstalled = $true
    Assert-TestBackground $false
    $cleanupTimeout = [Diagnostics.Stopwatch]::StartNew()
    while ((Test-Path -LiteralPath $installationPath) -and $cleanupTimeout.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 200
    }
    $remaining = @(
        if (@(Get-ProductEntries HKCU).Count) { 'Windows application entry' }
        if (Test-Path -LiteralPath $shortcutPath) { 'Start menu shortcut' }
        if (Test-Path -LiteralPath $desktopShortcut) { 'desktop shortcut' }
        if (Test-Path -LiteralPath $vstBundle) { 'VST3 bundle' }
        if (Test-Path -LiteralPath $installationPath) { 'application directory' }
    )
    if ($remaining.Count) { throw "Uninstall left: $($remaining -join ', ')." }
    if (Compare-Object @($initialUserData) @(Get-UserDataSnapshot)) {
        throw 'Uninstall changed application user data.'
    }
    Write-Output 'PASS uninstall: installed files, Windows entry and shortcut removed; user data preserved.'
}
catch {
    if (!$uninstalled) {
        try {
            $uninstaller = Get-TestUninstaller
            Invoke-CheckedProcess $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART')
        } catch {
            Write-Warning $_.Exception.Message
        }
    }
    Write-Warning "Installer smoke test logs: $testRoot"
    throw
}

$resolvedTestRoot = (Resolve-Path -LiteralPath $testRoot).Path
if (![string]::Equals([IO.Path]::GetDirectoryName($resolvedTestRoot), $temporaryRoot.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($resolvedTestRoot) -notmatch '^ProAtmos setup test [0-9a-f]{32}$') {
    throw "Cannot clean an unexpected test path: $resolvedTestRoot"
}
Remove-Item -LiteralPath $resolvedTestRoot -Recurse -Force
