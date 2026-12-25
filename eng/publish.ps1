<#
.SYNOPSIS
  Builds FileCat release payloads (plan §19.3).
.DESCRIPTION
  Produces, under artifacts/:
    publish/<rid>/                      self-contained ReadyToRun build (input for the installer)
    publish/setup-text-desktop/         the texts of the desktop's installer, the same for every <rid>
    FileCat-<ver>-<rid>-portable.zip    same build plus the FileCat.portable marker (state beside the exe)
    FileCat-<ver>-<rid>-fdd.zip         framework-dependent build (receives .NET servicing independently)
    sbom-<ver>-<rid>-setup-payload.spdx.json  exact self-contained payload + reviewed dependency identities
    sbom-<ver>-<rid>-portable.spdx.json       exact portable payload + reviewed dependency identities
    sbom-<ver>-<rid>-fdd.spdx.json            exact framework-dependent payload + reviewed dependency identities
  Without -Sign the payloads are unsigned. -Sign signs every unsigned PE file of both payloads with the identity that
  eng/signing/Invoke-Jsign.ps1 is configured for, after the notice checks and before the SBOMs and archives, so every
  later byte pin names signed files; signing/<rid>/ then holds the unsigned-input and signed-output manifests.
  No Windows candidate is qualified until a trusted signing provider and final-byte pipeline pass.
