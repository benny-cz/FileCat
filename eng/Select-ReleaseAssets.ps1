<# Selects exact package outputs and records their bytes; this is not candidate qualification or promotion. #>
param(
    [Parameter(Mandatory)][ValidateSet('windows','linux','macos')][string]$Platform,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit,
    [string]$ArtifactDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts'),
    [string]$GitHubOutputPath,
    # A release candidate's packages are its release version X.Y.Z built from its vX.Y.Z-rc.N tag (I634): they are
    # selected as -Version X.Y.Z with that tag's reference, which the manifest records. Without one, a release version
    # or an RC-named set is refused.
    [string]$CandidateRef
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not [string]::IsNullOrEmpty($CandidateRef)) {
    if ($Version -cnotmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -or
        $CandidateRef -cnotmatch ('^refs/tags/v' + [regex]::Escape($Version) + '-rc\.[1-9][0-9]*$')) {
        throw 'A candidate is selected as its release version X.Y.Z with its exact vX.Y.Z-rc.N reference.'
    }
}
elseif ($Version -cnotmatch '-') {
    throw 'A release-version package set needs its candidate reference.'
}
elseif ($Version -cmatch '^[0-9]+\.[0-9]+\.[0-9]+-rc\.') {
    throw 'Candidate packages are named by their release version and selected with their candidate reference (I634).'
}
$Root = [IO.Path]::GetFullPath($ArtifactDirectory)
if ($Root -match '[\r\n\[\]{}()*?!]') { throw 'Artifact root cannot contain action glob metacharacters or newlines.' }
$Current = Get-Item -LiteralPath $Root -Force
if (-not $Current.PSIsContainer) { throw 'Artifact root must be a directory.' }
while ($null -ne $Current) {
    if ($Current.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Artifact paths cannot traverse links.' }
    $Current = $Current.Parent
}
$NumericVersion = ($Version -split '-')[0]
$Names = @(switch ($Platform) {
    windows {
        foreach ($Architecture in @('x64','arm64')) {
            "FileCat-$NumericVersion-win-$Architecture-setup.exe"
            "FileCat-$Version-win-$Architecture-portable.zip"
            "FileCat-$Version-win-$Architecture-fdd.zip"
            "sbom-$Version-win-$Architecture-setup-payload.spdx.json"
            "sbom-$Version-win-$Architecture-portable.spdx.json"
            "sbom-$Version-win-$Architecture-fdd.spdx.json"
            # The terminal frontend's console archive (eng/package-terminal-windows.ps1).
            "filecat-tui-$Version-win-$Architecture.zip"
            "sbom-$Version-win-$Architecture-terminal-zip.spdx.json"
            if ($CandidateRef -and [version]$Version -gt [version]'1.1.1') {
                "filecat-tui-$Version-win-$Architecture-setup.exe"
                "sbom-$Version-win-$Architecture-terminal-setup-payload.spdx.json"
            }
        }
    }
    linux {
        "FileCat-$Version-linux-x64.tar.gz"
        # Named with FileCat's version: GitHub renames assets whose names contain the Debian version's '~'.
        "filecat_${Version}_amd64.deb"
        "FileCat-$Version-x86_64.AppImage"
        "FileCat-$Version-linux-x64-appimage-runtime-source.tar.gz"
        "sbom-$Version-linux-x64-tar.spdx.json"
        "sbom-$Version-linux-x64-deb.spdx.json"
        "sbom-$Version-linux-x64-appimage.spdx.json"
        # The terminal frontend's server tarball and .deb (eng/package-terminal-linux.sh).
        "filecat-tui-$Version-linux-x64.tar.gz"
        "filecat-tui_${Version}_amd64.deb"
        "sbom-$Version-linux-x64-terminal-tar.spdx.json"
        "sbom-$Version-linux-x64-terminal-deb.spdx.json"
        # From 1.2.0: the Fedora RPMs and Linux arm64 packages.
        if ([version]$NumericVersion -ge [version]'1.2.0') {
            # The Fedora RPMs from the x64 tarballs (eng/fedora/build-rpms.sh), unsigned; a preview X.Y.Z-<pre> is RPM X.Y.Z-0.<pre>.
            $Rpm = if ($Version -cmatch '^(\d+\.\d+\.\d+)-([0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)$') { "$($Matches[1])-0.$($Matches[2])" } else { "$Version-1" }
            "filecat-$Rpm.fc45.x86_64.rpm"
            "filecat-tui-$Rpm.fc45.x86_64.rpm"
            "filecat-launch-guard-$Rpm.fc45.x86_64.rpm"
            "sbom-$Version-linux-x64-rpm.spdx.json"
            "sbom-$Version-linux-x64-terminal-rpm.spdx.json"
            "sbom-$Version-linux-x64-launch-guard-rpm.spdx.json"
            # Linux arm64: the tarballs, the .debs and the AppImage, whose runtime is FileCat's own aarch64 build.
            "FileCat-$Version-linux-arm64.tar.gz"
            "filecat_${Version}_arm64.deb"
            "sbom-$Version-linux-arm64-tar.spdx.json"
            "sbom-$Version-linux-arm64-deb.spdx.json"
            "FileCat-$Version-aarch64.AppImage"
            "FileCat-$Version-linux-arm64-appimage-runtime-source.tar.gz"
            "sbom-$Version-linux-arm64-appimage.spdx.json"
            "filecat-tui-$Version-linux-arm64.tar.gz"
            "filecat-tui_${Version}_arm64.deb"
            "sbom-$Version-linux-arm64-terminal-tar.spdx.json"
            "sbom-$Version-linux-arm64-terminal-deb.spdx.json"
        }
        # After 1.2.0: the Flatpak (eng/flatpak/build.sh), and the launch service that it needs on the system
        # (eng/flatpak-bridge/package-host.sh, eng/fedora/build-rpms.sh).
        if ([version]$NumericVersion -gt [version]'1.2.0') {
            "FileCat-$Version-x86_64.flatpak"
            "sbom-$Version-linux-x64-flatpak.spdx.json"
            "filecat-flatpak-bridge_${Version}_all.deb"
            "filecat-flatpak-bridge-$Rpm.fc45.noarch.rpm"
            "sbom-$Version-linux-x64-flatpak-bridge-deb.spdx.json"
            "sbom-$Version-linux-x64-flatpak-bridge-rpm.spdx.json"
        }
    }
    macos {
        "FileCat-$Version-osx-arm64.zip"; "sbom-$Version-osx-arm64-macos-app.spdx.json"
        # The terminal frontend's console archive (eng/package-terminal-macos.sh).
        "filecat-tui-$Version-osx-arm64.tar.gz"; "sbom-$Version-osx-arm64-terminal-tar.spdx.json"
    }
})
$Files = foreach ($Name in $Names) {
    $Path = Join-Path $Root $Name
    $File = Get-Item -LiteralPath $Path -Force
    if ($File.PSIsContainer -or ($File.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $File.Length -eq 0) {
        throw "Required package is not a nonempty regular file: $Name"
    }
    $Stream = [IO.File]::Open($Path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $Length = $Stream.Length
        $Digest = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Stream)).ToLowerInvariant()
    }
    finally { $Stream.Dispose() }
    [ordered]@{ Name=$Name; Bytes=$Length; SHA256=$Digest }
}
$ManifestName = "FileCat-$Version-$Platform-assets.json"
$ManifestPath = Join-Path $Root $ManifestName
if (Test-Path -LiteralPath $ManifestPath) { throw 'An asset manifest already exists; preserve its original bytes.' }
$Manifest = [ordered]@{
    SourceCommit=$SourceCommit; Platform=$Platform; Version=$Version
}
if (-not [string]::IsNullOrEmpty($CandidateRef)) { $Manifest.CandidateRef = $CandidateRef }
$Manifest.SelectorSHA256 = (Get-FileHash -LiteralPath $PSCommandPath -Algorithm SHA256).Hash.ToLowerInvariant()
$Manifest.Files = @($Files)
$Manifest.CandidateQualified = $false
$Manifest.SigningVerified = $false
$Manifest.InstallerVersionSuffixPreserved = ($Platform -ne 'windows' -or $Version -eq $NumericVersion)
$Utf8 = [Text.UTF8Encoding]::new($false)
$Stream = [IO.File]::Open($ManifestPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    $Bytes = $Utf8.GetBytes(($Manifest | ConvertTo-Json -Depth 5) + "`n")
    $Stream.Write($Bytes, 0, $Bytes.Length)
}
finally { $Stream.Dispose() }
$Paths = @($Names + $ManifestName | ForEach-Object { (Join-Path $Root $_).Replace('\','/') })
if ($GitHubOutputPath) {
    $Delimiter = 'FILECAT_RELEASE_ASSETS_' + [guid]::NewGuid().ToString('N')
    [IO.File]::AppendAllText([IO.Path]::GetFullPath($GitHubOutputPath), "files<<$Delimiter`n" + ($Paths -join "`n") + "`n$Delimiter`n", $Utf8)
    [IO.File]::AppendAllText([IO.Path]::GetFullPath($GitHubOutputPath), "manifest_path=$($ManifestPath.Replace('\','/'))`nmanifest_sha256=$((Get-FileHash -LiteralPath $ManifestPath).Hash.ToLowerInvariant())`n", $Utf8)
}
[pscustomobject]@{ ManifestPath=$ManifestPath; Files=$Paths; Manifest=$Manifest }
