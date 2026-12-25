param(
    # The folder of a framework-dependent build of FileCat.Platform.Windows.Tests (its .exe and every assembly beside it).
    [Parameter(Mandatory=$true)][string] $TestBuild,
    # A .NET runtime folder (dotnet.exe, host, shared) with the Microsoft.NETCore.App version the build needs.
    [Parameter(Mandatory=$true)][string] $Runtime,
    # A folder that does not exist yet, or is empty: the run's inputs, the sandbox definition and the results.
    [Parameter(Mandatory=$true)][string] $Results,
    [ValidateSet('Disable', 'Default')][string] $Networking = 'Disable',
    # For the program experiment (the guard review's question 2): signed programs to check instead of the cabinet stages,
    # and root certificates to install one at a time for further passes over them.
    [string] $Programs,
    [string] $ProgramRoots,
    # For the program experiment: certificates for the user's and the machine's CA stores, with every program root
    # installed, in a stage of their own (V2-01 of the guard verification record: a cross-certificate outside the bags).
    [string] $ProgramCAs
)

# The trust sandbox (CABS Q-6): a disposable Windows Sandbox in which test certificates that no root program lists are put
# into the machine's and a standard user's stores, stage by stage, and the root guard's answer for each fixture is
# compared with Windows' own. Every certificate is a fixture's; nothing touches this computer's stores. The sandbox closes
# nothing by itself: close its window once output\bootstrap-status.json exists.
$ErrorActionPreference = 'Stop'
$exe = Join-Path $TestBuild 'FileCat.Platform.Windows.Tests.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw 'The test build has no FileCat.Platform.Windows.Tests.exe.' }
if (-not (Test-Path -LiteralPath (Join-Path $Runtime 'dotnet.exe'))) { throw 'The runtime folder has no dotnet.exe.' }
$root = [IO.Path]::GetFullPath($Results)
if ((Test-Path -LiteralPath $root) -and (Get-ChildItem -LiteralPath $root -Force | Select-Object -First 1)) {
    throw 'The results folder is not empty.'
}
$inputs = Join-Path $root 'input'
$output = Join-Path $root 'output'
New-Item -ItemType Directory -Force -Path $inputs, $output | Out-Null

# The fixtures and their certificates come from one process of the build under test, so that they match.
$env:FILECAT_CAB_TRUST_SANDBOX_INPUT = $inputs
try {
    $runner = Join-Path $root 'inputs-runner.txt'
    & $exe -method 'FileCat.Platform.Windows.Tests.CabinetTrustTests.The_trust_sandbox_writes_its_inputs' *> $runner
}
finally { Remove-Item Env:FILECAT_CAB_TRUST_SANDBOX_INPUT }
if (-not (Test-Path -LiteralPath (Join-Path $inputs 'signer.cer'))) { throw 'The build did not write the inputs.' }
if ($Programs) { Copy-Item -LiteralPath $Programs -Destination (Join-Path $inputs 'programs') -Recurse }
if ($ProgramRoots) { Copy-Item -LiteralPath $ProgramRoots -Destination (Join-Path $inputs 'program-roots') -Recurse }
if ($ProgramCAs) { Copy-Item -LiteralPath $ProgramCAs -Destination (Join-Path $inputs 'program-cas') -Recurse }

function Get-Mapping([string] $hostFolder, [string] $sandboxFolder, [bool] $readOnly) {
    $escaped = [Security.SecurityElement]::Escape([IO.Path]::GetFullPath($hostFolder))
    "    <MappedFolder><HostFolder>$escaped</HostFolder><SandboxFolder>$sandboxFolder</SandboxFolder><ReadOnly>$($readOnly.ToString().ToLowerInvariant())</ReadOnly></MappedFolder>"
}

$definition = @(
    '<Configuration>'
    "  <Networking>$Networking</Networking>"
    '  <vGPU>Disable</vGPU>'
    '  <MemoryInMB>4096</MemoryInMB>'
    '  <MappedFolders>'
    (Get-Mapping $PSScriptRoot 'C:\TrustScripts' $true)
    (Get-Mapping $TestBuild 'C:\TrustBuild' $true)
    (Get-Mapping $Runtime 'C:\TrustRuntime' $true)
    (Get-Mapping $inputs 'C:\TrustInput' $true)
    (Get-Mapping $output 'C:\TrustResults' $false)
    '  </MappedFolders>'
    '  <LogonCommand>'
    '    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\TrustScripts\bootstrap.ps1</Command>'
    '  </LogonCommand>'
    '</Configuration>'
) -join "`r`n"
$sandbox = Join-Path $root 'trust-sandbox.wsb'
Set-Content -LiteralPath $sandbox -Value $definition -Encoding UTF8
# The run's stamp: the build's commit and state as recorded when it was built, and its assemblies now (R-02 of the focused
# verification of the guard).
& (Join-Path $PSScriptRoot '..\Write-LaneStamp.ps1') -Build $TestBuild -Mode Run -Output (Join-Path $root 'run-stamp.json') -Launcher
Start-Process -FilePath "$env:WINDIR\System32\WindowsSandbox.exe" -ArgumentList "`"$sandbox`""
"Started. The run is over when $(Join-Path $output 'bootstrap-status.json') exists."
