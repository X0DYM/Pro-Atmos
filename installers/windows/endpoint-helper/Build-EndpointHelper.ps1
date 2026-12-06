[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutputDirectory,
    [string]$CompilerDirectory,
    [string]$SdkDirectory = "${env:ProgramFiles(x86)}\Windows Kits\10",
    [switch]$Verify,
    [switch]$VerifyInDisposableWindows
)

$ErrorActionPreference = 'Stop'
if (!$CompilerDirectory) {
    $installationRoots = @("${env:ProgramFiles(x86)}\Microsoft Visual Studio", "$env:ProgramFiles\Microsoft Visual Studio")
    $tools = @(foreach ($installation in $installationRoots) {
        Get-Item "$installation\*\*\VC\Tools\MSVC\*\bin\Hostx64\x64\cl.exe" -ErrorAction SilentlyContinue
    })
    if (!$tools) { throw 'Install Visual Studio Build Tools with the x64 C++ workload.' }
    $compiler = ($tools | Sort-Object { [version]$_.VersionInfo.ProductVersion } -Descending | Select-Object -First 1).FullName
    $CompilerDirectory = [IO.Path]::GetFullPath((Join-Path (Split-Path $compiler) '..\..\..'))
}
$compilerBin = Join-Path $CompilerDirectory 'bin/Hostx64/x64'
$compiler = Join-Path $compilerBin 'cl.exe'
$sdkVersion = Get-ChildItem (Join-Path $SdkDirectory 'Include') -Directory | Where-Object {
    Test-Path (Join-Path $SdkDirectory "Lib/$($_.Name)/um/x64/KtmW32.Lib")
} | Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$sdkVersion) { throw 'A Windows SDK with x64 headers and libraries is required.' }
$includes = @((Join-Path $CompilerDirectory 'include')) + @('um','ucrt','shared','winrt' | ForEach-Object {
    Join-Path $SdkDirectory "Include/$sdkVersion/$_"
})
$libraries = @((Join-Path $CompilerDirectory 'lib/x64')) + @('um','ucrt' | ForEach-Object {
    Join-Path $SdkDirectory "Lib/$sdkVersion/$_/x64"
})
$source = Join-Path $PSScriptRoot 'endpoint.cpp'
$directory = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$work = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('proatmos-endpoint-' + [guid]::NewGuid().ToString('N')))).FullName
$object = Join-Path $work 'endpoint.obj'
$exe = Join-Path $work 'ProAtmosEndpoint.exe'
try {
    $arguments = @('/nologo','/std:c++17','/EHsc','/utf-8','/O2','/MT','/W4','/WX','/guard:cf',
        '/DUNICODE','/D_UNICODE','/D_WIN32_WINNT=0x0A00',"/Fo$object","/Fe$exe") +
        @($includes | ForEach-Object { "/I$_" }) + @($source,'/link','/Brepro','/DYNAMICBASE','/HIGHENTROPYVA',
        '/NXCOMPAT','/GUARD:CF','/SUBSYSTEM:CONSOLE','/INCREMENTAL:NO') +
        @($libraries | ForEach-Object { "/LIBPATH:$_" }) +
        @('kernel32.lib','advapi32.lib','ole32.lib','uuid.lib','ktmw32.lib','propsys.lib')
    & $compiler @arguments
    if ($LASTEXITCODE -ne 0) { throw "Endpoint helper compiler exited with $LASTEXITCODE." }
    if ($Verify -or $VerifyInDisposableWindows) {
        $inventory = Join-Path $work 'ProAtmos-outputs.tsv'
        & $exe --list $inventory
        if ($LASTEXITCODE -ne 0) { throw "Endpoint inventory exited with $LASTEXITCODE." }
        $bytes = [IO.File]::ReadAllBytes($inventory)
        if ($bytes.Length -lt 3 -or $bytes[0] -ne 239 -or $bytes[1] -ne 187 -or $bytes[2] -ne 191) {
            throw 'The playback inventory is missing its UTF-8 BOM.'
        }
        $encoding = New-Object Text.UTF8Encoding($false, $true)
        $records = $encoding.GetString($bytes, 3, $bytes.Length - 3)
        $ids = @{}
        foreach ($row in ($records -split '\r\n')) {
            if (!$row) { continue }
            $parsed = [Guid]::Empty
            if ($row -notmatch '^\{([0-9A-Fa-f-]{36})\}\t([^\p{Cc}]+)$' -or
                ![Guid]::TryParseExact($Matches[1], 'D', [ref]$parsed) -or $ids.ContainsKey($Matches[1])) {
                throw 'Malformed or duplicate playback inventory row.'
            }
            $ids[$Matches[1]] = $true
        }
        $initial = (Get-FileHash -LiteralPath $inventory).Hash
        $collision = Start-Process -FilePath $exe -ArgumentList @('--list',('"{0}"' -f $inventory)) -Wait -PassThru -WindowStyle Hidden
        if ($collision.ExitCode -ne 2 -or (Get-FileHash -LiteralPath $inventory).Hash -cne $initial) {
            throw 'A duplicate inventory destination was overwritten.'
        }
    }
    foreach ($native in @(if ($Verify) { $false }; if ($VerifyInDisposableWindows) { $true })) {
        $checkExe = Join-Path $work 'endpoint-check.exe'
        $checkArguments = @($arguments | ForEach-Object {
            if ($_ -ceq $source) { Join-Path $PSScriptRoot 'endpoint-check.cpp' }
            elseif ($_ -ceq "/Fe$exe") { "/Fe$checkExe" }
            else { $_ }
        })
        if ($native) {
            $checkArguments = @('/DPROATMOS_NATIVE_FIXTURE') + $checkArguments
        }
        & $compiler @checkArguments
        if ($LASTEXITCODE -ne 0) { throw "Endpoint transaction test compiler exited with $LASTEXITCODE." }
        $testArgument = if ($native) { '--disposable-windows' } else { Join-Path $work 'fixture.hiv' }
        & $checkExe $testArgument
        if ($LASTEXITCODE -ne 0) { throw "Endpoint transaction test exited with $LASTEXITCODE." }
    }
    Copy-Item -LiteralPath $exe -Destination (Join-Path $directory 'ProAtmosEndpoint.exe') -Force
} finally {
    foreach ($file in [IO.Directory]::EnumerateFiles($work)) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($work)
}
