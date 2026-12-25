param(
    # The folder of a framework-dependent build of FileCat.Core.Tests (its .exe and every assembly beside it).
    [Parameter(Mandatory=$true)][string] $TestBuild,
    # A .NET runtime folder (dotnet.exe, host, shared) with the Microsoft.NETCore.App version the build needs.
    [Parameter(Mandatory=$true)][string] $Runtime,
    # A folder that does not exist yet, or is empty: the sandbox definition and the results.
    [Parameter(Mandatory=$true)][string] $Results
)

# The FAT sandbox: a disposable Windows Sandbox that makes a FAT32 and an exFAT virtual disk, which needs an
# administrator (this computer's own disks are not touched), records what each volume keeps (the file identity FileCat
# takes and the change token) and runs CabFatVolumeTests on each, as CI does on its FAT32 virtual disk. The sandbox
# closes nothing by itself: close its window once output\bootstrap-status.json exists, and close any earlier sandbox
# before starting this one (a second session attaches to the running sandbox and its definition is not applied).
$ErrorActionPreference = 'Stop'
if (-not (Test-Path -LiteralPath (Join-Path $TestBuild 'FileCat.Core.Tests.exe'))) { throw 'The test build has no FileCat.Core.Tests.exe.' }
if (-not (Test-Path -LiteralPath (Join-Path $Runtime 'dotnet.exe'))) { throw 'The runtime folder has no dotnet.exe.' }
if (Get-Process | Where-Object { $_.ProcessName -match 'vmmemWindowsSandbox|WindowsSandboxRemoteSession' }) {
    throw 'A Windows Sandbox is running: close it first.'
}
$root = [IO.Path]::GetFullPath($Results)
if ((Test-Path -LiteralPath $root) -and (Get-ChildItem -LiteralPath $root -Force | Select-Object -First 1)) {
    throw 'The results folder is not empty.'
}
$output = Join-Path $root 'output'
New-Item -ItemType Directory -Force -Path $output | Out-Null
# The CAB text oracle of the tests reads UI_TEXT.md and the message catalogs from the checkout it finds above the build (FileCat.slnx).
$repository = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..\..')).Path
$checkout = Join-Path $root 'checkout'
New-Item -ItemType Directory -Force -Path (Join-Path $checkout 'docs\design\cab') | Out-Null
Copy-Item -LiteralPath (Join-Path $repository 'FileCat.slnx') -Destination $checkout
Copy-Item -LiteralPath (Join-Path $repository 'docs\design\cab\UI_TEXT.md') -Destination (Join-Path $checkout 'docs\design\cab')
foreach ($catalogs in Get-ChildItem -Path (Join-Path $repository 'src\*\Messages') -Directory) {
    $folder = Join-Path $checkout "src\$($catalogs.Parent.Name)\Messages"
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    Copy-Item -Path (Join-Path $catalogs.FullName '*.messages.json') -Destination $folder
}

function Get-Mapping([string] $hostFolder, [string] $sandboxFolder, [bool] $readOnly) {
    $escaped = [Security.SecurityElement]::Escape([IO.Path]::GetFullPath($hostFolder))
    "    <MappedFolder><HostFolder>$escaped</HostFolder><SandboxFolder>$sandboxFolder</SandboxFolder><ReadOnly>$($readOnly.ToString().ToLowerInvariant())</ReadOnly></MappedFolder>"
}

$definition = @(
    '<Configuration>'
    '  <Networking>Disable</Networking>'
    '  <vGPU>Disable</vGPU>'
    '  <MemoryInMB>4096</MemoryInMB>'
    '  <MappedFolders>'
    (Get-Mapping $PSScriptRoot 'C:\FatScripts' $true)
    (Get-Mapping $TestBuild 'C:\FatBuild' $true)
    (Get-Mapping $Runtime 'C:\FatRuntime' $true)
    (Get-Mapping $checkout 'C:\FatCheckout' $true)
    (Get-Mapping $output 'C:\FatResults' $false)
    '  </MappedFolders>'
    '  <LogonCommand>'
    '    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\FatScripts\bootstrap.ps1</Command>'
    '  </LogonCommand>'
    '</Configuration>'
) -join "`r`n"
$sandbox = Join-Path $root 'fat-sandbox.wsb'
Set-Content -LiteralPath $sandbox -Value $definition -Encoding UTF8
# The run's stamp: the build's commit and state as recorded when it was built, and its assemblies now (R-02).
& (Join-Path $PSScriptRoot '..\Write-LaneStamp.ps1') -Build $TestBuild -Mode Run -Output (Join-Path $root 'run-stamp.json') -Launcher
Start-Process -FilePath "$env:WINDIR\System32\WindowsSandbox.exe" -ArgumentList "`"$sandbox`""
"Started. The run is over when $output\bootstrap-status.json exists."
