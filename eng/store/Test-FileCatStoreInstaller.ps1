#Requires -Version 7.2
<# Verifies the public Store candidate without building, installing or contacting Partner Center. #>
param(
    [Parameter(Mandatory)][ValidatePattern('^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')][string]$Tag,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedInstallerSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9A-Fa-f]{64}$')][string]$ExpectedSignerSha256,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [uri]$StorePackageUrl
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Use Windows for Authenticode verification against the Windows trust store.' }

$version = $Tag.Substring(1)
$repo = 'benny-cz/FileCat'
$api = "https://api.github.com/repos/$repo"
$download = "https://github.com/$repo/releases/download/$Tag"
$headers = @{ Accept = 'application/vnd.github+json'; 'X-GitHub-Api-Version' = '2022-11-28' }
$release = Invoke-RestMethod -Uri "$api/releases/tags/$Tag" -Headers $headers -TimeoutSec 45
if ($release.tag_name -cne $Tag -or $release.draft -or $release.prerelease -or -not $release.immutable) {
    throw 'Use an exact published, immutable, stable FileCat release tag.'
}

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $OutputDirectory) -and @(Get-ChildItem -LiteralPath $OutputDirectory -Force).Count -ne 0) {
    throw 'The output directory must be new or empty.'
}
[void][IO.Directory]::CreateDirectory($OutputDirectory)

function Get-VerifiedReleaseAsset([string]$Name, [string]$ExpectedSha256) {
    $assets = @($release.assets | Where-Object name -CEQ $Name)
    $url = "$download/$Name"
    if ($assets.Count -ne 1 -or $assets[0].browser_download_url -cne $url -or $assets[0].digest -notmatch '^sha256:[0-9A-Fa-f]{64}$') {
        throw "Expected one public release asset with a versioned HTTPS URL and SHA-256 for $Name."
    }
    $asset = $assets[0]
    if ($ExpectedSha256 -and $asset.digest -ine "sha256:$ExpectedSha256") {
        throw "GitHub's digest for $Name differs from the expected SHA-256."
    }
    $path = Join-Path $OutputDirectory $Name
    # Ignore local curl configuration. Allow only HTTPS for the public URL and its CDN redirects.
    & curl.exe --disable --fail --silent --show-error --location --proto '=https' --proto-redir '=https' --max-time 300 --output $path $url
    if ($LASTEXITCODE -ne 0) { throw "Anonymous download of $Name failed (curl $LASTEXITCODE)." }
    $hash = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    if ("sha256:$hash" -ine $asset.digest -or (Get-Item -LiteralPath $path).Length -ne $asset.size) {
        throw "The downloaded $Name differs from the immutable release digest or size."
    }
    [pscustomobject]@{ Path = $path; Name = $Name; Url = $url; Id = $asset.id; Bytes = $asset.size; Sha256 = $hash }
}

$installer = Get-VerifiedReleaseAsset "FileCat-$version-win-x64-setup.exe" $ExpectedInstallerSha256
$manifestAsset = Get-VerifiedReleaseAsset "FileCat-$version-windows-assets.json"
$manifest = Get-Content -LiteralPath $manifestAsset.Path -Raw | ConvertFrom-Json
$source = (Invoke-RestMethod -Uri "$api/commits/$Tag" -Headers $headers -TimeoutSec 45).sha
$pin = @($manifest.Files | Where-Object Name -CEQ $installer.Name)
if ($manifest.Version -cne $version -or $source -cnotmatch '^[0-9a-f]{40}$' -or $source -cne $manifest.SourceCommit -or
    $pin.Count -ne 1 -or $pin[0].SHA256 -ine $installer.Sha256 -or $pin[0].Bytes -ne $installer.Bytes) {
    throw 'The Windows asset manifest must identify the exact installer and the source commit of the release tag.'
}

$mirror = $null
if ($StorePackageUrl) {
    if (-not $StorePackageUrl.IsAbsoluteUri -or $StorePackageUrl.Scheme -cne 'https' -or
        $StorePackageUrl.UserInfo -or $StorePackageUrl.Query -or $StorePackageUrl.Fragment -or
        -not $StorePackageUrl.AbsolutePath.EndsWith("/$($installer.Name)", [StringComparison]::Ordinal)) {
        throw 'Use a public HTTPS Store URL ending in the versioned installer filename, without credentials, query or fragment.'
    }

    $mirrorDirectory = Join-Path $OutputDirectory 'store-mirror'
    [void][IO.Directory]::CreateDirectory($mirrorDirectory)
    $mirrorPath = Join-Path $mirrorDirectory $installer.Name
    # Partner Center rejects redirects. Check the first GET response and verify the served bytes.
    $status = & curl.exe --disable --fail --silent --show-error --proto '=https' --max-time 300 `
        --write-out '%{http_code}' --output $mirrorPath $StorePackageUrl.AbsoluteUri
    if ($LASTEXITCODE -ne 0 -or $status -cne '200') {
        throw "The Store URL must return HTTP 200 without redirection. Received $status (curl $LASTEXITCODE)."
    }
    $mirrorHash = (Get-FileHash -LiteralPath $mirrorPath -Algorithm SHA256).Hash
    $mirrorBytes = (Get-Item -LiteralPath $mirrorPath).Length
    if ($mirrorHash -cne $installer.Sha256 -or $mirrorBytes -ne $installer.Bytes) {
        throw 'The Store download differs from the immutable release installer.'
    }
    $mirror = [pscustomobject]@{ Url = $StorePackageUrl.AbsoluteUri; HttpStatus = 200; Bytes = $mirrorBytes; Sha256 = $mirrorHash }
}

$signatureReport = Join-Path $OutputDirectory 'authenticode.json'
$summary = & (Join-Path $PSScriptRoot '../signing/Test-WindowsSignatures.ps1') -Path $installer.Path `
    -ExpectedSignerSha256 $ExpectedSignerSha256 -CheckRevocation -ReportPath $signatureReport
$report = [pscustomobject]@{
    Tag = $Tag; SourceCommit = $source; CandidateRef = $manifest.CandidateRef
    ReleaseId = $release.id; PublishedAt = $release.published_at; Immutable = $release.immutable
    Installer = $installer | Select-Object Name, Url, Id, Bytes, Sha256
    WindowsManifest = $manifestAsset | Select-Object Name, Url, Id, Bytes, Sha256
    StorePackage = $mirror
    InstallerSignatureSummary = $summary; InstalledPayloadVerified = $false
}
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'preflight.json') -Encoding utf8
$report
