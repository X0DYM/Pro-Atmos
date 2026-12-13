function Get-SourceRevision([string]$Root, [string]$Git) {
    if (!(Test-Path -LiteralPath (Join-Path $Root '.git'))) {
        return 'Git revision: unavailable (source archive)', 'Working tree: unavailable'
    }

    $candidates = @($Git)
    if (!$Git) {
        $candidates = @('git', (Join-Path $env:ProgramFiles 'Git/cmd/git.exe'))
        $desktop = Join-Path $env:LOCALAPPDATA 'GitHubDesktop'
        if (Test-Path -LiteralPath $desktop) {
            $candidates += Get-ChildItem -LiteralPath $desktop -Filter 'app-*' -Directory |
                Sort-Object LastWriteTimeUtc -Descending |
                ForEach-Object { Join-Path $_.FullName 'resources/app/git/cmd/git.exe' }
        }
    }
    foreach ($candidate in $candidates) {
        $command = Get-Command $candidate -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if (!$command) { continue }
        $revision = & $command.Source -C $Root rev-parse --verify HEAD
        if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^(?:[a-f0-9]{40}|[a-f0-9]{64})$') { continue }
        $changes = & $command.Source -C $Root status --porcelain=v1 --untracked-files=normal
        if ($LASTEXITCODE -ne 0) { throw 'Cannot determine Git working tree state.' }
        $state = if ($changes) { 'modified' } else { 'clean' }
        return "Git revision: $revision", "Working tree: $state"
    }
    throw 'Cannot read this Git checkout. Pass a working git.exe with -Git.'
}

function Get-HashRecords([string]$Root, [IO.FileInfo[]]$Files) {
    if (!$Files) { return }
    [string[]]$paths = @($Files | ForEach-Object FullName)
    [Array]::Sort($paths, [StringComparer]::Ordinal)
    foreach ($path in $paths) {
        $name = $path.Substring($Root.Length + 1).Replace('\', '/')
        '{0}  {1}' -f (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash, $name
    }
}

function Get-BuildSources([string]$Root) {
    $files = foreach ($directory in 'ProAtmos','ProAtmos.Core','ProAtmos.Desktop','ProAtmos.Platform.Linux','ProAtmos.Vst3','installers','scripts','tests','docs') {
        $path = Join-Path $Root $directory
        if (!(Test-Path -LiteralPath $path -PathType Container)) { continue }
        Get-ChildItem -LiteralPath $path -File -Recurse |
            Where-Object { $_.FullName -notmatch '[\\/](bin|obj|TestResults|_deps)[\\/]' -and $_.Name -notlike '*_wpftmp*' }
    }
    $files += foreach ($name in 'global.json','LICENSE','README.md','.editorconfig','Directory.Build.props','Directory.Build.targets','NuGet.Config') {
        $path = Join-Path $Root $name
        if (Test-Path -LiteralPath $path -PathType Leaf) { Get-Item -LiteralPath $path }
    }
    Get-HashRecords $Root $files
}

function Get-PayloadHashes([string]$Directory) {
    $manifestPath = Join-Path $Directory 'BUILD.txt'
    $files = Get-ChildItem -LiteralPath $Directory -File -Recurse -Force | Where-Object FullName -cne $manifestPath
    Get-HashRecords $Directory $files
}

function Assert-WindowsFileList([string[]]$Records, [bool]$SourceArchive) {
    $paths = [IO.File]::ReadAllLines((Join-Path $PSScriptRoot 'windows/win-x64.files'))
    $missing = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in $paths) {
        if ($SourceArchive -and $path -cmatch '^ProAtmos(\.(Core|Desktop))?\.pdb$') { continue }
        if (!$missing.Add($path)) { throw "Duplicate Windows package entry: $path" }
    }
    foreach ($record in $Records) {
        if ($record -cnotmatch '^[A-F0-9]{64}  (.+)$') { throw 'Malformed Windows package record.' }
        $path = $Matches[1]
        if (!$missing.Remove($path)) { throw "Unexpected Windows package file: $path" }
    }
    if ($missing.Count) { throw "Missing Windows package files: $($missing -join ', ')" }
}

function Assert-Payload([string]$Directory, [string[]]$Manifest) {
    $header = [Array]::IndexOf($Manifest, 'Packaged files excluding BUILD.txt (SHA-256):')
    if ($header -lt 0 -or $header + 1 -ge $Manifest.Length) { throw 'The package has no payload manifest.' }
    $expected = $Manifest[($header + 1)..($Manifest.Length - 1)]
    $actual = @(Get-PayloadHashes $Directory)
    Assert-WindowsFileList $actual ($Manifest -ccontains 'Git revision: unavailable (source archive)')
    if ($actual.Count -ne $expected.Count -or (Compare-Object $actual $expected -CaseSensitive)) {
        throw 'Package contents differ from the SHA-256 manifest. Publish again before building Setup.'
    }
}
