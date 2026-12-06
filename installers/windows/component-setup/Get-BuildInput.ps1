function Get-BuildInput([string]$Name, [uri]$Url, [string]$Digest) {
    $cached = Join-Path $CacheDirectory $Name
    if ((Test-Path -LiteralPath $cached -PathType Leaf) -and
        (Get-FileHash -LiteralPath $cached -Algorithm SHA256).Hash -ceq $Digest) {
        return $cached
    }
    if ($Offline) { throw "Verified file $Name is missing from $CacheDirectory." }

    $temporary = Join-Path $CacheDirectory ('.download-' + [guid]::NewGuid().ToString('N'))
    try {
        $response = Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $temporary -PassThru
        if ($Url.Host -eq 'downloads.sourceforge.net' -and
            $response.Headers.'Content-Type' -match 'text/html') {
            $page = [IO.File]::ReadAllText($temporary)
            $refresh = [regex]::Match($page, '(?i)http-equiv="refresh" content="\d+; url=([^"]+)"')
            $mirror = $null
            if (!$refresh.Success -or ![uri]::TryCreate([Net.WebUtility]::HtmlDecode($refresh.Groups[1].Value),
                    [UriKind]::Absolute, [ref]$mirror) -or $mirror.Scheme -cne 'https' -or
                $mirror.Host -cne $Url.Host -or $mirror.AbsolutePath -cne $Url.AbsolutePath) {
                throw "Unexpected SourceForge download page for $Name. Download the file manually into $CacheDirectory."
            }
            Invoke-WebRequest -UseBasicParsing -Uri $mirror -OutFile $temporary
        }
        if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -cne $Digest) {
            throw "Unexpected SHA-256 for $Name."
        }
        if ([IO.File]::Exists($cached)) {
            [IO.File]::Replace($temporary, $cached, [Management.Automation.Language.NullString]::Value)
        } else {
            [IO.File]::Move($temporary, $cached)
        }
        return $cached
    } finally {
        [IO.File]::Delete($temporary)
    }
}
