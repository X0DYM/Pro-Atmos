[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ComponentState,
    [Parameter(Mandatory)][string]$FixtureDirectory
)

$ErrorActionPreference = 'Stop'
if ('OwnedFile' -as [type]) { throw 'Run this test in a fresh PowerShell process.' }
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;

public static class OwnedFile
{
    public static bool PresentNeedsRestart;
    public static bool MissingNeedsRestart;
    public static readonly List<string> Calls = new List<string>();

    public static bool RemoveOrDefer(string path, string digest, Guid owner)
    {
        Calls.Add("present|" + path + "|" + digest + "|" + owner.ToString("B"));
        return PresentNeedsRestart;
    }

    public static bool FinishDeferred(string path, string digest, Guid owner)
    {
        Calls.Add("missing|" + path + "|" + digest + "|" + owner.ToString("B"));
        return MissingNeedsRestart;
    }

    public static void Remove(string path, string digest) { Calls.Add("remove|" + path + "|" + digest); }
}
'@
if (![OwnedFile].GetField('Calls')) { throw 'The test file recorder did not load.' }
$tokens = $null
$errors = $null
$script = [Management.Automation.Language.Parser]::ParseFile($ComponentState, [ref]$tokens, [ref]$errors)
if ($errors.Count -gt 0) { throw 'Invalid component script.' }
foreach ($item in $script.EndBlock.Statements) {
    if ($item -is [Management.Automation.Language.FunctionDefinitionAst] -and
        $item.Name -in 'Remove-ComponentTree','Remove-TreeEntries','Retain') {
        . ([ScriptBlock]::Create($item.Extent.Text))
    }
}
$root = (Get-Item -LiteralPath $FixtureDirectory).FullName
$owner = [guid]::NewGuid()
$present = 'vcruntime140_1.dll'
$missing = 'qt\platforms\qwindows.dll'
$ordinary = 'config.txt'
$snapshot = [pscustomobject]([ordered]@{$present=('A' * 64); $missing=('B' * 64); $ordinary=('C' * 64)})
$expected = @(
    ('missing|{0}|{1}|{2:B}' -f (Join-Path $root $missing), $snapshot.$missing, $owner)
    ('present|{0}|{1}|{2:B}' -f (Join-Path $root $present), $snapshot.$present, $owner)
    ('remove|{0}|{1}' -f (Join-Path $root $ordinary), $snapshot.$ordinary)
    ('remove|{0}|dir' -f $root)
)
foreach ($outcome in 0..3) {
    [OwnedFile]::Calls.Clear()
    [OwnedFile]::PresentNeedsRestart = [bool]($outcome -band 1)
    [OwnedFile]::MissingNeedsRestart = [bool]($outcome -band 2)
    $current = [ordered]@{$ordinary=$snapshot.$ordinary; $present=$snapshot.$present}
    $restart = Remove-ComponentTree $root $current $snapshot $owner
    if ($restart -isnot [bool] -or $restart -ne ($outcome -ne 0)) { throw "Incorrect restart status for test case $outcome." }
    if ($expected.Count -ne [OwnedFile]::Calls.Count -or (Compare-Object $expected ([OwnedFile]::Calls.ToArray()) -SyncWindow 0 -CaseSensitive)) {
        throw 'Component cleanup did not pass the recorded file identities and owner to each operation.'
    }
}
$gone = Join-Path $root ([guid]::NewGuid().ToString('N'))
[OwnedFile]::Calls.Clear()
$restart = Remove-ComponentTree $gone ([ordered]@{}) $snapshot $owner
if ($restart -ne $true -or [OwnedFile]::Calls.Count -ne 2) { throw 'A retry must revisit deferred DLLs after the installation directory is gone.' }
foreach ($name in $present,$missing) {
    $call = 'missing|{0}|{1}|{2:B}' -f (Join-Path $gone $name), $snapshot.$name, $owner
    if (![OwnedFile]::Calls.Contains($call)) { throw 'Missing deferred identity after an interrupted cleanup.' }
}
Write-Output 'Verified restart propagation for present and previously deferred DLLs without changing machine state.'
