[CmdletBinding()]
param([string]$DotNet = 'dotnet', [string]$Git, [switch]$Offline)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildManifest.ps1')
$root = Split-Path -Parent $PSScriptRoot
$artifacts = Join-Path $root 'artifacts'
$publishRoot = Join-Path $artifacts 'publish'
$id = [Guid]::NewGuid().ToString('N')
$stage = Join-Path $artifacts ".publish-$id"
$package = Join-Path $stage 'win-x64'
$verified = Join-Path $stage 'extracted'
$zip = Join-Path $stage 'ProAtmos-win-x64.zip'
$target = Join-Path $publishRoot 'win-x64'
$old = Join-Path $stage 'previous'
$archive = Join-Path $artifacts 'ProAtmos-win-x64.zip'
$previousCertificateSetting = $env:DOTNET_GENERATE_ASPNET_CERTIFICATE
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
Push-Location -LiteralPath $root
try {
    $required = (Get-Content -LiteralPath 'global.json' -Raw | ConvertFrom-Json).sdk.version
    $version = & $DotNet --version
    if ($LASTEXITCODE -ne 0 -or $version -ne $required) {
        throw "The project requires .NET SDK $required. Pass the matching dotnet.exe with -DotNet."
    }

    [void][IO.Directory]::CreateDirectory($publishRoot)
    $lock = [IO.File]::Open((Join-Path $artifacts '.publish.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    try {
        [void][IO.Directory]::CreateDirectory($stage)
        $revision = @(Get-SourceRevision $root $Git)
        $sources = @(Get-BuildSources $root)
        $symbolOptions = if (Test-Path -LiteralPath (Join-Path $root '.git')) { '-p:ContinuousIntegrationBuild=true' } else { '-p:DebugType=none' }
        & $DotNet publish ProAtmos.Desktop/ProAtmos.Desktop.csproj -c Release -p:DesktopHost=Windows -p:StandaloneDesktop=true -p:RestoreLockedMode=true $symbolOptions -o $package --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }
        & $DotNet publish ProAtmos/ProAtmos.csproj -c Release -p:StandaloneAudioHelper=true -p:RestoreLockedMode=true $symbolOptions -o $package --nologo
        if ($LASTEXITCODE -ne 0) { throw 'Windows audio helper publish failed.' }
        $exe = Join-Path $package 'ProAtmos.exe'
        $desktopExe = Join-Path $package 'ProAtmos.Desktop.exe'
        if (!(Test-Path -LiteralPath $exe -PathType Leaf) -or !(Test-Path -LiteralPath $desktopExe -PathType Leaf)) {
            throw 'The packaged launcher or audio helper is missing.'
        }
        $noticeDir = Join-Path $package 'licenses'
        [void][IO.Directory]::CreateDirectory($noticeDir)
        Copy-Item -LiteralPath 'scripts/licenses/NAudio.txt' -Destination $noticeDir
        $assets = Get-Content -LiteralPath 'ProAtmos/obj/project.assets.json' -Raw | ConvertFrom-Json
        $runtime = Get-Content -LiteralPath (Join-Path $package 'ProAtmos.runtimeconfig.json') -Raw | ConvertFrom-Json
        if (!$runtime.runtimeOptions.includedFrameworks) { throw 'The packaged Windows audio helper is not self-contained.' }
        $sdkRoot = Split-Path -Parent (Get-Command $DotNet -CommandType Application | Select-Object -First 1).Source
        $sdkReference = $assets.project.frameworks.PSObject.Properties | ForEach-Object { $_.Value.downloadDependencies } |
            Where-Object name -eq 'Microsoft.Windows.SDK.NET.Ref' | Select-Object -First 1
        $windowsSdk = if ($sdkReference) { $sdkReference.version.Trim('[]').Split(',')[0].Trim() } else {
            ([xml](Get-Content -LiteralPath 'ProAtmos/ProAtmos.csproj' -Raw)).Project.PropertyGroup.WindowsSdkPackageVersion
        }
        $dependencySummary = @("Windows SDK for .NET: $windowsSdk", 'Windows SDK license: https://aka.ms/WinSDKLicenseURL')
        $sdkPackageId = 'microsoft.windows.sdk.net.ref'
        foreach ($folder in $assets.packageFolders.PSObject.Properties.Name) {
            $cache = Join-Path $folder "$sdkPackageId/$windowsSdk"
            $archivePath = Join-Path $cache "$sdkPackageId.$windowsSdk.nupkg"
            if (Test-Path -LiteralPath $archivePath -PathType Leaf) {
                $dependencySummary += 'Windows SDK NuGet SHA-512: ' + (Get-FileHash -Algorithm SHA512 -LiteralPath $archivePath).Hash
                Copy-Item -LiteralPath (Join-Path $cache "$sdkPackageId.nuspec") -Destination $noticeDir
                break
            }
        }
        foreach ($framework in $runtime.runtimeOptions.includedFrameworks) {
            $dependencySummary += "Bundled runtime: $($framework.name) $($framework.version)"
            $idAndVersion = $framework.name.ToLowerInvariant() + '.runtime.win-x64/' + $framework.version
            $packageRoots = @($assets.packageFolders.PSObject.Properties.Name) + (Join-Path $sdkRoot 'packs')
            $frameworkDir = @($packageRoots | ForEach-Object {
                Join-Path $_ $idAndVersion
            } | Where-Object { Test-Path -LiteralPath $_ -PathType Container })[0]
            if (!$frameworkDir) { throw "Cannot find notices for bundled $idAndVersion." }
            Get-ChildItem -LiteralPath $frameworkDir -File | Where-Object Name -Match 'LICENSE|NOTICE' | ForEach-Object {
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $noticeDir ($framework.name + '-' + $_.Name))
            }
        }
        & (Join-Path $PSScriptRoot 'windows/Stage-OfflinePayload.ps1') -PackageDir $package -Offline:$Offline
        & (Join-Path $root 'ProAtmos.Vst3/build-windows.ps1') -DotNet $DotNet -Git $Git -Offline:$Offline
        $plugin = Join-Path $artifacts 'vst3-windows-x64/VST3/Release/ProAtmos.vst3'
        if (!(Test-Path -LiteralPath (Join-Path $plugin 'Contents/x86_64-win/ProAtmos.vst3') -PathType Leaf)) {
            throw 'The packaged VST3 binary is missing.'
        }
        $pluginDirectory = Join-Path $package 'VST3'
        [void][IO.Directory]::CreateDirectory($pluginDirectory)
        Copy-Item -LiteralPath $plugin -Destination $pluginDirectory -Recurse
        $provenance = @("Target: win-x64 (self-contained)", "SDK: $version") + $dependencySummary + $revision +
            'Build inputs (SHA-256):' + $sources + 'Packaged files excluding BUILD.txt (SHA-256):' + @(Get-PayloadHashes $package)
        [IO.File]::WriteAllLines((Join-Path $package 'BUILD.txt'), [string[]]$provenance, [Text.UTF8Encoding]::new($false))

        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($package, $zip)
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $verified)
        $extractedManifest = [IO.File]::ReadAllLines((Join-Path $verified 'BUILD.txt'))
        if (Compare-Object $provenance $extractedManifest -SyncWindow 0 -CaseSensitive) { throw 'ZIP build manifest changed.' }
        Assert-Payload $verified $extractedManifest
        foreach ($project in 'tests/EffectsChecks/EffectsChecks.csproj','tests/WindowsEffects/WindowsEffects.csproj') {
            & $DotNet restore $project --locked-mode --nologo
            if ($LASTEXITCODE -ne 0) { throw "Locked restore failed for $project." }
            & $DotNet run --project $project -c Release --no-restore
            if ($LASTEXITCODE -ne 0) { throw "Regression tests failed for $project." }
        }
        & $DotNet run --project tests/ArtifactSmoke/ArtifactSmoke.csproj -c Release -- (Join-Path $verified 'ProAtmos.exe')
        if ($LASTEXITCODE -ne 0) { throw 'Executable extracted from the ZIP failed its smoke test.' }
        $launcher = Start-Process -FilePath (Join-Path $verified 'ProAtmos.Desktop.exe') -ArgumentList '--version' -WindowStyle Hidden -PassThru
        try {
            if (!$launcher.WaitForExit(15000) -or $launcher.ExitCode -ne 0) {
                throw 'Desktop launcher extracted from the ZIP failed its smoke test.'
            }
        } finally { $launcher.Dispose() }
        if ((Compare-Object $sources @(Get-BuildSources $root) -CaseSensitive) -or
            (Compare-Object $revision @(Get-SourceRevision $root $Git) -CaseSensitive)) {
            throw 'The source files or Git revision changed during verification. Publish again.'
        }
        $digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
        if (Test-Path -LiteralPath $target) {
            [IO.Directory]::Move($target, $old)
        }
        try {
            [IO.Directory]::Move($verified, $target)
            if ([IO.File]::Exists($archive)) {
                [IO.File]::Replace($zip, $archive, [System.Management.Automation.Language.NullString]::Value)
            } else {
                [IO.File]::Move($zip, $archive)
            }
        } catch {
            if ([IO.Directory]::Exists($target)) { [IO.Directory]::Move($target, $verified) }
            if ([IO.Directory]::Exists($old)) { [IO.Directory]::Move($old, $target) }
            throw
        }
        Write-Output "SDK $version | win-x64 | self-contained | SHA-256 $digest"
        Write-Output $archive
    } finally {
        $lock.Dispose()
        if ([IO.Directory]::Exists($stage)) {
            $absolute = (Resolve-Path -LiteralPath $stage).Path
            if ((Split-Path -Parent $absolute) -ne (Resolve-Path -LiteralPath $artifacts).Path -or
                (Split-Path -Leaf $absolute) -ne ".publish-$id") { throw "Unexpected staging path: $absolute" }
            if ((Test-Path -LiteralPath $old) -and !(Test-Path -LiteralPath $target)) {
                Write-Warning "Previous runnable package preserved at $old."
            } else {
                Remove-Item -LiteralPath $absolute -Recurse -Force
            }
        }
    }
} finally {
    Pop-Location
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = $previousCertificateSetting
}
