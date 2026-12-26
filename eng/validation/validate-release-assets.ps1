param([string]$EvidenceDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$Selector = Join-Path (Split-Path $PSScriptRoot -Parent) 'Select-ReleaseAssets.ps1'
$TemporaryBase = if (-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)) {
    $env:RUNNER_TEMP
}
elseif ($IsMacOS) {
    [Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)
}
else {
    [IO.Path]::GetTempPath()
}
$TemporaryParent = [IO.Path]::GetFullPath((Join-Path $TemporaryBase 'FileCatValidation'))
[void][IO.Directory]::CreateDirectory($TemporaryParent)
$TestRoot = Join-Path $TemporaryParent ('filecat-release-assets-' + [guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($TestRoot)
$Commit = '0123456789abcdef0123456789abcdef01234567'
$Version = '1.1.0-preview.1-extra'
# The external filename contract for a package version: Setup names carry only the numeric version.
function Get-Contract([string]$V, [switch]$TerminalSetup) {
    $N = ($V -split '-')[0]
    $Rpm = if ($V -cmatch '^(\d+\.\d+\.\d+)-([0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)$') { "$($Matches[1])-0.$($Matches[2])" } else { "$V-1" }
    $Contract = @{
        windows=@("FileCat-$N-win-x64-setup.exe","FileCat-$V-win-x64-portable.zip","FileCat-$V-win-x64-fdd.zip","sbom-$V-win-x64-setup-payload.spdx.json","sbom-$V-win-x64-portable.spdx.json","sbom-$V-win-x64-fdd.spdx.json","filecat-tui-$V-win-x64.zip","sbom-$V-win-x64-terminal-zip.spdx.json",
            "FileCat-$N-win-arm64-setup.exe","FileCat-$V-win-arm64-portable.zip","FileCat-$V-win-arm64-fdd.zip","sbom-$V-win-arm64-setup-payload.spdx.json","sbom-$V-win-arm64-portable.spdx.json","sbom-$V-win-arm64-fdd.spdx.json","filecat-tui-$V-win-arm64.zip","sbom-$V-win-arm64-terminal-zip.spdx.json")
        linux=@("FileCat-$V-linux-x64.tar.gz","filecat_${V}_amd64.deb","FileCat-$V-x86_64.AppImage","FileCat-$V-linux-x64-appimage-runtime-source.tar.gz","sbom-$V-linux-x64-tar.spdx.json","sbom-$V-linux-x64-deb.spdx.json","sbom-$V-linux-x64-appimage.spdx.json",
            "filecat-tui-$V-linux-x64.tar.gz","filecat-tui_${V}_amd64.deb","sbom-$V-linux-x64-terminal-tar.spdx.json","sbom-$V-linux-x64-terminal-deb.spdx.json")
        macos=@("FileCat-$V-osx-arm64.zip","sbom-$V-osx-arm64-macos-app.spdx.json","filecat-tui-$V-osx-arm64.tar.gz","sbom-$V-osx-arm64-terminal-tar.spdx.json")
    }
    # From 1.2.0: the Fedora RPMs and Linux arm64 packages.
    if ([version]$N -ge [version]'1.2.0') {
        $Contract.linux = @($Contract.linux + "filecat-$Rpm.fc45.x86_64.rpm" + "filecat-tui-$Rpm.fc45.x86_64.rpm" + "filecat-launch-guard-$Rpm.fc45.x86_64.rpm" +
            "sbom-$V-linux-x64-rpm.spdx.json" + "sbom-$V-linux-x64-terminal-rpm.spdx.json" + "sbom-$V-linux-x64-launch-guard-rpm.spdx.json" +
            "FileCat-$V-linux-arm64.tar.gz" + "filecat_${V}_arm64.deb" + "sbom-$V-linux-arm64-tar.spdx.json" + "sbom-$V-linux-arm64-deb.spdx.json" +
            "FileCat-$V-aarch64.AppImage" + "FileCat-$V-linux-arm64-appimage-runtime-source.tar.gz" + "sbom-$V-linux-arm64-appimage.spdx.json" +
            "filecat-tui-$V-linux-arm64.tar.gz" + "filecat-tui_${V}_arm64.deb" + "sbom-$V-linux-arm64-terminal-tar.spdx.json" + "sbom-$V-linux-arm64-terminal-deb.spdx.json")
    }
    # After 1.2.0: the Flatpak and its launch service.
    if ([version]$N -gt [version]'1.2.0') {
        $Contract.linux = @($Contract.linux + "FileCat-$V-x86_64.flatpak" + "sbom-$V-linux-x64-flatpak.spdx.json" +
            "filecat-flatpak-bridge_${V}_all.deb" + "filecat-flatpak-bridge-$Rpm.fc45.noarch.rpm" +
            "sbom-$V-linux-x64-flatpak-bridge-deb.spdx.json" + "sbom-$V-linux-x64-flatpak-bridge-rpm.spdx.json")
    }
    if ($TerminalSetup) {
        $Files = $Contract.windows
        $Contract.windows = @($Files[0..7] + "filecat-tui-$V-win-x64-setup.exe" + "sbom-$V-win-x64-terminal-setup-payload.spdx.json" +
            $Files[8..15] + "filecat-tui-$V-win-arm64-setup.exe" + "sbom-$V-win-arm64-terminal-setup-payload.spdx.json")
    }
    $Contract
}
$Contract = Get-Contract $Version
$Observations = [Collections.Generic.List[object]]::new()
try {
    foreach ($Platform in @('windows','linux','macos')) {
        $Root = Join-Path $TestRoot $Platform
        [void][IO.Directory]::CreateDirectory($Root)
        $Names = $Contract[$Platform]
        # GitHub renames uploaded assets whose names contain other characters (such as a Debian version's '~'), which
        # the exact post-upload name check would then refuse.
        if (@($Names | Where-Object { $_ -cnotmatch '^[0-9A-Za-z][0-9A-Za-z._-]*[0-9A-Za-z]$' }).Count) { throw 'A release asset name contains characters GitHub renames.' }
        foreach ($Name in $Names) { [IO.File]::WriteAllBytes((Join-Path $Root $Name), [Text.Encoding]::UTF8.GetBytes("owned contract fixture: $Name")) }
        $ExtraName = switch ($Platform) { windows {'unrelated-probe.exe'} linux {'unrelated-probe.AppImage'} macos {'unrelated-probe.zip'} }
        $Extra = Join-Path $Root $ExtraName
        [IO.File]::WriteAllText($Extra, 'must never be selected')
        $Output = Join-Path $Root 'github-output.txt'
        $Result = & $Selector -Platform $Platform -Version $Version -SourceCommit $Commit -ArtifactDirectory $Root -GitHubOutputPath $Output
        $Manifest = Get-Content -LiteralPath $Result.ManifestPath -Raw | ConvertFrom-Json
        if (($Manifest.Files.Name -join "`n") -cne ($Names -join "`n") -or $Result.Files.Count -ne $Names.Count + 1) { throw 'Selected assets differ from the external filename contract.' }
        foreach ($Pin in $Manifest.Files) {
            $Bytes = [IO.File]::ReadAllBytes((Join-Path $Root $Pin.Name))
            if ($Pin.Bytes -ne $Bytes.Length -or $Pin.SHA256 -cne [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes)).ToLowerInvariant()) { throw 'Manifest does not describe actual fixture bytes.' }
        }
        if ($Manifest.SourceCommit -cne $Commit -or $Manifest.CandidateQualified -or $Manifest.SigningVerified) { throw 'Manifest identity or evidence classification is incorrect.' }
        $Emitted = Get-Content -LiteralPath $Output
        if ($Emitted.Count -ne $Names.Count + 5 -or $Emitted[0] -cne ('files<<' + $Emitted[-3]) -or ($Emitted[1..($Emitted.Count-4)] -join "`n") -cne ($Result.Files -join "`n") -or $Emitted -match 'unrelated-probe') { throw 'Action file list differs from the manifest allowlist.' }
        if ($Emitted[-2] -cne "manifest_path=$($Result.ManifestPath.Replace('\','/'))" -or $Emitted[-1] -cne "manifest_sha256=$((Get-FileHash -LiteralPath $Result.ManifestPath).Hash.ToLowerInvariant())") { throw 'Manifest output identity differs from selected bytes.' }
        $Original = [IO.File]::ReadAllBytes($Result.ManifestPath)
        $Refused = $false
        try { & $Selector -Platform $Platform -Version $Version -SourceCommit $Commit -ArtifactDirectory $Root | Out-Null }
        catch { $Refused = $true }
        if (-not $Refused -or [Convert]::ToHexString([IO.File]::ReadAllBytes($Result.ManifestPath)) -cne [Convert]::ToHexString($Original)) { throw 'Existing manifest was not preserved.' }
        $Observations.Add(@{Platform=$Platform;Assets=$Names.Count;HashesVerified=$true;ExtraExcluded=$true;ExistingManifestPreserved=$true;GitHubSafeNames=$true})
    }
    # A candidate is selected as its release version with its RC tag's reference (I634): every name carries the release
    # version and the manifest keeps the tag. The rule holds for any release line; 1.1.0 is the current one.
    $CandidateRef = 'refs/tags/v1.1.0-rc.1'
    foreach ($Candidate in @(@{Version='1.1.0';Reference=$CandidateRef}, @{Version='1.1.1';Reference='refs/tags/v1.1.1-rc.1'}, @{Version='1.0.0';Reference='refs/tags/v1.0.0-rc.10'},
        @{Version='1.1.2';Reference='refs/tags/v1.1.2-rc.1'}, @{Version='1.2.0';Reference='refs/tags/v1.2.0-rc.1'}, @{Version='2.0.10';Reference='refs/tags/v2.0.10-rc.12'})) {
        foreach ($Platform in @('windows','linux','macos')) {
            $Root = Join-Path $TestRoot "candidate-$($Candidate.Version)-$Platform"
            [void][IO.Directory]::CreateDirectory($Root)
            $Names = @((Get-Contract $Candidate.Version -TerminalSetup:([version]$Candidate.Version -gt [version]'1.1.1'))[$Platform])
            foreach ($Name in $Names) { [IO.File]::WriteAllBytes((Join-Path $Root $Name), [Text.Encoding]::UTF8.GetBytes("owned candidate fixture: $Name")) }
            $Result = & $Selector -Platform $Platform -Version $Candidate.Version -CandidateRef $Candidate.Reference -SourceCommit $Commit -ArtifactDirectory $Root
            $Manifest = Get-Content -LiteralPath $Result.ManifestPath -Raw | ConvertFrom-Json
            if (($Manifest.Files.Name -join "`n") -cne ($Names -join "`n") -or [IO.Path]::GetFileName($Result.ManifestPath) -cne "FileCat-$($Candidate.Version)-$Platform-assets.json") { throw "Candidate assets differ from the $($Candidate.Version) filename contract." }
            if ($Manifest.Version -cne $Candidate.Version -or $Manifest.CandidateRef -cne $Candidate.Reference -or -not $Manifest.InstallerVersionSuffixPreserved) { throw 'Candidate manifest identity is incorrect.' }
            $Observations.Add(@{Platform=$Platform;Case="candidate-$($Candidate.Version)";Assets=$Names.Count;CandidateRefRecorded=$true})
        }
    }
    $MissingSetupRoot = Join-Path $TestRoot 'candidate-missing-tui-setup'
    [void][IO.Directory]::CreateDirectory($MissingSetupRoot)
    foreach ($Name in (Get-Contract '1.2.0' -TerminalSetup).windows) {
        if ($Name -cne 'filecat-tui-1.2.0-win-arm64-setup.exe') { [IO.File]::WriteAllText((Join-Path $MissingSetupRoot $Name), $Name) }
    }
    $MissingSetupRefused = $false
    try { & $Selector -Platform windows -Version '1.2.0' -CandidateRef 'refs/tags/v1.2.0-rc.1' -SourceCommit $Commit -ArtifactDirectory $MissingSetupRoot | Out-Null }
    catch { $MissingSetupRefused = $_.ToString().Contains('filecat-tui-1.2.0-win-arm64-setup.exe') }
    if (-not $MissingSetupRefused -or @(Get-ChildItem -LiteralPath $MissingSetupRoot -Filter '*-assets.json').Count) { throw 'A missing ARM64 Terminal Setup did not block selection.' }
    $Observations.Add(@{Case='candidate-missing-tui-setup';RefusedBeforeOutput=$true})
    foreach ($Refusal in @(
        @{Case='rc-named';Version='1.1.0-rc.1';Error='Candidate packages are named by their release version'},
        @{Case='release-without-reference';Version='1.1.0';Error='A release-version package set needs its candidate reference'},
        @{Case='candidate-rc-named';Version='1.1.0-rc.1';Reference=$CandidateRef;Error='A candidate is selected as its release version'},
        @{Case='candidate-preview-reference';Version='1.1.0';Reference='refs/tags/v1.1.0-preview.3';Error='A candidate is selected as its release version'},
        @{Case='candidate-loose-reference';Version='1.1.0';Reference='refs/tags/v1.1.0-rc.01';Error='A candidate is selected as its release version'},
        @{Case='candidate-other-release';Version='1.1.0';Reference='refs/tags/v1.2.0-rc.1';Error='A candidate is selected as its release version'},
        @{Case='candidate-prefix-release';Version='1.1.0';Reference='refs/tags/v11.1.0-rc.1';Error='A candidate is selected as its release version'},
        @{Case='candidate-leading-zero';Version='01.1.0';Reference='refs/tags/v01.1.0-rc.1';Error='A candidate is selected as its release version'})) {
        $Root = Join-Path $TestRoot "refusal-$($Refusal.Case)"
        [void][IO.Directory]::CreateDirectory($Root)
        foreach ($Name in @((Get-Contract $Refusal.Version).macos)) { [IO.File]::WriteAllText((Join-Path $Root $Name), 'owned fixture') }
        $Output = Join-Path $Root 'github-output.txt'
        $Arguments = @{Platform='macos';Version=$Refusal.Version;SourceCommit=$Commit;ArtifactDirectory=$Root;GitHubOutputPath=$Output}
        if ($Refusal.ContainsKey('Reference')) { $Arguments.CandidateRef = $Refusal.Reference }
        $ErrorText = $null
        try { & $Selector @Arguments | Out-Null } catch { $ErrorText = $_.ToString() }
        if ($null -eq $ErrorText -or -not $ErrorText.StartsWith($Refusal.Error) -or (Test-Path -LiteralPath $Output) -or @(Get-ChildItem -LiteralPath $Root -Filter '*-assets.json').Count) { throw "Candidate naming case $($Refusal.Case) did not refuse before output: $ErrorText" }
        $Observations.Add(@{Case=$Refusal.Case;RefusedBeforeOutput=$true})
    }
    foreach ($Kind in @('missing','empty','directory','invalid-version','glob-root')) {
        $Root = Join-Path $TestRoot $(if ($Kind -eq 'glob-root') { 'glob[fixture]' } else { $Kind })
        [void][IO.Directory]::CreateDirectory($Root)
        $Name = $Contract.macos[0]
        if ($Kind -eq 'empty') { [IO.File]::WriteAllBytes((Join-Path $Root $Name), @()) }
        if ($Kind -eq 'directory') { [void][IO.Directory]::CreateDirectory((Join-Path $Root $Name)) }
        if ($Kind -in @('invalid-version','glob-root')) { [IO.File]::WriteAllText((Join-Path $Root $Name), 'owned fixture') }
        $Output = Join-Path $Root 'github-output.txt'
        $Refused = $false
        try { & $Selector -Platform macos -Version $(if ($Kind -eq 'invalid-version') { '../1.0.0' } else { $Version }) -SourceCommit $Commit -ArtifactDirectory $Root -GitHubOutputPath $Output | Out-Null }
        catch { $Refused = $true }
        if (-not $Refused -or (Test-Path -LiteralPath $Output) -or @(Get-ChildItem -LiteralPath $Root -Filter '*-assets.json').Count) { throw "Incomplete/invalid set $Kind did not refuse before output." }
        $Observations.Add(@{Case=$Kind;RefusedBeforeOutput=$true})
    }
    $Record = @{UTC=[DateTime]::UtcNow.ToString('o');SelectorSHA256=(Get-FileHash -LiteralPath $Selector).Hash.ToLowerInvariant();ValidatorSHA256=(Get-FileHash -LiteralPath $PSCommandPath).Hash.ToLowerInvariant();PowerShell=$PSVersionTable.PSVersion.ToString();GITHUB_SHA=$env:GITHUB_SHA;GITHUB_RUN_ID=$env:GITHUB_RUN_ID;GITHUB_RUN_ATTEMPT=$env:GITHUB_RUN_ATTEMPT;SyntheticFixtures=$true;ActualPackagesQualified=$false;Cases=@($Observations.ToArray());Pass=$Observations.Count}
    if ($EvidenceDirectory) {
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($EvidenceDirectory))
        [IO.File]::WriteAllText((Join-Path $EvidenceDirectory 'release-assets-controls.json'), ($Record | ConvertTo-Json -Depth 7), [Text.UTF8Encoding]::new($false))
    }
    $Record | ConvertTo-Json -Depth 7
}
finally {
    $Resolved = [IO.Path]::GetFullPath($TestRoot)
    if ([IO.Path]::GetDirectoryName($Resolved) -ne $TemporaryParent.TrimEnd([IO.Path]::DirectorySeparatorChar) -or [IO.Path]::GetFileName($Resolved) -notmatch '^filecat-release-assets-[0-9a-f]{32}$' -or ((Get-Item -LiteralPath $Resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unexpected cleanup root.' }
    [IO.Directory]::Delete($Resolved, $true)
}
