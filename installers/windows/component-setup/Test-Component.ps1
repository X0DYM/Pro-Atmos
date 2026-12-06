[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Component,
    [string]$SevenZip = (Join-Path $env:ProgramFiles '7-Zip/7z.exe')
)

$ErrorActionPreference = 'Stop'
$parent = [IO.Directory]::CreateDirectory((Join-Path $PSScriptRoot '../../../artifacts/component-tests')).FullName
$fixture = [IO.Directory]::CreateDirectory((Join-Path $parent ([guid]::NewGuid().ToString('N')))).FullName
try {
    & $SevenZip x '-y' '-bd' '-bso0' "-o$fixture" $Component
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect NSIS payload.' }
    $embedded = Join-Path $fixture '$PLUGINSDIR'
    $inventory = Get-Content -LiteralPath (Join-Path $embedded 'payload.json') -Raw | ConvertFrom-Json
    foreach ($entry in $inventory.PSObject.Properties) {
        $file = Join-Path $fixture $entry.Name
        if ($entry.Name -eq 'VSTPlugins') { continue }
        if ($entry.Name -eq 'config\config.txt') {
            if ($entry.Value -cne 'E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855') { throw 'Expected neutral config.' }
        } elseif ($entry.Value -eq 'dir') {
            if (![IO.Directory]::Exists($file)) { throw "Missing $($entry.Name)" }
        } elseif ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $entry.Value) {
            throw "Bundled files disagree with the release inventory: $($entry.Name)"
        }
    }
    $check = Join-Path $embedded 'ComponentState.ps1'
    $errors = $null
    $tokens = $null
    $script = [Management.Automation.Language.Parser]::ParseFile($check, [ref]$tokens, [ref]$errors)
    if ($errors.Count -gt 0) { throw 'Embedded verification script has syntax errors.' }
    foreach ($item in $script.EndBlock.Statements) {
        if ($item -is [Management.Automation.Language.FunctionDefinitionAst] -and
            $item.Name -in 'Read-Tree','Retain','Check-Tree','Remove-TreeEntries','Read-UninstallLink','Check-Links') {
            . ([ScriptBlock]::Create($item.Extent.Text))
        }
    }
    Add-Type -Path (Join-Path $embedded 'OwnedFile.cs')
    $work = [IO.Directory]::CreateDirectory((Join-Path $fixture 'verification')).FullName
    & (Join-Path $PSScriptRoot 'Test-OwnedFileRetry.ps1') -FixtureDirectory $work -OwnedFileSource (Join-Path $embedded 'OwnedFile.cs')
    & (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe') -NoProfile -File (Join-Path $PSScriptRoot 'Test-DeferredComponentTree.ps1') -ComponentState $check -FixtureDirectory $work
    if ($LASTEXITCODE -ne 0) { throw 'Deferred component cleanup orchestration failed.' }
    $owned = Join-Path $work 'owned'
    $unrelated = Join-Path $work 'unrelated'
    [IO.File]::WriteAllText($owned, 'before')
    $expected = Read-Tree $work | ConvertTo-Json -Compress | ConvertFrom-Json
    Check-Tree (Read-Tree $work) $expected $false
    [IO.File]::WriteAllText($owned, 'updated')
    $refused = $false
    try { [OwnedFile]::Remove($owned, $expected.owned) } catch { $refused = $true }
    if (!$refused -or [IO.File]::ReadAllText($owned) -cne 'updated') { throw 'Changed file was removed.' }
    [IO.File]::WriteAllText($owned, 'before')
    [IO.File]::WriteAllText($unrelated, 'external')
    $refused = $false
    try { Check-Tree (Read-Tree $work) $expected $false } catch { $refused = $true }
    if (!$refused) { throw 'Unexpected shared file accepted for removal.' }
    [IO.File]::Delete($unrelated)
    Remove-TreeEntries $work (Read-Tree $work)
    if ([IO.Directory]::Exists($work)) { throw 'Known disposable tree survived.' }

    $product = [IO.Directory]::CreateDirectory((Join-Path $fixture 'link-targets')).FullName
    $linkRoot = [IO.Directory]::CreateDirectory((Join-Path $fixture 'link-menu')).FullName
    $target = Join-Path $product 'Uninstall.exe'
    $other = Join-Path $product 'Editor.exe'
    [IO.File]::WriteAllBytes($target, [byte[]]@())
    [IO.File]::WriteAllBytes($other, [byte[]]@())
    $linkName = 'Uninstall.lnk'
    $linkPath = Join-Path $linkRoot $linkName
    $wsh = New-Object -ComObject WScript.Shell
    function Save-TestLink([string]$Name, [string]$TargetPath, [string]$Arguments, [string]$Description) {
        $link = $wsh.CreateShortcut((Join-Path $linkRoot $Name))
        try {
            $link.TargetPath = $TargetPath
            $link.Arguments = $Arguments
            $link.Description = $Description
            $link.WorkingDirectory = $product
            $link.Save()
        } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($link) }
    }
    function Expect-RetainedLink($Record) {
        try { Check-Links $linkRoot (Read-Tree $linkRoot) $Record $false }
        catch [InvalidOperationException] { return }
        throw 'A shortcut outside the owned receipt was accepted.'
    }
    try {
        Save-TestLink $linkName $target '' ''
        Save-TestLink 'Editor.lnk' $other '' ''
        $initial = Read-Tree $linkRoot
        $links = $initial | ConvertTo-Json -Compress | ConvertFrom-Json
        $legacy = [pscustomobject]@{ links=$links }
        $record = [pscustomobject]@{ links=$links; uninstallLink=(Read-UninstallLink $linkRoot $initial[$linkName]) }
        if (!$record.uninstallLink) { throw 'Missing shell link fingerprint.' }
        Check-Links $linkRoot $initial $legacy $false
        $original = [IO.File]::ReadAllBytes($linkPath)
        if ([BitConverter]::ToUInt32($original, 0) -ne 0x4c) { throw 'Expected a ShellLinkHeader.' }
        [byte[]]$changedTime = $original.Clone()
        $changedTime[44] = $changedTime[44] -bxor 1
        [IO.File]::WriteAllBytes($linkPath, $changedTime)
        $current = Read-Tree $linkRoot
        $changedHash = $current[$linkName]
        if ($changedHash -ceq $initial[$linkName]) { throw 'Target write time mutation did not change the serialized link.' }
        Check-Links $linkRoot $current $record $false
        if ($current[$linkName] -cne $changedHash) { throw 'Current file digest was replaced during shortcut verification.' }
        Expect-RetainedLink $legacy
        [byte[]]$changedLaunchFlags = $original.Clone()
        $changedLaunchFlags[21] = $changedLaunchFlags[21] -bxor 0x20
        [IO.File]::WriteAllBytes($linkPath, $changedLaunchFlags)
        Expect-RetainedLink $record
        foreach ($change in @(@($other,'',''),@($target,'/custom',''),@($target,'','My shortcut'))) {
            [IO.File]::WriteAllBytes($linkPath, $original)
            Save-TestLink $linkName $change[0] $change[1] $change[2]
            Expect-RetainedLink $record
        }
        [IO.File]::WriteAllBytes($linkPath, $original)
        Save-TestLink 'Editor.lnk' $other '' 'My other shortcut'
        Expect-RetainedLink $record
    } finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($wsh) }
    & (Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe') -NoProfile -File $check -Action Verify -Owner ([guid]::NewGuid().ToString('B'))
    if ($LASTEXITCODE -ne 16) { throw 'Read-only check should retain a component with a different owner.' }
    $probe = [IO.Directory]::CreateDirectory((Join-Path $fixture 'nsis-child')).FullName
    foreach ($name in 'OwnedFile.cs','payload.json') { Copy-Item -LiteralPath (Join-Path $embedded $name) -Destination $probe }
    $verifyChild = @'
param([string]$Action, [string]$Owner)
if ($Action -ne 'Verify' -or !(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'System.dll'))) { exit 19 }
try { Add-Type -Path (Join-Path $PSScriptRoot 'OwnedFile.cs') -ErrorAction Stop; exit 0 }
catch { exit 17 }
'@
    [IO.File]::WriteAllText((Join-Path $probe 'ComponentState.ps1'), $verifyChild)
    $implementation = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Component.nsh') -Raw
    $childMacro = [regex]::Match($implementation, '(?ms)^!macro RunComponentState Operation\r?\n.*?^!macroend\b')
    if (!$childMacro.Success) { throw 'The component launcher macro is missing.' }
    $probeSource = @'