#>
# PowerShell 7 (pwsh): Windows PowerShell 5.1's .NET Framework lacks Path.GetRelativePath, which the notice checks use.
#Requires -Version 7
param(
    [string]$Version = "1.1.0-dev",
    [string]$ProductVersion,
    [string]$CandidateRef,
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release",
    [string]$ArtifactDirectory,
    [switch]$Sign,
    # Two-phase use keeps signing credentials away from the build: -PayloadOnly publishes and checks the payload folders
    # and stops; a later -FromPayload run (another machine, given the same folders) signs (-Sign) and packages them.
    [switch]$PayloadOnly,
    [switch]$FromPayload,
    # FileCat in English alone, without a choice of language: the way back when the localization itself has a defect, and
    # the build that the size of the languages is measured against.
    [switch]$EnglishOnly
)
$ErrorActionPreference = "Stop"
if ($PayloadOnly -and ($FromPayload -or $Sign)) { throw '-PayloadOnly stops before signing and packaging; it takes neither -FromPayload nor -Sign.' }
if ($EnglishOnly -and $FromPayload) { throw '-EnglishOnly chooses what is built; with -FromPayload the payload folders exist already.' }
# J's account-only Flatpak bridge is a development client and must not enter ordinary Windows payloads.
if (($env:FileCatFlatpakBridgeQualification -and $env:FileCatFlatpakBridgeQualification -cne 'false') -or
    ($env:FILECAT_FLATPAK_BRIDGE_QUALIFICATION -and $env:FILECAT_FLATPAK_BRIDGE_QUALIFICATION -cne '0')) {
    throw "Windows packages cannot select development Flatpak bridge qualification while J's release gates are open."
}
$root = Split-Path $PSScriptRoot -Parent
$artifacts = if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) {
    Join-Path $root "artifacts"
} else {
    [IO.Path]::GetFullPath($ArtifactDirectory)
}
$project = Join-Path $root "src/FileCat.App/FileCat.App.csproj"
[xml]$buildTargets = Get-Content -LiteralPath (Join-Path $root 'Directory.Build.targets') -Raw
$runtimeMinimum = $buildTargets.SelectSingleNode('/Project/PropertyGroup/FileCatServicedRuntimeVersion').InnerText
if ($runtimeMinimum -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw 'The serviced .NET runtime version is missing or invalid.' }
$publish = Join-Path $artifacts "publish/$Runtime"
$fdd = Join-Path $artifacts "publish/$Runtime-fdd"
$setupText = Join-Path $artifacts 'publish/setup-text-desktop'
$sourceCommit = @(& git -C $root rev-parse HEAD)[0].Trim()
$createdUtc = @(& git -C $root show -s --format=%cI $sourceCommit)[0].Trim()
if ($LASTEXITCODE -ne 0 -or $sourceCommit -cnotmatch '^[0-9a-f]{40}$' -or [string]::IsNullOrWhiteSpace($createdUtc)) {
    throw 'Cannot establish the exact source identity for artifact SBOMs.'
}
$product = if ([string]::IsNullOrWhiteSpace($ProductVersion)) { $Version } else { $ProductVersion }
# A release candidate X.Y.Z-rc.N is built as product version X.Y.Z, the numeric part of its own version (I634).
$candidatePattern = '^(?<release>(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))-rc\.[1-9][0-9]*$'
if (-not [string]::IsNullOrWhiteSpace($CandidateRef)) {
    if ($Version -cnotmatch $candidatePattern -or $CandidateRef -cne "refs/tags/v$Version" -or $product -cne $Matches.release) {
        throw 'An RC package requires its exact candidate ref and explicit product version (the numeric part of the RC version).'
    }
    if ($env:GITHUB_ACTIONS -eq 'true' -and ($env:GITHUB_REF -cne $CandidateRef -or $env:GITHUB_SHA -cne $sourceCommit)) {
        throw 'The RC ref and source must match the checked-out GitHub event.'
    }
} elseif ($Version -cmatch '^[0-9]+\.[0-9]+\.[0-9]+-rc\.' -or $product -cne $Version) {
    throw 'An RC package requires an explicit candidate ref and product version; other packages cannot override their version.'
}
$versionPrefix = ($product -split '-')[0]
$versionArgs = @("-p:Version=$product", "-p:VersionPrefix=$versionPrefix")
if (-not [string]::IsNullOrWhiteSpace($CandidateRef)) {
    $versionArgs += "-p:InformationalVersion=$product+$sourceCommit"
    $versionArgs += '-p:IncludeSourceRevisionInInformationalVersion=false'
}
# No package has a test language, whatever the environment says.
$languageArgs = @('-p:FileCatTestLanguages=false')
if ($EnglishOnly) { $languageArgs += '-p:FileCatLocalizedCatalogs=false' } # never "true": two projects say false themselves
# A candidate is its release version (for example FileCat 1.1.0) built from its RC reference, and its bytes say so
# throughout (I634): the informational version (About, --version, the update check) and every file name carry the
# release version, so the qualified files can be published unchanged. The reference stays in the producer manifests and the candidate's draft; the commit is in the
# informational version.
$packageVersion = if ([string]::IsNullOrWhiteSpace($CandidateRef)) { $Version } else { $product }
# The SBOMs name their source. Uncommitted build inputs are refused in CI and named by a state hash elsewhere,
# so an SBOM never claims a clean commit it was not built from.
$buildInputs = @('src', 'eng', 'lang', 'licenses', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json', 'THIRD-PARTY-NOTICES.md', 'LICENSE', 'FileCat.slnx')
$changedInputs = @(& git -C $root status --porcelain=v1 --untracked-files=all -- $buildInputs)
$sourceIdentity = $sourceCommit
if ($changedInputs.Count -gt 0) {
    if ($env:GITHUB_ACTIONS -eq 'true') { throw 'Release packaging needs a clean checkout of every build input: ' + ($changedInputs -join '; ') }
    $state = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    $state.AppendData([Text.Encoding]::UTF8.GetBytes((& git -C $root diff HEAD --binary -- $buildInputs | Out-String)))
    foreach ($path in @(& git -C $root ls-files --others --exclude-standard -- $buildInputs | Sort-Object)) {
        $state.AppendData([Text.Encoding]::UTF8.GetBytes($path + "`n"))
        $state.AppendData([IO.File]::ReadAllBytes((Join-Path $root $path)))
    }
    $sourceIdentity = "$sourceCommit+dirty." + [Convert]::ToHexString($state.GetHashAndReset()).ToLowerInvariant()
    Write-Warning "Packaging uncommitted changes; the SBOMs record source $sourceIdentity."
}
$sbomSetup = Join-Path $artifacts "sbom-$packageVersion-$Runtime-setup-payload.spdx.json"
$sbomPortable = Join-Path $artifacts "sbom-$packageVersion-$Runtime-portable.spdx.json"
$sbomFdd = Join-Path $artifacts "sbom-$packageVersion-$Runtime-fdd.spdx.json"

$signingManifests = Join-Path $artifacts "signing/$Runtime"
if ($FromPayload) {
    foreach ($dir in @($publish, $fdd, $setupText)) {
        if (-not (Test-Path -LiteralPath $dir -PathType Container)) { throw "-FromPayload needs the payload folder $dir that a -PayloadOnly run produced." }
    }
    # A signing step may already have signed these folders; its manifests stay unless this run signs them itself.
    if ($Sign) { Remove-Item -Recurse -Force $signingManifests -ErrorAction SilentlyContinue }
} else {
    Remove-Item -Recurse -Force $publish, $fdd, $setupText, $signingManifests -ErrorAction SilentlyContinue
}
Remove-Item -Force $sbomSetup, $sbomPortable, $sbomFdd, (Join-Path $artifacts "sbom-$packageVersion-$Runtime.json") -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $artifacts | Out-Null

if (-not $FromPayload) {
    Write-Host "Publishing self-contained $Runtime ($packageVersion)"
    dotnet publish $project -c $Configuration -r $Runtime --self-contained true -p:PublishReadyToRun=true `
        @versionArgs @languageArgs -p:DebugType=embedded -p:StartupHookSupport=false -p:FileCatFlatpakBridgeQualification=false -o $publish
    if ($LASTEXITCODE -ne 0) { throw "self-contained publish failed" }

    # Its administrator window, too, must not run a startup hook that the account's environment names (I644).
    Write-Host "Publishing framework-dependent $Runtime"
    dotnet publish $project -c $Configuration -r $Runtime --self-contained false -p:PublishReadyToRun=true `
        @versionArgs @languageArgs -p:FileCatFrameworkDependentRelease=true -p:DebugType=embedded -p:StartupHookSupport=false -p:FileCatFlatpakBridgeQualification=false -o $fdd
    if ($LASTEXITCODE -ne 0) { throw "framework-dependent publish failed" }

    # The per-plan administrator helper (ADR-14) sits beside FileCat.exe; it runs only from Program Files.
    # Only the installed (self-contained) build carries it (DEC-04): the framework-dependent ZIP would make an elevated
    # process resolve the shared .NET runtime, and the portable build lives in a folder its user can change.
    $broker = Join-Path $root "src/FileCat.PrivilegedHost/FileCat.PrivilegedHost.csproj"
    dotnet publish $broker -c $Configuration -r $Runtime --self-contained true -p:PublishReadyToRun=true `
        @versionArgs @languageArgs -p:DebugType=embedded -o $publish
    if ($LASTEXITCODE -ne 0) { throw "administrator helper publish failed" }

    # The Shell helper (TV-16) runs Windows thumbnail and icon handlers outside FileCat, at low integrity in a job object.
    $shellHost = Join-Path $root "src/FileCat.ShellHost/FileCat.ShellHost.csproj"
    dotnet publish $shellHost -c $Configuration -r $Runtime --self-contained true -p:PublishReadyToRun=true `
        @versionArgs @languageArgs -p:DebugType=embedded -o $publish
    if ($LASTEXITCODE -ne 0) { throw "Shell helper publish failed" }
    dotnet publish $shellHost -c $Configuration -r $Runtime --self-contained false -p:PublishReadyToRun=true `
        @versionArgs @languageArgs -p:FileCatFrameworkDependentRelease=true -p:DebugType=embedded -o $fdd
    if ($LASTEXITCODE -ne 0) { throw "framework-dependent Shell helper publish failed" }

    # A notice folder whose SHA256SUMS has the reviewed hash and lists exactly its other files, each with its bytes.
    function Assert-PinnedNotices([string]$Folder, [string]$Name) {
        $sums = Join-Path $Folder 'SHA256SUMS'
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $sums).Hash -ne 'B036603DAC3E8D14A520DEFDB0545DA9DB8F384808F97CFBDF877E70CB05807C') {
            throw "$Name/SHA256SUMS differs from the reviewed notice set"
        }
        $expected = @{}
        foreach ($line in [IO.File]::ReadAllLines($sums)) {
            # A relative path with forward slashes only, never rooted or climbing out of the folder.
            if ($line -cnotmatch '^([0-9a-f]{64})  ([^/\\][^\\]*)$' -or $Matches[2].Split('/') -contains '..') {
                throw "$Name/SHA256SUMS has a malformed line"
            }
            $expected[$Matches[2]] = $Matches[1]
        }
        $actual = @(Get-ChildItem -LiteralPath $Folder -Recurse -File | ForEach-Object {
            [IO.Path]::GetRelativePath($Folder, $_.FullName).Replace([IO.Path]::DirectorySeparatorChar, '/') } | Where-Object { $_ -cne 'SHA256SUMS' })
        if ($actual.Count -ne $expected.Count) { throw "$Name has files that SHA256SUMS does not list, or lacks some it does" }
        foreach ($relative in $actual) {
            if (-not $expected.ContainsKey($relative) -or
                (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $Folder $relative)).Hash.ToLowerInvariant() -cne $expected[$relative]) {
                throw "$Name/$relative differs from its pinned bytes"
            }
        }
    }

    foreach ($dir in @($publish, $fdd)) {
        Copy-Item (Join-Path $root "LICENSE") $dir -Force
        Copy-Item (Join-Path $root "THIRD-PARTY-NOTICES.md") $dir -Force
        $sshNetNotices = Join-Path $dir "licenses/sshnet"
        New-Item -ItemType Directory -Force -Path $sshNetNotices | Out-Null
        Copy-Item -LiteralPath (Join-Path $root "licenses/sshnet/LICENSE") -Destination $sshNetNotices -Force
        Copy-Item -LiteralPath (Join-Path $root "licenses/sshnet/LICENSE-bcrypt") -Destination $sshNetNotices -Force
        # FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
        $cldr = Join-Path $dir "licenses/cldr"
        New-Item -ItemType Directory -Force -Path $cldr | Out-Null
        Copy-Item -LiteralPath (Join-Path $root "licenses/cldr/LICENSE"), (Join-Path $root "licenses/cldr/README.md") -Destination $cldr -Force
        dotnet run --project (Join-Path $root "eng/DependencyNotices") -c Release -- `
            (Join-Path $root "licenses/dependencies") (Join-Path $root "src/FileCat.App/packages.lock.json") $dir (Join-Path $dir "licenses/dependencies")
        if ($LASTEXITCODE -ne 0) { throw "dependency notice validation failed" }
        # FileCat.Archives.Rar15.dll is LGPL-2.1-or-later (ported XADMaster code): its full license text ships with it.
        $xadmaster = Join-Path $dir "licenses/xadmaster"
        New-Item -ItemType Directory -Force -Path $xadmaster | Out-Null
        Copy-Item (Join-Path $root "licenses/xadmaster/LICENSE"), (Join-Path $root "licenses/xadmaster/README.md") $xadmaster -Force
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $xadmaster "LICENSE")).Hash -ne '9B872A8A070B8AD329C4BD380FB1BF0000F564C75023EC8E1E6803F15364B9E9') {
            throw "licenses/xadmaster/LICENSE differs from XADMaster's LGPL text"
        }
        # FileCat.SharpCompress.dll is FileCat's build of SharpCompress, whose components keep their own licenses: its license
        # texts, notices and component inventory ship byte for byte, as licenses/sharpcompress/SHA256SUMS pins them.
        $sharpCompress = Join-Path $dir "licenses/sharpcompress"
        New-Item -ItemType Directory -Force -Path $sharpCompress | Out-Null
        Copy-Item (Join-Path $root "licenses/sharpcompress/*") $sharpCompress -Recurse -Force
        Assert-PinnedNotices $sharpCompress 'licenses/sharpcompress'
        # Every language that people can choose is in the payload, and no test language.
        $payloadArgs = @('payload', $dir, '--root', $root)
        if ($EnglishOnly) { $payloadArgs += '--english-only' }
        dotnet (Join-Path $root 'eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll') @payloadArgs
        if ($LASTEXITCODE -ne 0) { throw "the payload has the wrong languages: $dir" }
    }
    # The installer's texts come from the catalogs. They are part of the payload: the signing run checks them like the
    # programs, and compiles the installer without running anything that was built here.
    $setupArgs = @('setup', '--product', 'desktop', '--out', $setupText, '--root', $root)
    if ($EnglishOnly) { $setupArgs += '--english-only' }
    dotnet (Join-Path $root 'eng/localization/tool/bin/Release/net10.0/filecat-l10n.dll') @setupArgs
    if ($LASTEXITCODE -ne 0) { throw "the texts of the installer could not be written" }
}

