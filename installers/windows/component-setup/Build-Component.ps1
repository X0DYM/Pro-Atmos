[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$SourcesDirectory,
    [string]$CacheDirectory,
    [switch]$Offline,
    [string]$SevenZip = (Join-Path $env:ProgramFiles '7-Zip/7z.exe')
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if (!$CacheDirectory) { $CacheDirectory = Join-Path $PSScriptRoot '../../../artifacts/offline-cache' }
$CacheDirectory = [IO.Directory]::CreateDirectory($CacheDirectory).FullName
. (Join-Path $PSScriptRoot 'Get-BuildInput.ps1')
$root = (Get-Item (Join-Path $PSScriptRoot '../../..')).FullName
$destination = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$buildRoot = [IO.Directory]::CreateDirectory((Join-Path $root 'artifacts/component-build')).FullName
$stage = [IO.Directory]::CreateDirectory((Join-Path $buildRoot ([guid]::NewGuid().ToString('N')))).FullName

function Assert-Input([string]$Path, [string]$Digest) {
    if ((Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ne $Digest) {
        throw "Unexpected SHA-256 for $Path"
    }
}

function Replace-Once([string]$Old, [string]$New) {
    if (!$script:setup.Contains($Old) -or $script:setup.IndexOf($Old, [StringComparison]::Ordinal) -ne
        $script:setup.LastIndexOf($Old, [StringComparison]::Ordinal)) {
        throw "Upstream setup contract changed: $Old"
    }
    $script:setup = $script:setup.Replace($Old, $New)
}

try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $apoRelease = 'https://downloads.sourceforge.net/project/equalizerapo/1.4.2/'
    $sourceName = 'EqualizerAPO-src-1.4.2.zip'
    $setupName = 'EqualizerAPO-x64-1.4.2.exe'
    $archive = Get-BuildInput $sourceName ($apoRelease + $sourceName) 'BACD5C78BE71F3AAAB010684AB39F0E5C1BBB45FCD75CBB92C103A145A731DC4'
    $binary = Get-BuildInput $setupName ($apoRelease + $setupName) '7403BE7427BBE1936A40DDED082829B6E217FC4F5990FEE5CBA501F0AE055AFA'
    $qtRelease = 'https://download.qt.io/online/qtsdkrepository/windows_x86/desktop/qt6_672/qt.qt6.672.win64_msvc2019_64/'
    $qtBaseName = '6.7.2-0-202406110335qtbase-Windows-Windows_10_22H2-MSVC2019-Windows-Windows_10_22H2-X86_64.7z'
    $qtSvgName = '6.7.2-0-202406110335qtsvg-Windows-Windows_10_22H2-MSVC2019-Windows-Windows_10_22H2-X86_64.7z'
    $qtBase = Get-BuildInput $qtBaseName ($qtRelease + $qtBaseName) '84F0EB50D49E9B0941087EAD435BE9EC7BEFF74B0C4301261CADC44547100E01'
    $qtSvg = Get-BuildInput $qtSvgName ($qtRelease + $qtSvgName) '5838CBCB9C60DD047C6DEC52A560D4F118C02372846D8D643A86F5C4DBC13488'
    $compilerZip = Join-Path $PSScriptRoot 'toolchain/nsis-3.13.zip'
    $arrayZip = Join-Path $PSScriptRoot 'toolchain/NsArray.zip'
    $pcreZip = Join-Path $PSScriptRoot 'toolchain/NSISpcre.zip'
    Assert-Input $compilerZip 'ba63dffc4410ee89193e1cb5a41989991bd77c61068da17e3156d136b7b0b3d8'
    Assert-Input $arrayZip '56cef303f97de3a6e26ccfe9a8a860bbb539a08c520d312e7774cce310013723'
    Assert-Input $pcreZip '1ba242b40c0ff444130488b9b2bde0cb8eb1200eecb1c1379ae213b6ef49087d'
    $source = Join-Path $stage 'upstream'
    $payload = Join-Path $stage 'release'
    $compiler = Join-Path $stage 'nsis-3.13'
    $setupDir = Join-Path $source 'Setup'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $source)
    [IO.Compression.ZipFile]::ExtractToDirectory($compilerZip, $stage)
    [IO.Compression.ZipFile]::ExtractToDirectory($arrayZip, (Join-Path $stage 'array'))
    [IO.Compression.ZipFile]::ExtractToDirectory($pcreZip, (Join-Path $stage 'pcre'))
    $requiredFiles = @('EqualizerAPO.dll','DeviceSelector.exe','Benchmark.exe','VoicemeeterClient.exe','UpdateChecker.exe','Editor.exe',
        '$PLUGINSDIR/AccessControl.dll','$PLUGINSDIR/nsArray.dll','$PLUGINSDIR/NSISpcre.dll')
    & $SevenZip x '-y' '-bd' '-bso0' "-o$payload" $binary
    if ($LASTEXITCODE -ne 0) { throw 'Failed to extract Equalizer APO release binaries using 7-Zip.' }
    if ($SourcesDirectory) {
        $sourceOutput = [IO.Directory]::CreateDirectory($SourcesDirectory).FullName
        Copy-Item -LiteralPath (Join-Path $source 'License.txt') -Destination (Join-Path $sourceOutput 'COPYING.txt') -Force
        $sourceOnly = [IO.Compression.ZipFile]::Open((Join-Path $stage 'EqualizerAPO-source-only.zip'), [IO.Compression.ZipArchiveMode]::Create)
        $original = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            foreach ($entry in $original.Entries) {
                if (!$entry.Name -or $entry.FullName -match '^Setup/lib(?:32|64|ARM64)/') { continue }
                $copy = $sourceOnly.CreateEntry($entry.FullName, [IO.Compression.CompressionLevel]::Optimal)
                $copy.LastWriteTime = $entry.LastWriteTime
                $stream = $entry.Open()
                $output = $copy.Open()
                try { $stream.CopyTo($output) } finally { $output.Dispose(); $stream.Dispose() }
            }
        } finally { $original.Dispose(); $sourceOnly.Dispose() }
        Copy-Item -LiteralPath (Join-Path $stage 'EqualizerAPO-source-only.zip') `
            -Destination (Join-Path $sourceOutput 'EqualizerAPO-source-only-1.4.2.zip') -Force
    }

    $qtFiles = [ordered]@{
        'bin/Qt6Core.dll' = 'Qt6Core.dll'
        'bin/Qt6Gui.dll' = 'Qt6Gui.dll'
        'bin/Qt6Network.dll' = 'Qt6Network.dll'
        'bin/Qt6Svg.dll' = 'Qt6Svg.dll'
        'bin/Qt6Widgets.dll' = 'Qt6Widgets.dll'
        'plugins/iconengines/qsvgicon.dll' = 'qt/iconengines/qsvgicon.dll'
        'plugins/imageformats/qico.dll' = 'qt/imageformats/qico.dll'
        'plugins/imageformats/qsvg.dll' = 'qt/imageformats/qsvg.dll'
        'plugins/platforms/qwindows.dll' = 'qt/platforms/qwindows.dll'
        'plugins/styles/qmodernwindowsstyle.dll' = 'qt/styles/qmodernwindowsstyle.dll'
        'plugins/tls/qschannelbackend.dll' = 'qt/tls/qschannelbackend.dll'
    }
    $qtStage = Join-Path $stage 'qt'
    $qtPrefix = '6.7.2/msvc2019_64/'
    $svgFiles = @('bin/Qt6Svg.dll','plugins/iconengines/qsvgicon.dll','plugins/imageformats/qsvg.dll')
    $basePatterns = @($qtFiles.Keys | Where-Object { $_ -notin $svgFiles } | ForEach-Object { $qtPrefix + $_ })
    & $SevenZip x '-y' '-bd' '-bso0' "-o$qtStage" $qtBase @basePatterns
    if ($LASTEXITCODE -ne 0) { throw 'Failed to extract official Qt Base binaries.' }
    $svgPatterns = @($svgFiles | ForEach-Object { $qtPrefix + $_ })
    & $SevenZip x '-y' '-bd' '-bso0' "-o$qtStage" $qtSvg @svgPatterns
    if ($LASTEXITCODE -ne 0) { throw 'Failed to extract official Qt SVG binaries.' }
    foreach ($entry in $qtFiles.GetEnumerator()) {
        $file = Join-Path $qtStage ($qtPrefix + $entry.Key)
        Copy-Item -LiteralPath $file -Destination (Join-Path $setupDir ('lib64/' + $entry.Value)) -Force
        Copy-Item -LiteralPath $file -Destination (Join-Path $payload $entry.Value) -Force
    }
    [IO.File]::WriteAllText((Join-Path $payload 'qt.conf'), "[Paths]`nPlugins = qt`n")
    Copy-Item -LiteralPath (Join-Path $payload 'qt.conf') -Destination $setupDir

    foreach ($plugin in 'nsArray.dll','NSISpcre.dll','AccessControl.dll') {
        Copy-Item -LiteralPath (Join-Path $payload ('$PLUGINSDIR/' + $plugin)) -Destination (Join-Path $compiler 'Plugins/x86-ansi')
    }
    Copy-Item -LiteralPath (Join-Path $stage 'array/Include/nsArray.nsh'),(Join-Path $stage 'pcre/NSISpcre.nsh') -Destination (Join-Path $compiler 'Include')
    $release = [IO.Directory]::CreateDirectory((Join-Path $source 'x64/Release')).FullName
    foreach ($file in $requiredFiles[0..4]) {
        Copy-Item -LiteralPath (Join-Path $payload $file) -Destination $release
    }
    $editor = [IO.Directory]::CreateDirectory((Join-Path $source 'build-Editor-Desktop_Qt_6_7_2_MSVC2022_64bit/release')).FullName
    Copy-Item -LiteralPath (Join-Path $payload 'Editor.exe') -Destination $editor
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Component.nsh') -Destination $setupDir
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'ComponentState.ps1') -Destination $setupDir
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'OwnedFile.cs') -Destination $setupDir
    $inventory = [ordered]@{}
    foreach ($entry in @(Get-ChildItem -LiteralPath $payload -Recurse -Force | Sort-Object FullName)) {
        $relative = $entry.FullName.Substring($payload.Length + 1)
        if ($relative.StartsWith('$PLUGINSDIR') -or $relative -eq 'Uninstall.exe') { continue }
        $inventory[$relative] = if ($entry.PSIsContainer) { 'dir' } else { (Get-FileHash -LiteralPath $entry.FullName -Algorithm SHA256).Hash }
    }
    $inventory['VSTPlugins'] = 'dir'
    $inventory['config\config.txt'] = 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855'
    [IO.File]::WriteAllText((Join-Path $setupDir 'payload.json'), (ConvertTo-Json -Compress -InputObject $inventory))
    [IO.File]::WriteAllText((Join-Path $setupDir 'neutral.txt'), '')
    $setupFile = Join-Path $setupDir 'Setup.nsi'
    $encoding = [Text.Encoding]::GetEncoding(1252)
    $script:setup = [IO.File]::ReadAllText($setupFile, $encoding).Replace("`r`n", "`n")
    Replace-Once 'SetCompressor /SOLID lzma' "SetCompressor /SOLID lzma`nSetDateSave off"
    Replace-Once 'Function .onInit' "!include `"Component.nsh`"`nBrandingText `"Equalizer APO 1.4.2 - Pro-Atmos packaging`"`nFunction .onInit"
    Replace-Once '  ;Get installation folder from registry if available' '  Call InitComponent'
    Replace-Once '  ReadRegStr $INSTDIR HKLM ${REGPATH} "InstallPath"' @'
  ReadRegStr $INSTDIR HKLM ${REGPATH} "InstallPath"
  ${If} $ComponentMode == 1
    StrCpy $INSTDIR "$PROGRAMFILES64\EqualizerAPO"
  ${EndIf}
'@
    Replace-Once '  RMDir /r "$SMPROGRAMS\$OldStartMenuFolder"' @'
  ${If} $ComponentMode != 1
  ${AndIf} $OldStartMenuFolder != ""
    RMDir /r "$SMPROGRAMS\$OldStartMenuFolder"
  ${EndIf}
'@
    Replace-Once '  File /oname=config\config.txt "config\config.txt"' @'
  ${If} $ComponentMode == 1
    File /oname=config\config.txt "neutral.txt"
  ${Else}
    File /oname=config\config.txt "config\config.txt"
  ${EndIf}
'@
    Replace-Once '  WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Audio" "DisableProtectedAudioDG" 1' '  !insertmacro SetAudioPolicy'
    Replace-Once '  ExecWait ''"$SYSDIR\regsvr32.exe" /s "$INSTDIR\EqualizerAPO.dll"''' ''
    Replace-Once '  ExecWait ''"$INSTDIR\DeviceSelector.exe" /i'' $0' '  !insertmacro RegisterAndSelect'
    Replace-Once '  ${If} ${SectionIsSelected} ${SecCheckForUpdates}' @'
  ${If} $ComponentMode == 1
    StrCpy $0 0
  ${ElseIf} ${SectionIsSelected} ${SecCheckForUpdates}
'@
    Replace-Once '  File "${LIBPATH}\Qt6Core.dll"' @'
  File "${LIBPATH}\Qt6Core.dll"
  File "qt.conf"
'@
    Replace-Once '  Delete "$INSTDIR\Qt6Core.dll"' @'
  Delete "$INSTDIR\Qt6Core.dll"
  Delete "$INSTDIR\qt.conf"
'@
    Replace-Once '  DeleteRegValue HKLM "Software\Microsoft\Windows\CurrentVersion\Audio" "DisableProtectedAudioDG"' '  !insertmacro RestoreAudioPolicy'
    Replace-Once '  RMDir /r "$SMPROGRAMS\$StartMenuFolder"' @'
  ${If} $StartMenuFolder != ""
    RMDir /r "$SMPROGRAMS\$StartMenuFolder"
  ${EndIf}
'@
    [IO.File]::WriteAllText($setupFile, $script:setup, [Text.UTF8Encoding]::new($true))
    $compilerExe = Join-Path $compiler 'makensis.exe'
    & $compilerExe '/V2' '/INPUTCHARSET' 'CP1252' (Join-Path $setupDir 'Setup64.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build the Equalizer APO component installer.' }
    $target = Join-Path $destination 'EqualizerAPO-component-1.4.2.exe'
    $temp = Join-Path $destination ('.component-' + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        [IO.File]::Copy((Join-Path $setupDir 'EqualizerAPO-x64-1.4.2.exe'), $temp)
        & $SevenZip t '-bd' '-bso0' $temp
        if ($LASTEXITCODE -ne 0) { throw 'Component installer payload failed the archive integrity check.' }
        if ([IO.File]::Exists($target)) {
            [IO.File]::Replace($temp, $target, [Management.Automation.Language.NullString]::Value)
        } else {
            [IO.File]::Move($temp, $target)
        }
    } finally { [IO.File]::Delete($temp) }
    Write-Output $target
} finally {
    $full = (Get-Item -LiteralPath $stage).FullName
    if ((Split-Path -Parent $full) -eq $buildRoot -and (Split-Path -Leaf $full) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
