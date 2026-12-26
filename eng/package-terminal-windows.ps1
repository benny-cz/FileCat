<#
.SYNOPSIS
Builds the FileCat terminal frontend's Windows console payload (plan Package 3) under artifacts\terminal\:
  filecat-tui-<ver>-<rid>.zip                   self-contained console build: filecat-tui.exe and a paired windowless
                                                archive worker, with notices, licenses and a README
  sbom-<ver>-<rid>-terminal-zip.spdx.json
  SHA256SUMS-terminal-<ver>-<rid>

.DESCRIPTION
The desktop payloads stay with eng/publish.ps1. Built on its own, the archive is not signed. A release candidate's is:
the signing run (eng/signing/Invoke-WindowsSigningRun.ps1) publishes the payload with -PayloadOnly, signs it with the
desktop's payloads, and writes the archive and its SBOM from the signed payload with -FromPayload. Its notices come from
the reviewed snapshot licenses\terminal-windows-dependencies, which must match the Windows host's lock.

A release candidate X.Y.Z-rc.N passes -ProductVersion X.Y.Z and -CandidateRef refs/tags/vX.Y.Z-rc.N, and is built and
named as X.Y.Z (I634), as eng/publish.ps1 builds the desktop payloads.

.EXAMPLE
pwsh eng/package-terminal-windows.ps1 1.1.0-dev.terminal.12 win-x64
#>
param(
    [string]$Version = '1.1.0-dev',
    [ValidateSet('win-x64', 'win-arm64')][string]$Rid = 'win-x64',
    [string]$ProductVersion,
    [string]$CandidateRef,
    # Where the payload (publish\<rid>-terminal) and the archive go; artifacts\terminal by default.
    [string]$ArtifactDirectory,
    # Two phases, as eng/publish.ps1: -PayloadOnly publishes and checks the payload and stops; a later -FromPayload run
    # (after signing) writes the archive and its SBOM from that payload.
    [switch]$PayloadOnly,
    [switch]$FromPayload,
    # Also write the SBOM used to compile the separate Terminal Setup from these same payload bytes.
    [switch]$SetupPayloadSbom
)
$ErrorActionPreference = 'Stop'
if ($PayloadOnly -and $FromPayload) { throw '-PayloadOnly and -FromPayload are the two phases of one build; take one.' }
if ($PayloadOnly -and $SetupPayloadSbom) { throw 'Generate the Setup SBOM with the final payload, after signing where applicable.' }
$root = Split-Path -Parent $PSScriptRoot
$out = if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) { Join-Path $root 'artifacts\terminal' } else { [IO.Path]::GetFullPath($ArtifactDirectory) }
# Named apart from the desktop's publish\<rid>, so both payloads can share one artifact folder (the signing run's).
$pub = Join-Path $out "publish\$Rid-terminal"
# The texts of the Terminal Setup, the same for both architectures. They are part of the payload: the signing run checks
# them like the programs, and compiles the installer without running anything that was built here.
$setupText = Join-Path $out 'publish\setup-text-terminal'

function Invoke-Checked([string]$File, [string[]]$Arguments) {
    & $File @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$File failed with exit code $LASTEXITCODE." }
}

function Get-Sha256([string]$Path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $Path).Hash.ToLowerInvariant() }

function Get-PeSubsystem([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 256 -or $bytes[0] -ne 77 -or $bytes[1] -ne 90) { throw "Not a PE apphost: $Path" }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3c)
    if ($peOffset -lt 64 -or $peOffset -gt 1048576 -or $bytes.Length -lt $peOffset + 94 -or
        $bytes[$peOffset] -ne 80 -or $bytes[$peOffset + 1] -ne 69) { throw "Invalid PE apphost: $Path" }
    return [BitConverter]::ToUInt16($bytes, $peOffset + 24 + 68)
}