$expectedMachine = if ($Runtime -eq 'win-arm64') { 0xAA64 } else { 0x8664 }
foreach ($config in @('FileCat.runtimeconfig.json', 'FileCat.ShellHost.runtimeconfig.json')) {
    $runtimeOptions = (Get-Content -LiteralPath (Join-Path $fdd $config) -Raw | ConvertFrom-Json).runtimeOptions
    $frameworks = @($runtimeOptions.framework) + @($runtimeOptions.frameworks)
    $netCore = @($frameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' })
    if ($netCore.Count -ne 1 -or $netCore[0].version -ne $runtimeMinimum) {
        throw "The framework-dependent $config must require at least .NET $runtimeMinimum."
    }
}
foreach ($payload in @($publish, $fdd)) {
    $kind = if ($payload -eq $publish) { 'self-contained' } else { 'framework-dependent' }
    $programs = @('FileCat', 'FileCat.ShellHost') + @(if ($payload -eq $publish) { 'FileCat.PrivilegedHost' })
    foreach ($program in $programs) {
        $runtimeConfig = Get-Content -LiteralPath (Join-Path $payload "$program.runtimeconfig.json") -Raw | ConvertFrom-Json
        $startupHooks = $runtimeConfig.runtimeOptions.configProperties.'System.StartupHookProvider.IsSupported'
        if ($startupHooks -isnot [bool] -or $startupHooks) {
            throw "The $kind payload's $program must disable .NET startup hooks."
        }
    }
    # Every Windows package opens its administrator window through this launcher (I644); FileCat refuses without it.
    $launcher = Join-Path $payload 'FileCat.AdminLauncher.exe'
    if (-not (Test-Path -LiteralPath $launcher -PathType Leaf)) { throw "The $kind payload lacks the administrator window launcher FileCat.AdminLauncher.exe." }
    $bytes = [IO.File]::ReadAllBytes($launcher)
    $header = if ($bytes.Length -ge 64) { [BitConverter]::ToInt32($bytes, 0x3C) } else { -1 }
    if ($header -lt 0 -or $header + 6 -gt $bytes.Length -or [BitConverter]::ToUInt32($bytes, $header) -ne 0x4550 -or
        [BitConverter]::ToUInt16($bytes, $header + 4) -ne $expectedMachine) {
        throw "The $kind payload's FileCat.AdminLauncher.exe is not a $Runtime program."
    }
}

if ($PayloadOnly) {
    Write-Host "Payload folders are ready for signing and packaging: $publish, $fdd, $setupText"
    return
}

if ($Sign) {
    & (Join-Path $PSScriptRoot 'signing/Sign-WindowsPayload.ps1') -Path $publish, $fdd -ManifestDirectory $signingManifests | Select-Object FilesSigned, DistinctFilesSigned, VendorSigned | Out-Host
}

function Write-ArtifactSbom([string]$Payload, [string]$Kind, [string]$Output, [string[]]$Extra = @()) {
    & dotnet run --project (Join-Path $root 'eng/ArtifactSbom') -c Release -- `
        $Payload (Join-Path $root 'licenses/dependencies/index.json') $packageVersion $Runtime $Kind `
        $sourceIdentity $createdUtc $Output @Extra
    if ($LASTEXITCODE -ne 0) { throw "artifact SBOM failed: $Kind" }
}

# These describe exact unpacked payload trees and reviewed dependency/runtime identities. The final package
# manifest separately pins the outer archive/installer bytes; signing and candidate qualification remain later gates.
# The installer adds Inno Setup's license text to the installed tree (eng/installer/FileCat.iss); the setup SBOM lists it
# under Inno Setup's own package, with the loader and uninstaller the pinned compiler supplies.
$innoVersion = (Get-Content -LiteralPath (Join-Path $root 'eng/toolchains/inno-setup.json') -Raw | ConvertFrom-Json).Version
Write-ArtifactSbom $publish 'setup-payload' $sbomSetup @("licenses/InnoSetup-$innoVersion.txt=$(Join-Path $root "eng/installer/licenses/InnoSetup-$innoVersion.txt")")
Write-ArtifactSbom $fdd 'fdd' $sbomFdd

# Portable ZIP: same binaries plus the marker that keeps settings and data beside the executable.
$portableStage = Join-Path $artifacts "stage-portable"
Remove-Item -Recurse -Force $portableStage -ErrorAction SilentlyContinue
Copy-Item -Recurse $publish $portableStage
New-Item -ItemType File -Path (Join-Path $portableStage "FileCat.portable") -Force | Out-Null
# Portable mode has no administrator retry: a helper in a user-writable folder could be replaced (ADR-14).
Remove-Item (Join-Path $portableStage "FileCat.PrivilegedHost.*") -Force
Write-ArtifactSbom $portableStage 'portable' $sbomPortable
$portableZip = Join-Path $artifacts "FileCat-$packageVersion-$Runtime-portable.zip"
Remove-Item $portableZip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $portableStage "*") -DestinationPath $portableZip
Remove-Item -Recurse -Force $portableStage

$fddHelper = @(Get-ChildItem -LiteralPath $fdd -Recurse -File -Filter "FileCat.PrivilegedHost.*")
if ($fddHelper.Count -ne 0) { throw "the framework-dependent payload must not contain the administrator helper (DEC-04): $($fddHelper.Name -join ', ')" }
$fddZip = Join-Path $artifacts "FileCat-$packageVersion-$Runtime-fdd.zip"
Remove-Item $fddZip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $fdd "*") -DestinationPath $fddZip

Write-Host "Done:"
Get-ChildItem $artifacts -File | ForEach-Object { "  " + $_.Name + "  " + [math]::Round($_.Length / 1MB, 1) + " MB" }