Unicode false
!include "LogicLib.nsh"
Name "Pro-Atmos component child test"
OutFile "child-test.exe"
RequestExecutionLevel user
SilentInstall silent
Var ComponentOwner
__CHILD_MACRO__
Section
  System::Call 'kernel32::GetCurrentProcessId()i.r0'
  StrCpy $ComponentOwner "{00000000-0000-0000-0000-000000000001}"
  !insertmacro RunComponentState Verify
  SetErrorLevel $0
SectionEnd
'@
    [IO.File]::WriteAllText((Join-Path $probe 'child.nsi'), $probeSource.Replace('__CHILD_MACRO__', $childMacro.Value))
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PSScriptRoot 'toolchain/nsis-3.13.zip'), $probe)
    & (Join-Path $probe 'nsis-3.13/makensis.exe') '/V1' (Join-Path $probe 'child.nsi')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to build the unprivileged NSIS child test.' }
    $process = Start-Process -FilePath (Join-Path $probe 'child-test.exe') -ArgumentList '/S' -Wait -WindowStyle Hidden -PassThru
    try { if ($process.ExitCode -ne 0) { throw "Windows PowerShell launched by NSIS could not compile OwnedFile.cs (exit $($process.ExitCode))." } }
    finally { $process.Dispose() }
    Write-Output 'Verified release files, neutral configuration, ownership guards, shell link changes, isolated cleanup and PowerShell compilation from the NSIS launcher.'
} finally {
    $full = (Get-Item -LiteralPath $fixture).FullName
    if ((Split-Path -Parent $full) -eq $parent -and (Split-Path -Leaf $full) -match '^[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