function Get-PeMachine([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -lt 256 -or $bytes[0] -ne 77 -or $bytes[1] -ne 90) { throw "Not a PE apphost: $Path" }
    $peOffset = [BitConverter]::ToInt32($bytes, 0x3c)
    if ($peOffset -lt 64 -or $peOffset -gt 1048576 -or $bytes.Length -lt $peOffset + 6 -or
        $bytes[$peOffset] -ne 80 -or $bytes[$peOffset + 1] -ne 69) { throw "Invalid PE apphost: $Path" }
    return [BitConverter]::ToUInt16($bytes, $peOffset + 4)
}

# The SBOM names its source: the commit, and the hash of any uncommitted build input (refused in CI).
$sourceCommit = (git -C $root rev-parse HEAD).Trim()
$createdUtc = (git -C $root show -s --format=%cI $sourceCommit).Trim()
if ($sourceCommit -notmatch '^[0-9a-f]{40}$' -or -not $createdUtc) { throw 'Cannot establish exact source identity for the artifact SBOM.' }
$product = if ([string]::IsNullOrWhiteSpace($ProductVersion)) { $Version } else { $ProductVersion }
if (-not [string]::IsNullOrWhiteSpace($CandidateRef)) {
    if ($Version -cnotmatch '^(?<release>(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*))-rc\.[1-9][0-9]*$' -or
        $CandidateRef -cne "refs/tags/v$Version" -or $product -cne $Matches.release) {
        throw 'An RC package requires its exact candidate ref and explicit product version (the numeric part of the RC version).'
    }
    if ($env:GITHUB_ACTIONS -eq 'true' -and ($env:GITHUB_REF -cne $CandidateRef -or $env:GITHUB_SHA -cne $sourceCommit)) {
        throw 'The RC ref and source must match the checked-out GitHub event.'
    }
    $Version = $product
} elseif ($Version -cmatch '^[0-9]+\.[0-9]+\.[0-9]+-rc\.' -or $product -cne $Version) {
    throw 'An RC package requires an explicit candidate ref and product version; other packages cannot override their version.'
}
if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$') { throw "Unsupported version: $Version" }
$prefix = $Version.Split('-')[0]
$inputs = @('src', 'eng', 'lang', 'licenses', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props', 'global.json', 'LICENSE', 'FileCat.slnx')
$sourceIdentity = $sourceCommit
$dirty = git -C $root status --porcelain=v1 --untracked-files=all -- @inputs
if ($dirty) {
    if ($env:GITHUB_ACTIONS -eq 'true') { throw 'Release packaging needs a clean checkout of every build input.' }
    # The exact bytes of the uncommitted state: git's binary diff, then each untracked file's name and bytes.
    $sha = [System.Security.Cryptography.IncrementalHash]::CreateHash([System.Security.Cryptography.HashAlgorithmName]::SHA256)
    $start = [System.Diagnostics.ProcessStartInfo]::new('git')
    foreach ($argument in @('-C', $root, 'diff', 'HEAD', '--binary', '--') + $inputs) { $start.ArgumentList.Add($argument) }
    $start.RedirectStandardOutput = $true
    $start.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($start)
    $buffer = [byte[]]::new(65536)
    while (($read = $process.StandardOutput.BaseStream.Read($buffer, 0, $buffer.Length)) -gt 0) { $sha.AppendData($buffer, 0, $read) }
    $process.WaitForExit()
    $untracked = git -C $root ls-files --others --exclude-standard -- @inputs | Sort-Object { $_ } -Culture ([cultureinfo]::InvariantCulture)
    foreach ($path in $untracked) {
        $sha.AppendData([Text.Encoding]::UTF8.GetBytes($path + "`n"))
        $sha.AppendData([IO.File]::ReadAllBytes((Join-Path $root $path)))
    }
    $sourceIdentity = "$sourceCommit+dirty." + [Convert]::ToHexString($sha.GetHashAndReset()).ToLowerInvariant()
    Write-Warning "packaging uncommitted changes; the SBOM records source $sourceIdentity"
}

New-Item -ItemType Directory -Force -Path $out | Out-Null
if ($FromPayload) {
    # The archive is made from the payload a -PayloadOnly run published (and a signing step may have signed since).
    if (-not (Test-Path -LiteralPath (Join-Path $pub 'filecat-tui.exe'))) { throw "-FromPayload needs the payload folder $pub that a -PayloadOnly run produced." }
    if (-not (Test-Path -LiteralPath (Join-Path $pub 'filecat-tui-admin.exe'))) { throw "-FromPayload needs the native administrator launcher in $pub." }
    if (-not (Test-Path -LiteralPath $setupText -PathType Container)) { throw "-FromPayload needs the folder $setupText that a -PayloadOnly run produced." }
} else {
    foreach ($folder in $pub, $setupText) { if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force } }
    # A self-contained, ReadyToRun build without startup hooks; the host renames its apphost to filecat-tui.exe and leaves
    # WebView2 out (both enforced by the project).
    Invoke-Checked dotnet @('build', (Join-Path $root 'src\FileCat.Terminal.WindowsHost\FileCat.Terminal.WindowsHost.csproj'),
        '-t:Rebuild', '-c', 'Release', '-r', $Rid, '--self-contained', 'true', '-p:FileCatTestLanguages=false', '-p:StartupHookSupport=false',
        '-p:DebugType=embedded', "-p:Version=$Version", "-p:VersionPrefix=$prefix", "-p:SourceRevisionId=$sourceCommit",
        '-nodeReuse:false')
    Invoke-Checked dotnet @('publish', (Join-Path $root 'src\FileCat.Terminal.WindowsHost\FileCat.Terminal.WindowsHost.csproj'),
        '-c', 'Release', '-r', $Rid, '--self-contained', 'true', '-p:PublishReadyToRun=true', '-p:FileCatTestLanguages=false',
        '-p:StartupHookSupport=false', '-p:DebugType=embedded', "-p:Version=$Version", "-p:VersionPrefix=$prefix",
        "-p:SourceRevisionId=$sourceCommit", '-nodeReuse:false', '-o', $pub)
    if (-not (Test-Path -LiteralPath (Join-Path $pub 'filecat-tui.exe')) -or (Test-Path -LiteralPath (Join-Path $pub 'FileCat.exe'))) {
        throw 'The filecat-tui.exe apphost was not published.'
    }
    if ((Get-PeSubsystem (Join-Path $pub 'filecat-tui.exe')) -ne 3) {
        throw 'The terminal apphost must have the Windows console subsystem (3).'
    }
    # Publish the same managed entry with a WinExe apphost for the restricted archive worker. A console apphost can fail
    # during Windows loader initialization when the confined token has no console logon SID. Only the second apphost is
    # copied: both roles bind the same FileCat.dll, deps and self-contained runtime in the final payload.
    $workerPub = Join-Path $out "worker-publish\$Rid-terminal"
    if (-not [IO.Path]::GetFullPath($workerPub).StartsWith([IO.Path]::GetFullPath($out).TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The archive worker publish path left the terminal artifact directory.'
    }
    if (Test-Path -LiteralPath $workerPub) { Remove-Item -LiteralPath $workerPub -Recurse -Force }
    # The two apphosts share the project's normal obj path. Force the second compilation so an incremental publish cannot
    # reuse the console apphost emitted by the first compilation.
    Invoke-Checked dotnet @('build', (Join-Path $root 'src\FileCat.Terminal.WindowsHost\FileCat.Terminal.WindowsHost.csproj'),
        '-t:Rebuild', '-c', 'Release', '-r', $Rid, '--self-contained', 'true', '-p:FileCatTestLanguages=false', '-p:StartupHookSupport=false',
        '-p:DebugType=embedded', '-p:FileCatWindowlessArchiveWorker=true', "-p:Version=$Version", "-p:VersionPrefix=$prefix",
        "-p:SourceRevisionId=$sourceCommit", '-nodeReuse:false')
    Invoke-Checked dotnet @('publish', (Join-Path $root 'src\FileCat.Terminal.WindowsHost\FileCat.Terminal.WindowsHost.csproj'),
        '-c', 'Release', '-r', $Rid, '--self-contained', 'true', '-p:PublishReadyToRun=true', '-p:FileCatTestLanguages=false',
        '-p:StartupHookSupport=false', '-p:DebugType=embedded', '-p:FileCatWindowlessArchiveWorker=true', "-p:Version=$Version",
        "-p:VersionPrefix=$prefix", "-p:SourceRevisionId=$sourceCommit", '-nodeReuse:false', '-o', $workerPub)
    $workerImage = Join-Path $workerPub 'filecat-tui.exe'
    if (-not (Test-Path -LiteralPath $workerImage)) { throw 'The windowless archive worker apphost was not published.' }
    if ((Get-PeSubsystem $workerImage) -ne 2) {
        throw 'The archive worker apphost must have the Windows GUI subsystem (2).'
    }
    Copy-Item -LiteralPath $workerImage -Destination (Join-Path $pub 'filecat-archive-worker.exe')
    Remove-Item -LiteralPath $workerPub -Recurse -Force
    # The localization tool, which the build above made.
    $tool = Join-Path $root 'eng\localization\tool\bin\Release\net10.0\filecat-l10n.dll'
    # A native console launcher cleans .NET runtime settings before an administrator token starts the managed apphost.
    $launcherFolder = Join-Path $root 'src\FileCat.Terminal.WindowsHost\Windows'
    $launcherIntermediate = Join-Path $out "terminal-admin-launcher\$Rid"
    Invoke-Checked powershell.exe @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File',
        (Join-Path $root 'eng\Build-PrivilegedBootstrap.ps1'), '-Component', 'TerminalAdministratorLauncher',
        '-ProjectDirectory', $launcherFolder, '-OutputFile', (Join-Path $pub 'filecat-tui-admin.exe'),
        '-IntermediateDirectory', $launcherIntermediate, '-Runtime', $Rid, '-Version', $Version,
        '-SourceRevisionId', $sourceCommit, '-TextTool', $tool)
    # Allows the confined archive worker to read only this owned portable runtime. Unlike FileCat.portable, this marker
    # does not move the terminal's shared account state beside the executable.
    New-Item -ItemType File -Path (Join-Path $pub 'FileCat.terminal-worker') -Force | Out-Null
    # The notice snapshot must match the lock and the archives restored for this build before its texts are copied.
    Invoke-Checked python @((Join-Path $root 'eng\TerminalNotices\make-terminal-notice-snapshot.py'), '--host', 'windows', '--check')
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination (Join-Path $pub 'LICENSE')
    Copy-Item -LiteralPath (Join-Path $root 'eng\TerminalNotices\THIRD-PARTY-NOTICES-windows.md') -Destination (Join-Path $pub 'THIRD-PARTY-NOTICES.md')
    Invoke-Checked dotnet @('run', '--project', (Join-Path $root 'eng\DependencyNotices'), '-c', 'Release', '--',
        (Join-Path $root 'licenses\terminal-windows-dependencies'), (Join-Path $root 'src\FileCat.Terminal.WindowsHost\packages.lock.json'),
        $pub, (Join-Path $pub 'licenses\dependencies'))
    # FileCat.Core.dll holds plural rules compiled from Unicode CLDR data: the data's license ships with it.
    $cldr = Join-Path $pub 'licenses\cldr'
    New-Item -ItemType Directory -Force -Path $cldr | Out-Null
    Copy-Item -LiteralPath (Join-Path $root 'licenses\cldr\LICENSE'), (Join-Path $root 'licenses\cldr\README.md') -Destination $cldr
    # The archive readers FileCat builds from source ship their texts, verified as the Linux packages verify them.
    if (Test-Path -LiteralPath (Join-Path $pub 'FileCat.Archives.Rar15.dll')) {
        $xad = Join-Path $pub 'licenses\xadmaster'
        New-Item -ItemType Directory -Force -Path $xad, (Join-Path $pub 'licenses\rardecode') | Out-Null
        Copy-Item -LiteralPath (Join-Path $root 'licenses\xadmaster\LICENSE'), (Join-Path $root 'licenses\xadmaster\README.md') -Destination $xad
        if ((Get-Sha256 (Join-Path $xad 'LICENSE')) -ne '9b872a8a070b8ad329c4bd380fb1bf0000f564c75023ec8e1e6803f15364b9e9') {
            throw "licenses\xadmaster\LICENSE differs from XADMaster's LGPL text."
        }
        Copy-Item -LiteralPath (Join-Path $root 'licenses\rardecode\LICENSE') -Destination (Join-Path $pub 'licenses\rardecode\LICENSE')
    }
    if (Test-Path -LiteralPath (Join-Path $pub 'FileCat.SharpCompress.dll')) {
        $sharp = Join-Path $pub 'licenses\sharpcompress'
        Copy-Item -LiteralPath (Join-Path $root 'licenses\sharpcompress') -Destination (Join-Path $pub 'licenses') -Recurse -Force
        if ((Get-Sha256 (Join-Path $sharp 'SHA256SUMS')) -ne 'b036603dac3e8d14a520defdb0545da9db8f384808f97cfbdf877e70cb05807c') {
            throw 'licenses\sharpcompress differs from its pinned notice set.'
        }
        $listed = @{}
        foreach ($line in Get-Content -LiteralPath (Join-Path $sharp 'SHA256SUMS')) {
            $hash, $name = $line.Substring(0, 64), $line.Substring(66)
            $listed[$name] = $hash
            if ((Get-Sha256 (Join-Path $sharp $name)) -ne $hash) { throw "licenses\sharpcompress\$name differs from its pinned notice set." }
        }
        $present = Get-ChildItem -LiteralPath $sharp -Recurse -File | Where-Object Name -ne 'SHA256SUMS' |
            ForEach-Object { [IO.Path]::GetRelativePath($sharp, $_.FullName).Replace('\', '/') }
        if (@($present | Where-Object { -not $listed.ContainsKey($_) }).Count -ne 0 -or $present.Count -ne $listed.Count) {
            throw 'licenses\sharpcompress differs from its pinned notice set.'
        }
    }
    # Every language that people can choose is in the payload, and no test language.
    Invoke-Checked dotnet @($tool, 'payload', $pub, '--root', $root)
    Invoke-Checked dotnet @($tool, 'setup', '--product', 'terminal', '--out', $setupText, '--root', $root)
}
# The signed or unsigned payload names its version and source before it is packed: it runs where the host can start it.
# An x64 host cannot start the ARM64 executable (the signing run builds both on x64), so there its machine type and the
# version resource the SDK copies into the apphost are checked; the ARM64 runner and the qualification start it.
$exe = Join-Path $pub 'filecat-tui.exe'
$machine = Get-PeMachine $exe
$expectedMachine = if ($Rid -eq 'win-arm64') { 0xAA64 } else { 0x8664 }
if ($machine -ne $expectedMachine) { throw ('filecat-tui.exe is built for PE machine 0x{0:X4}, not {1}.' -f $machine, $Rid) }
$worker = Join-Path $pub 'filecat-archive-worker.exe'
if ((Get-PeMachine $worker) -ne $expectedMachine -or (Get-PeSubsystem $worker) -ne 2) { throw 'Unexpected terminal archive worker image.' }
$admin = Join-Path $pub 'filecat-tui-admin.exe'
if ((Get-PeMachine $admin) -ne $expectedMachine -or (Get-PeSubsystem $admin) -ne 3) { throw 'Unexpected native terminal administrator launcher.' }
$hostArchitecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture
if ($Rid -eq 'win-x64' -or $hostArchitecture -eq [Runtime.InteropServices.Architecture]::Arm64) {
    $publishedVersion = (& $exe --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or -not $publishedVersion.Contains("$Version+$sourceCommit", [StringComparison]::Ordinal)) {
        throw "The payload's executable does not identify $Version and its source commit: $publishedVersion"
    }
} else {
    $resourceVersion = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
    if ($resourceVersion -cne "$Version+$sourceCommit") {
        throw "The payload's executable resource does not identify $Version and its source commit: $resourceVersion"
    }
    Write-Output "This $hostArchitecture host cannot start the $Rid executable; its version resource names $resourceVersion."
}
if ($PayloadOnly) {
    Write-Output "Payload: $pub, $setupText"
    return
}

# The archive: one top folder, as the Linux server tarball.
$stage = Join-Path $out "terminal-zip-$Rid"
$top = "filecat-tui-$Version"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path (Join-Path $stage $top) | Out-Null
Copy-Item -Path (Join-Path $pub '*') -Destination (Join-Path $stage $top) -Recurse
# Elevation is available only through the per-machine Setup. A portable copy cannot claim that protected path.
Remove-Item -LiteralPath (Join-Path (Join-Path $stage $top) 'filecat-tui-admin.exe')
$signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $pub 'filecat-tui.exe')
$signedLine = if ($signature.SignerCertificate) { 'Its executables and libraries carry an Authenticode signature.' } else { 'This archive is not signed.' }
$readme = @"
FileCat terminal frontend $Version ($Rid), self-contained, for the Windows console.

Run it in Windows Terminal or another console with virtual-terminal support:
    filecat-tui.exe --left DIR --right DIR
F1 lists every key; F10 quits.

Read-only administrator inspection is available from the separate per-machine FileCat Terminal Setup through its
Start Menu entry or installed filecat-tui-admin.exe. The portable ZIP has no elevation entry. Direct administrator
starts of filecat-tui.exe are refused. Elevated inspection cannot change files, launch a program, use a worker or
load saved profiles.

filecat-tui refuses to start without an interactive console or virtual-terminal support, while a FileCat
scan holds the machine launch guard, or when it finds another FileCat process that does not take the guard (an
older FileCat, for example). It keeps its state with the FileCat desktop app's, under %LOCALAPPDATA%\FileCat.
$signedLine
FileCat.terminal-worker permits the paired windowless archive worker to read this portable runtime; account state remains shared.
Licenses: LICENSE, THIRD-PARTY-NOTICES.md and licenses\.
"@
[IO.File]::WriteAllText((Join-Path $stage "$top\README.txt"), $readme.Replace("`r`n", "`n").Replace("`n", "`r`n"), [Text.UTF8Encoding]::new($false))
$zip = Join-Path $out "filecat-tui-$Version-$Rid.zip"
$sbom = Join-Path $out "sbom-$Version-$Rid-terminal-zip.spdx.json"
Remove-Item -LiteralPath $zip, $sbom -ErrorAction SilentlyContinue
Invoke-Checked dotnet @('run', '--project', (Join-Path $root 'eng\ArtifactSbom'), '-c', 'Release', '--',
    (Join-Path $stage $top), (Join-Path $root 'licenses\terminal-windows-dependencies\index.json'), $Version, $Rid, 'terminal-zip',
    $sourceIdentity, $createdUtc, $sbom)
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
Remove-Item -LiteralPath $stage -Recurse -Force
$sums = Join-Path $out "SHA256SUMS-terminal-$Version-$Rid"
$assets = @($zip, $sbom)
if ($SetupPayloadSbom) {
    $innoVersion = (Get-Content -LiteralPath (Join-Path $root 'eng/toolchains/inno-setup.json') -Raw | ConvertFrom-Json).Version
    $setupSbom = Join-Path $out "sbom-$Version-$Rid-terminal-setup-payload.spdx.json"
    $extra = "licenses/InnoSetup-$innoVersion.txt=$(Join-Path $root "eng/installer/licenses/InnoSetup-$innoVersion.txt")"
    Invoke-Checked dotnet @('run', '--project', (Join-Path $root 'eng\ArtifactSbom'), '-c', 'Release', '--',
        $pub, (Join-Path $root 'licenses\terminal-windows-dependencies\index.json'), $Version, $Rid, 'terminal-setup-payload',
        $sourceIdentity, $createdUtc, $setupSbom, $extra)
    $assets += $setupSbom
}
$lines = foreach ($file in $assets) { "$(Get-Sha256 $file)  $([IO.Path]::GetFileName($file))" }
[IO.File]::WriteAllText($sums, ($lines -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
Write-Output 'Done:'
Get-Item -LiteralPath ($assets + $sums) | Select-Object Name, Length
