$ErrorActionPreference = 'Stop'
# Runs at logon in the FAT sandbox (Start-FatSandbox.ps1), as the sandbox's administrator: makes a FAT32 and an exFAT
# virtual disk, records what each volume keeps, and runs CabFatVolumeTests on each (FILECAT_TEST_FAT_DRIVE).
$results = 'C:\FatResults'
$log = Join-Path $results 'bootstrap.log'
$status = 'FAIL'
$stage = 'boot'

function Write-Log([string] $message) {
    Add-Content -LiteralPath $log -Value ('{0:o} {1}' -f (Get-Date).ToUniversalTime(), $message) -Encoding UTF8
}

try {
    Write-Log 'started'
    [Environment]::OSVersion.VersionString | Set-Content -LiteralPath (Join-Path $results 'os.txt') -Encoding UTF8
    # The Windows build with its revision (R-02 of the focused verification of the guard).
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' | Select-Object CurrentBuild, UBR, DisplayVersion |
        Out-String | Add-Content -LiteralPath (Join-Path $results 'os.txt') -Encoding UTF8
    $stage = 'copy'
    foreach ($copy in @(('C:\FatRuntime', 'C:\Program Files\dotnet'), ('C:\FatBuild', 'C:\Fat\build'), ('C:\FatCheckout', 'C:\Fat'))) {
        & "$env:WINDIR\System32\robocopy.exe" $copy[0] $copy[1] /E /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "copy of $($copy[0]) failed: $LASTEXITCODE" }
    }
    New-Item -ItemType Directory -Force -Path 'C:\Fat\temp' | Out-Null
    $volumes = @(@{ Letter = 'F'; FileSystem = 'fat32' }, @{ Letter = 'X'; FileSystem = 'exfat' })
    foreach ($volume in $volumes) {
        $stage = "disk-$($volume.FileSystem)"
        $file = "C:\Fat\$($volume.FileSystem).vhdx"
        $script = "C:\Fat\diskpart-$($volume.FileSystem).txt"
        @("create vdisk file=$file maximum=2048 type=expandable", "select vdisk file=$file", 'attach vdisk',
          'create partition primary', "format fs=$($volume.FileSystem) quick label=FILECAT", "assign letter=$($volume.Letter)") |
            Set-Content -LiteralPath $script -Encoding ASCII
        & "$env:WINDIR\System32\diskpart.exe" /s $script *> (Join-Path $results "diskpart-$($volume.FileSystem).txt")
        if ($LASTEXITCODE -ne 0) { throw "diskpart for $($volume.FileSystem) exited with $LASTEXITCODE" }
        # The new volume can take a moment to appear; its format comes from the file system itself.
        $deadline = (Get-Date).AddSeconds(60)
        while (-not (Test-Path "$($volume.Letter):\") -and (Get-Date) -lt $deadline) { Start-Sleep -Seconds 1 }
        $format = [IO.DriveInfo]::new("$($volume.Letter):\").DriveFormat
        Write-Log "made $($volume.Letter): $format"
        & "$env:WINDIR\System32\fsutil.exe" fsinfo volumeinfo "$($volume.Letter):" *> (Join-Path $results "volumeinfo-$($volume.FileSystem).txt")
    }
    $failed = @()
    foreach ($volume in $volumes) {
        $stage = "tests-$($volume.FileSystem)"
        $env:TEMP = 'C:\Fat\temp'
        $env:TMP = 'C:\Fat\temp'
        $env:FILECAT_TEST_FAT_DRIVE = "$($volume.Letter):\"
        $runner = Join-Path $results "tests-$($volume.FileSystem).txt"
        & 'C:\Fat\build\FileCat.Core.Tests.exe' -class 'FileCat.Core.Tests.CabFatVolumeTests' -showLiveOutput *> $runner
        $exit = $LASTEXITCODE
        "exit $exit" | Add-Content -LiteralPath $runner
        Write-Log "tests on $($volume.FileSystem) exit=$exit"
        if ($exit -ne 0) { $failed += "$($volume.FileSystem) exited with $exit" }
    }
    # The run passes only when every volume's test run does (V2-03 of the guard verification record).
    $stage = 'tests'
    if ($failed) { throw "CabFatVolumeTests failed: $($failed -join '; ')" }
    $status = 'PASS'
}
catch {
    $_ | Out-String | Set-Content -LiteralPath (Join-Path $results 'bootstrap-error.txt') -Encoding UTF8
}
finally {
    @{ Status = $status; Stage = $stage; CompletedUtc = (Get-Date).ToUniversalTime().ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $results 'bootstrap-status.json') -Encoding UTF8
}
