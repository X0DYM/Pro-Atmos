param(
    [Parameter(Mandatory=$true)][string]$FFmpeg,
    [string]$Output = [IO.Path]::GetTempPath(),
    [string]$DotNet = 'dotnet',
    [string]$Voice = 'Microsoft Zira Desktop'
)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) { throw 'Use x64 Windows PowerShell.' }
$ffmpegPath = (Get-Command $FFmpeg -CommandType Application).Source
$before = @("$env:ProgramFiles\EqualizerAPO\config\config.txt", "$env:ProgramFiles\EqualizerAPO\config\pro-atmos-effect.txt") |
    Where-Object { Test-Path -LiteralPath $_ } | ForEach-Object { Get-FileHash -LiteralPath $_ }
$lab = (New-Item -ItemType Directory -Path (Join-Path $Output ("measure-" + [guid]::NewGuid().ToString("N")))).FullName
Push-Location -LiteralPath $PSScriptRoot
try {
    Write-Output $lab
    cl.exe /nologo /std:c++17 /EHsc /O2 /W3 NativeProbe.cpp "/Fe:$lab\NativeProbe.exe" "/Fo:$lab\NativeProbe.obj" /link ole32.lib propsys.lib advapi32.lib audiomediatypecrt.lib /nodefaultlib:atls.lib
    if ($LASTEXITCODE) { throw 'Use an x64 Visual Studio developer shell with the Windows SDK.' }
    Add-Type -AssemblyName System.Speech
    $speech = [System.Speech.Synthesis.SpeechSynthesizer]::new()
    try {
        $speech.SetOutputToWaveFile((Join-Path $lab 'speech.wav'))
        $speech.SelectVoice($Voice)
        $speech.Speak('The studio opens at eight in the morning. The pianist places a notebook on the bench, adjusts the headphones and plays a few quiet chords. A soft bell rings in the distance. The engineer listens again and marks the beginning of the next recording.')
    } finally { $speech.Dispose() }

    & $DotNet restore .\Loudness.csproj --locked-mode
    if ($LASTEXITCODE) { throw 'Restore failed.' }
    & $DotNet run --project .\Loudness.csproj -c Release --no-restore -- $lab $ffmpegPath $Voice
    if ($LASTEXITCODE) { throw 'Measurement failed.' }
} finally {
    Pop-Location
    foreach ($item in $before) {
        if ((Get-FileHash -LiteralPath $item.Path).Hash -ne $item.Hash) {
            throw 'The installed APO configuration changed during this run.'
        }
    }
}
