param([string]$EvidenceDirectory)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
$Eng=Split-Path $PSScriptRoot -Parent
$TemporaryBase=if(-not [string]::IsNullOrWhiteSpace($env:RUNNER_TEMP)){$env:RUNNER_TEMP}elseif($IsMacOS){[Environment]::GetFolderPath([Environment+SpecialFolder]::UserProfile)}else{[IO.Path]::GetTempPath()}
$Parent=[IO.Path]::GetFullPath((Join-Path $TemporaryBase 'FileCatValidation'))
[void][IO.Directory]::CreateDirectory($Parent)
$Root=Join-Path $Parent ('filecat-draft-set-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($Root)
$Source='0123456789abcdef0123456789abcdef01234567';$Version='1.0.0-preview.3'
# The external filename contract for a package version; Setup names carry only the numeric version.
function Get-Contract([string]$V, [bool]$TerminalSetup){
    $N=($V -split '-')[0]
    $Rpm=if($V -cmatch '^(\d+\.\d+\.\d+)-([0-9A-Za-z]+(?:\.[0-9A-Za-z]+)*)$'){"$($Matches[1])-0.$($Matches[2])"}else{"$V-1"}
    $Contract = @{
        windows=@("FileCat-$N-win-x64-setup.exe","FileCat-$V-win-x64-portable.zip","FileCat-$V-win-x64-fdd.zip","sbom-$V-win-x64-setup-payload.spdx.json","sbom-$V-win-x64-portable.spdx.json","sbom-$V-win-x64-fdd.spdx.json","filecat-tui-$V-win-x64.zip","sbom-$V-win-x64-terminal-zip.spdx.json","FileCat-$N-win-arm64-setup.exe","FileCat-$V-win-arm64-portable.zip","FileCat-$V-win-arm64-fdd.zip","sbom-$V-win-arm64-setup-payload.spdx.json","sbom-$V-win-arm64-portable.spdx.json","sbom-$V-win-arm64-fdd.spdx.json","filecat-tui-$V-win-arm64.zip","sbom-$V-win-arm64-terminal-zip.spdx.json")
        linux=@("FileCat-$V-linux-x64.tar.gz","filecat_${V}_amd64.deb","FileCat-$V-x86_64.AppImage","FileCat-$V-linux-x64-appimage-runtime-source.tar.gz","sbom-$V-linux-x64-tar.spdx.json","sbom-$V-linux-x64-deb.spdx.json","sbom-$V-linux-x64-appimage.spdx.json","filecat-tui-$V-linux-x64.tar.gz","filecat-tui_${V}_amd64.deb","sbom-$V-linux-x64-terminal-tar.spdx.json","sbom-$V-linux-x64-terminal-deb.spdx.json")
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
$Cases=@(
    @{Name='preflight-complete'},@{Name='upload-complete';Verify=$true},
    @{Name='missing-platform';Error='Cannot find path'},
    @{Name='wrong-manifest-pin';Error='Selected manifest bytes changed'},
    @{Name='changed-last-platform';Error='Selected package bytes changed'},
    @{Name='existing-last-platform';Error='An existing release asset conflicts'},
    @{Name='upload-missing';Verify=$true;Error='Combined action upload is incomplete'},
    @{Name='upload-extra';Verify=$true;Error='Combined action upload is incomplete'},
    @{Name='upload-reused-cross-platform-id';Verify=$true;Error='Combined action upload contains duplicate'},
    @{Name='upload-cross-platform-name';Verify=$true;Error='Combined action upload contains duplicate'},
    @{Name='upload-wrong-platform';Verify=$true;Error='The action did not upload the complete'},
    @{Name='upload-remote-last-platform-hash';Verify=$true;Error='Remote asset identity or bytes differ'},
    @{Name='stable-ref';Error='Stable references cannot invoke a producer'},
    @{Name='rc-ref';Error='Draft package checks require a preview tag'},
    # The signed-candidate path (-SignedCandidate): each case behaves as the preview case its name ends with.
    @{Name='candidate-preflight-complete';Candidate=$true},@{Name='candidate-upload-complete';Verify=$true;Candidate=$true},
    @{Name='candidate-released-line-preflight';Candidate=$true;Line='1.1.1'},
    @{Name='candidate-preview-ref';Candidate=$true;Error='Signed-candidate package checks require an RC tag'},
    # Any release line: the version comes from the RC tag's numeric part.
    @{Name='candidate-other-line-preflight-complete';Candidate=$true;Line='2.0.10'},
    @{Name='candidate-feature-upload-complete';Verify=$true;Candidate=$true;Line='1.2.0'},
    @{Name='candidate-next-patch-upload-complete';Verify=$true;Candidate=$true;Line='1.1.2'}
)
$OriginalToken=$env:GH_TOKEN
$Observations=[Collections.Generic.List[object]]::new()
function Invoke-RestMethod($Uri,$Headers,$Method,$TimeoutSec){
    if($Method -cne 'Get' -or $Headers.Authorization -cne 'Bearer synthetic-control-token'){throw 'Unexpected transport contract.'}
    $Suffix=$Uri.Substring('https://api.github.com/repos/owned/fixture/'.Length);$Calls.Add($Suffix)
    if($Suffix -ceq "git/ref/tags/$CaseTag"){return [pscustomobject]@{object=[pscustomobject]@{type='commit';sha=$Source}}}
    if($Suffix -ceq 'releases?per_page=100&page=1'){return @([pscustomobject]@{id=51;tag_name=$CaseTag;draft=$true;prerelease=$true;immutable=$false})}
    if($Suffix -ceq 'releases/51/assets?per_page=100&page=1'){
        if($Case.ContainsKey('Verify')){return $Remote}
        if($Base -eq 'existing-last-platform'){return @($Remote | Where-Object {$_.name -ceq "FileCat-$CaseVersion-osx-arm64.zip"})}
        Write-Output -NoEnumerate -InputObject ([object[]]@()); return
    }
    throw 'Unexpected substituted API path.'
}
try{
    $env:GH_TOKEN='synthetic-control-token'
    foreach($Case in $Cases){
        $IsCandidate=$Case.ContainsKey('Candidate');$Base=$Case.Name -replace '^candidate-',''
        # A candidate's packages are named by its release version and selected with the RC tag that built them (I634).
        $Line=if($Case.ContainsKey('Line')){$Case.Line}else{'1.1.0'}
        $CaseVersion=if($IsCandidate){$Line}else{$Version};$CaseTag=if($IsCandidate){"v$Line-rc.1"}else{"v$Version"}
        $CandidateSelection=if($IsCandidate){@{CandidateRef="refs/tags/$CaseTag"}}else{@{}}
        $Directory=Join-Path $Root $Case.Name;[void][IO.Directory]::CreateDirectory($Directory)
        $Hashes=@{};$Uploaded=[Collections.Generic.List[object]]::new();$ExpectedPaths=[Collections.Generic.List[string]]::new()
        foreach($Platform in @('windows','linux','macos')){
            $PlatformRoot=Join-Path $Directory $Platform;[void][IO.Directory]::CreateDirectory($PlatformRoot)
            foreach($Name in @((Get-Contract $CaseVersion ($IsCandidate -and [version]$Line -gt [version]'1.1.1'))[$Platform])){[IO.File]::WriteAllText((Join-Path $PlatformRoot $Name),"owned external package set: $Name")}
            $Selection=& (Join-Path $Eng 'Select-ReleaseAssets.ps1') -Platform $Platform -Version $CaseVersion -SourceCommit $Source -ArtifactDirectory $PlatformRoot @CandidateSelection
            $Hashes[$Platform]=(Get-FileHash -LiteralPath $Selection.ManifestPath).Hash.ToLowerInvariant()
            foreach($FilePath in $Selection.Files){
                $File=Get-Item -LiteralPath $FilePath
                $Uploaded.Add([pscustomobject]@{id=201+$Uploaded.Count;name=$File.Name;label=$null;size=$File.Length;digest=('sha256:'+(Get-FileHash -LiteralPath $File.FullName).Hash.ToLowerInvariant())})
                $ExpectedPaths.Add($FilePath.Replace('\','/'))
            }
        }
        $Remote=@($Uploaded | ForEach-Object {[pscustomobject]@{id=$_.id;name=$_.name;label=$_.label;size=$_.size;digest=$_.digest}})
        if($Base -eq 'missing-platform'){[IO.File]::Delete((Join-Path $Directory "macos/FileCat-$CaseVersion-macos-assets.json"))}
        if($Base -eq 'wrong-manifest-pin'){$Hashes.macos='0'*64}
        if($Base -eq 'changed-last-platform'){[IO.File]::AppendAllText((Join-Path $Directory "macos/FileCat-$CaseVersion-osx-arm64.zip"),'changed')}
        if($Base -eq 'upload-missing'){$Uploaded.RemoveAt($Uploaded.Count-1)}
        if($Base -eq 'upload-extra'){$Uploaded.Add([pscustomobject]@{id=999;name='extra.zip';label=$null;size=1;digest=$null})}
        # Index 17: the first Linux file, after Windows' 16 files and its manifest.
        if($Base -eq 'upload-reused-cross-platform-id'){$Uploaded[17].id=$Uploaded[0].id}
        if($Base -eq 'upload-cross-platform-name'){$Uploaded[17].name=$Uploaded[0].name}
        if($Base -eq 'upload-wrong-platform'){$Uploaded[17].name='wrong-platform.zip'}
        if($Base -eq 'upload-remote-last-platform-hash'){$Remote[-1].digest='sha256:'+('0'*64)}
        $Arguments=@{ArtifactDirectory=$Directory;SourceCommit=$Source;Reference=$(if($Base -eq 'stable-ref'){'refs/tags/v1.1.0'}elseif($Base -eq 'rc-ref'){'refs/tags/v1.1.0-rc.1'}elseif($Base -eq 'preview-ref'){"refs/tags/v$Version"}else{"refs/tags/$CaseTag"});SignedCandidate=$IsCandidate;Repository='owned/fixture';WindowsManifestSHA256=$Hashes.windows;LinuxManifestSHA256=$Hashes.linux;MacOSManifestSHA256=$Hashes.macos;ReceiptDirectory=(Join-Path $Directory 'receipts')}
        $Output=Join-Path $Directory 'github-output.txt'
        if($Case.ContainsKey('Verify')){$Arguments.VerifyUpload=$true;$Arguments.ExpectedReleaseID=51;$Arguments.UploadedAssetsJson=ConvertTo-Json -InputObject @($Uploaded.ToArray()) -Depth 7}
        else{$Arguments.GitHubOutputPath=$Output}
        $Calls=[Collections.Generic.List[string]]::new();$Result=$null;$ErrorText=$null
        try{$Result=& (Join-Path $Eng 'Invoke-DraftPackageChecks.ps1') @Arguments}
        catch{$ErrorText=$_.ToString()}
        if($Case.ContainsKey('Error')){
            if($null -ne $Result -or $null -eq $ErrorText -or -not $ErrorText.StartsWith($Case.Error) -or (Test-Path -LiteralPath $Output)){throw "Package set refusal $($Case.Name) failed: $ErrorText"}
        }
        else{
            $ExpectedCount = $(if ($IsCandidate -and [version]$Line -gt [version]'1.1.1') {38} else {34}) + $(if ([version](($CaseVersion -split '-')[0]) -ge [version]'1.2.0') {17} else {0}) +
                $(if ([version](($CaseVersion -split '-')[0]) -gt [version]'1.2.0') {6} else {0})
            if($null -ne $ErrorText -or $Result.Files.Count -ne $ExpectedCount -or ($Result.Files -join "`n") -cne ($ExpectedPaths -join "`n") -or $Result.PlatformReceipts.Count -ne 3 -or $Result.Kind -cne $(if($IsCandidate){'signed-candidate'}else{'unsigned-preview'}) -or $Result.StablePromotionAuthorized -or $Result.CandidateQualified){throw "Complete package set failed: $ErrorText"}
            if(-not $Case.ContainsKey('Verify')){
                $Lines=Get-Content -LiteralPath $Output
                if($Lines.Count -ne ($ExpectedCount + 2) -or $Lines[0] -cne ('files<<'+$Lines[-1]) -or ($Lines[1..$ExpectedCount] -join "`n") -cne ($ExpectedPaths -join "`n")){throw 'Combined action list differs from exact package set.'}
            }
        }
        $Observations.Add([ordered]@{Case=$Case.Name;Expected=$(if($Case.ContainsKey('Error')){'refused'}else{'allowed'});Error=$ErrorText;Result=$Result;ReadOnlySubstitutedAPIPaths=@($Calls.ToArray());NoUploadOrRebuild=$true;Passed=$true})
    }
    $Record=[ordered]@{UTC=[DateTime]::UtcNow.ToString('o');WrapperSHA256=(Get-FileHash -LiteralPath (Join-Path $Eng 'Invoke-DraftPackageChecks.ps1')).Hash.ToLowerInvariant();ValidatorSHA256=(Get-FileHash -LiteralPath $PSCommandPath).Hash.ToLowerInvariant();GITHUB_SHA=$env:GITHUB_SHA;GITHUB_RUN_ID=$env:GITHUB_RUN_ID;GITHUB_RUN_ATTEMPT=$env:GITHUB_RUN_ATTEMPT;Pass=$Observations.Count;Cases=@($Observations.ToArray());SyntheticFixtures=$true;ActualGitHubAPIUsed=$false;ActualTagOrReleaseCreated=$false;StablePromotionAuthorized=$false}
    if($EvidenceDirectory){[void][IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($EvidenceDirectory));[IO.File]::WriteAllText((Join-Path $EvidenceDirectory 'draft-package-set-controls.json'),($Record | ConvertTo-Json -Depth 12),[Text.UTF8Encoding]::new($false))}
    $Record | ConvertTo-Json -Depth 12
}
finally{
    $env:GH_TOKEN=$OriginalToken
    $Resolved=[IO.Path]::GetFullPath($Root)
    if([IO.Path]::GetDirectoryName($Resolved) -ne $Parent.TrimEnd([IO.Path]::DirectorySeparatorChar) -or [IO.Path]::GetFileName($Resolved) -notmatch '^filecat-draft-set-[0-9a-f]{32}$' -or ((Get-Item -LiteralPath $Resolved).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Unexpected cleanup root.'}
    [IO.Directory]::Delete($Resolved,$true)
}
