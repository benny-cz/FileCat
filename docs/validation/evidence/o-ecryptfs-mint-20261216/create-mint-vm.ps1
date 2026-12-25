$ErrorActionPreference = 'Stop'

$qaRoot = 'E:\FileCat\.tmp\worktrees\post-1-1-implementation\.tmp\post-1-1-tests\mint-o-qa-20261216'
$vmName = 'FileCat-Mint-Ecryptfs-QA-20261216'
$vmPath = Join-Path $qaRoot 'vm'
$vhdPath = Join-Path $vmPath 'mint.vhdx'
$isoPath = Join-Path $qaRoot 'filecat-mint-ecryptfs-qa.iso'
$expectedIso = 'a01cdc7596ecd8683a0c1f416df800bef97b39621dcc878b0c277285cafa4594'

if (Get-VM -Name $vmName -ErrorAction SilentlyContinue) { throw 'Mint QA VM already exists' }
if ((Get-FileHash -LiteralPath $isoPath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $expectedIso) {
    throw 'Mint QA ISO hash changed'
}
if (Test-Path -LiteralPath $vhdPath) { throw 'Mint QA disk already exists' }
New-Item -ItemType Directory -Path $vmPath -Force | Out-Null

New-VM -Name $vmName -Generation 2 -MemoryStartupBytes 3GB `
    -NewVHDPath $vhdPath -NewVHDSizeBytes 32GB `
    -SwitchName 'Default Switch' -Path $vmPath | Out-Null
Set-VMProcessor -VMName $vmName -Count 2
Set-VMMemory -VMName $vmName -DynamicMemoryEnabled $true `
    -StartupBytes 3GB -MinimumBytes 2GB -MaximumBytes 4GB
Set-VMFirmware -VMName $vmName -EnableSecureBoot Off
Add-VMDvdDrive -VMName $vmName -Path $isoPath | Out-Null
$dvd = Get-VMDvdDrive -VMName $vmName
Set-VMFirmware -VMName $vmName -FirstBootDevice $dvd
Start-VM -Name $vmName | Out-Null

$vm = Get-VM -Name $vmName
[pscustomobject]@{
    Utc = (Get-Date).ToUniversalTime().ToString('o')
    Name = $vm.Name
    Id = $vm.Id
    State = [string]$vm.State
    Generation = $vm.Generation
    VhdPath = $vhdPath
    VhdMaximumBytes = 32GB
    IsoPath = $isoPath
    IsoSha256 = $expectedIso
    StartupMemoryBytes = 3GB
    CpuCount = 2
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $qaRoot 'vm-created.json') -Encoding utf8
