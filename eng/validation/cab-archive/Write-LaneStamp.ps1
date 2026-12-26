param(
    # Build: the project to build (for example tests\FileCat.Core.Tests\FileCat.Core.Tests.csproj); its Release output
    # folder gets build-stamp.json. Run: the build output folder (or a copy of it) whose stamp the run records.
    [Parameter(Mandatory = $true)][ValidateSet('Build', 'Run')][string] $Mode,
    [string] $Project,
    [string] $Build,
    # Run: the stamp file to write.
    [string] $Output,
    # Run: the run itself is elsewhere (a Windows Sandbox): the Windows build recorded is the launching host's, and the
    # run's own build is in its os.txt.
    [switch] $Launcher
)

# The stamps that bind a lane's results to a source (R-02 of the focused verification of the guard, F-1 and F-2 of its
# follow-up). Build: this script builds the project itself, between two checks that the checkout is clean (tracked and
# untracked files under src, tests and eng, and the root build files), and then requires every FileCat assembly to carry
# HEAD's commit in its informational version, as the SDK writes it: so a build made before a commit, or from files that
# are not committed, is never stamped as that commit's. Run: that build stamp, the assemblies' hashes now and whether
# they still match it, and the Windows build with its revision.
$ErrorActionPreference = 'Stop'

function Get-Assemblies([string] $path) {
    Get-ChildItem -LiteralPath $path -File | Where-Object { $_.Name -like 'FileCat*.dll' -or $_.Name -like 'FileCat*.exe' } |
        Sort-Object Name
}

function Get-AssemblyHashes([string] $path) {
    $hashes = [ordered]@{}
    foreach ($file in Get-Assemblies $path) { $hashes[$file.Name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
    $hashes
}

# The commit each FileCat .dll carries ("<version>+<commit>"); executables are hosts without one.
function Get-EmbeddedCommits([string] $path) {
    $commits = [ordered]@{}
    foreach ($file in Get-Assemblies $path | Where-Object { $_.Extension -eq '.dll' }) {
        $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName).ProductVersion
        $commits[$file.Name] = if ($version -match '\+([0-9a-f]{40})$') { $Matches[1] } else { $null }
    }
    $commits
}

function Get-Unclean([string] $repo) {
    @(& git -C $repo status --porcelain --untracked-files=all -- src tests eng lang Directory.Build.props Directory.Build.targets `
        Directory.Packages.props global.json NuGet.config '*.sln' '*.slnx')
}

if ($Mode -eq 'Build') {
    if (-not $Project) { throw 'Build needs -Project.' }
    $projectPath = [IO.Path]::GetFullPath($Project)
    $repo = (& git -C (Split-Path -Parent $projectPath) rev-parse --show-toplevel).Trim()
    $commit = (& git -C $repo rev-parse HEAD).Trim()
    $before = Get-Unclean $repo
    & dotnet build $projectPath -c Release -nodeReuse:false -p:NuGetAudit=false -v:q -nologo
    if ($LASTEXITCODE -ne 0) { throw "The build failed: $LASTEXITCODE" }
    $after = Get-Unclean $repo
    if ((& git -C $repo rev-parse HEAD).Trim() -ne $commit) { throw 'HEAD moved during the build.' }
    $folder = Join-Path (Split-Path -Parent $projectPath) 'bin\Release\net10.0'
    $embedded = Get-EmbeddedCommits $folder
    if ($embedded.Count -eq 0) { throw "No FileCat assembly in $folder." }
    $foreign = @($embedded.Keys | Where-Object { $embedded[$_] -ne $commit })
    $clean = $before.Count -eq 0 -and $after.Count -eq 0 -and $foreign.Count -eq 0
    $stamp = [ordered]@{
        schema = 'filecat-cab-build-stamp/2'
        commit = $commit
        tree = (& git -C $repo rev-parse 'HEAD^{tree}').Trim()
        clean = $clean
        uncleanBefore = $before
        uncleanAfter = $after
        assembliesWithAnotherCommit = $foreign
        stampedUtc = (Get-Date).ToUniversalTime().ToString('o')
        assemblies = Get-AssemblyHashes $folder
    }
    $stamp | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $folder 'build-stamp.json') -Encoding UTF8
    "build stamp: $commit clean=$clean$(if ($foreign) { " foreign=$($foreign -join ',')" })"
    if (-not $clean) { throw 'The build is not a clean build of HEAD: it is stamped so, and no lane may cite it as the commit.' }
    return
}

if (-not $Build -or -not $Output) { throw 'Run needs -Build and -Output.' }
$folder = [IO.Path]::GetFullPath($Build)
$buildStampPath = Join-Path $folder 'build-stamp.json'
$buildStamp = if (Test-Path -LiteralPath $buildStampPath) { Get-Content -LiteralPath $buildStampPath -Raw | ConvertFrom-Json } else { $null }
$now = Get-AssemblyHashes $folder
$embedded = Get-EmbeddedCommits $folder
$hashesMatch = $false
if ($buildStamp) {
    $recorded = @{}
    $buildStamp.assemblies.PSObject.Properties | ForEach-Object { $recorded[$_.Name] = $_.Value }
    $hashesMatch = ($recorded.Count -eq $now.Count) -and -not @($now.Keys | Where-Object { $recorded[$_] -ne $now[$_] }) -and
        -not @($embedded.Keys | Where-Object { $embedded[$_] -ne $buildStamp.commit })
}
$version = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
$windows = "$($version.CurrentBuild).$($version.UBR)"
$stamp = [ordered]@{
    schema = 'filecat-cab-run-stamp/2'
    build = $buildStamp
    assembliesNow = $now
    assembliesMatchBuildStamp = $hashesMatch
    architecture = $env:PROCESSOR_ARCHITECTURE
    startedUtc = (Get-Date).ToUniversalTime().ToString('o')
}
if ($Launcher) {
    $stamp['launchingHostWindows'] = $windows
    $stamp['runWindows'] = 'see the run output''s os.txt'
}
else {
    $stamp['windows'] = $windows
    $stamp['windowsDisplayVersion'] = $version.DisplayVersion
}
$stamp | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $Output -Encoding UTF8
"run stamp: build $(if ($buildStamp) { "$($buildStamp.commit) clean=$($buildStamp.clean)" } else { 'unstamped' }) match=$hashesMatch $(if ($Launcher) { "launcher=$windows" } else { "windows=$windows" })"
