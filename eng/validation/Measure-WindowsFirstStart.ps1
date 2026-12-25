<#
.SYNOPSIS
  Measures FileCat's first start on a Windows that has never run it, in a Hyper-V VM on fresh restores of one checkpoint.
.DESCRIPTION
  First-start plan (docs/design/FILECAT_WINDOWS_FIRST_START_PLAN.md), phase 1. For each run: restores the checkpoint, waits
  until the guest is quiet and online, copies the package in and checks its SHA-256 there, installs it (a Setup as an
  administrator; a portable ZIP extracted by the Windows shell as the user), and starts FileCat as the user at medium
  integrity. It records how long after that request the main window appears and how much of it passed before the process
  existed (Windows checks FileCat.exe itself then), FileCat's own startup timeline and its warnings about an unresponsive
  UI thread, and the processor time Microsoft Defender used; then it closes FileCat and measures warm starts.
  Writes results.json and one screenshot per run to -Out, and prints the median and the worst run against the plan's gate.

  Nothing is attached to the host, and no protection is turned off or weakened, in the guest either: what Microsoft
  Defender's scans cost is read from its own performance recording (-Trace Defender).

  The guest needs an account that is logged on (autologon) and an administrator; the host needs an elevated PowerShell 7.
.PARAMETER Package
  FileCat-<version>-win-x64-setup.exe, or FileCat-<version>-win-x64-portable.zip.
.PARAMETER Condition
  Default        the guest as it is
  ScannedFirst   the installed folder scanned on demand before the start
  LoadedFirst    every installed program file mapped once as Windows maps a program, 16 at a time, before the start
.PARAMETER RestartFirst
  Restarts the guest between the installation and the first start; its user must be signed in automatically.
.PARAMETER UpgradeFrom
  An older Setup, installed and started once before the measured one is installed over it.
.PARAMETER Trace
  Defender: records Defender's performance events during the first start and reports the time per file.
  Windows: records a WPR trace (GeneralProfile and FileIO). Both cost time, so a traced run does not count for the gate.
.OUTPUTS
  Exit code 0: measured. 1: a wrong parameter. 2: a run failed.
#>
#Requires -Version 7
#Requires -RunAsAdministrator
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$VMName,
    [Parameter(Mandatory)][string]$Checkpoint,
    [Parameter(Mandatory)][pscredential]$User,
    [Parameter(Mandatory)][pscredential]$Administrator,
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Out,
    [string]$Sha256,
    [int]$Runs = 3,
    [int]$WarmStarts = 1,
    [int]$WatchSeconds = 60,
    [ValidateSet('Default', 'ScannedFirst', 'LoadedFirst')][string]$Condition = 'Default',
    [switch]$RestartFirst,
    [string]$UpgradeFrom,
    [ValidateSet('None', 'Defender', 'Windows')][string]$Trace = 'None'
)

$ErrorActionPreference = 'Stop'
$guestFolder = 'C:\FileCatFirstStart'
$windowLimitSeconds = 180

function Stop-Measurement([int]$Code, [string]$Message) {
    [Console]::Error.WriteLine($Message)
    exit $Code
}

if (-not (Test-Path -LiteralPath $Package -PathType Leaf)) { Stop-Measurement 1 "There is no package $Package." }
$Package = (Resolve-Path -LiteralPath $Package).ProviderPath
$portable = [IO.Path]::GetExtension($Package) -eq '.zip'
if (-not $portable -and [IO.Path]::GetExtension($Package) -ne '.exe') { Stop-Measurement 1 '-Package is a Setup .exe or a portable .zip.' }
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $Package).Hash.ToLowerInvariant()
if ($Sha256 -and $Sha256.ToLowerInvariant() -ne $hash) { Stop-Measurement 1 "$Package has SHA-256 $hash, not $Sha256." }
if ($UpgradeFrom) {
    if ($portable) { Stop-Measurement 1 '-UpgradeFrom needs a Setup as -Package.' }
    if (-not (Test-Path -LiteralPath $UpgradeFrom -PathType Leaf)) { Stop-Measurement 1 "There is no older Setup $UpgradeFrom." }
    $UpgradeFrom = (Resolve-Path -LiteralPath $UpgradeFrom).ProviderPath
}
if ($Runs -lt 1) { Stop-Measurement 1 '-Runs needs at least one run.' }
$snapshots = @(Get-VMSnapshot -VMName $VMName -Name $Checkpoint -ErrorAction SilentlyContinue)
if ($snapshots.Count -ne 1) { Stop-Measurement 1 "The VM $VMName has $($snapshots.Count) checkpoints named $Checkpoint." }
$Out = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($Out)
New-Item -ItemType Directory -Force -Path $Out | Out-Null

function Invoke-Guest([scriptblock]$Script, [object[]]$With = @(), [pscredential]$As = $Administrator) {
    Invoke-Command -VMName $VMName -Credential $As -ScriptBlock $Script -ArgumentList $With
}

# A number or a line of text from the guest, without the properties PowerShell adds to what comes back from a session.
function Get-GuestNumber([scriptblock]$Script, [object[]]$With = @()) { [double]((Invoke-Guest $Script $With) | Select-Object -Last 1) }

# The program that runs in the user's desktop session: it starts FileCat as Explorer does, waits for its window and leaves it alone for
# the time watched. Only then does it ask UI Automation for the window's name, because that alone loads more into FileCat.
$watcher = @'
param([string]$Program, [string]$Result, [int]$Watch, [int]$Limit)
$ErrorActionPreference = 'Stop'
try {
    $start = New-Object Diagnostics.ProcessStartInfo $Program
    $start.UseShellExecute = $true
    $start.WorkingDirectory = Split-Path -Parent $Program
    $asked = [DateTime]::UtcNow
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    $created = ($process.StartTime.ToUniversalTime() - $asked).TotalMilliseconds
    $window = $null
    while (-not $process.HasExited -and $clock.Elapsed.TotalSeconds -lt $Limit) {
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { $window = $clock.Elapsed.TotalMilliseconds; break }
        Start-Sleep -Milliseconds 50
    }
    [IO.File]::WriteAllText($Result + '.window', [string]$window)
    if ($null -ne $window) { Start-Sleep -Seconds $Watch }
    $name = $null; $cpu = $null
    if (-not $process.HasExited) {
        $process.Refresh()
        $cpu = $process.TotalProcessorTime.TotalMilliseconds
        if ($null -ne $window) {
            Add-Type -AssemblyName UIAutomationClient
            $name = [Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle).Current.Name
        }
    }
    $value = [ordered]@{
        processId = $process.Id
        windowMs = if ($null -ne $window) { [Math]::Round($window) } else { $null }
        processMs = [Math]::Round($created)
        windowName = $name
        processorMs = if ($null -ne $cpu) { [Math]::Round($cpu) } else { $null }
        exited = $process.HasExited
        error = $null
    }
    if (-not $process.HasExited) {
        [void]$process.CloseMainWindow()
        $value.closed = $process.WaitForExit(20000)
    }
}
catch { $value = [ordered]@{ error = [string]$_ } }
[IO.File]::WriteAllText($Result + '.tmp', ($value | ConvertTo-Json))
[IO.File]::Move($Result + '.tmp', $Result)
'@

# Maps program files once each as the loader maps them, which is when an antivirus checks them; nothing in them runs. One
# line per file: when it began and how long it took, in ms, and its name.
$mapper = @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

public static class ProgramFileMapper
{
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileMappingW(SafeFileHandle file, IntPtr security, uint protect, uint high, uint low, string name);
    [DllImport("kernel32")]
    private static extern bool CloseHandle(IntPtr handle);

    public static string[] Run(string[] files, int threads)
    {
        var rows = new string[files.Length];
        int next = -1;
        var clock = Stopwatch.StartNew();
        var workers = new List<Thread>();
        for (int n = 0; n < threads; n++)
        {
            var worker = new Thread(() =>
            {
                int i;
                while ((i = Interlocked.Increment(ref next)) < files.Length)
                {
                    long from = clock.ElapsedMilliseconds;
                    string end = "ok";
                    using (var file = CreateFileW(files[i], 0xA0000000, 5, IntPtr.Zero, 3, 0, IntPtr.Zero))
                    {
                        IntPtr map = file.IsInvalid ? IntPtr.Zero : CreateFileMappingW(file, IntPtr.Zero, 0x01000020, 0, 0, null);
                        if (map == IntPtr.Zero) end = "error " + Marshal.GetLastWin32Error();
                        else CloseHandle(map);
                    }
                    rows[i] = from + " " + (clock.ElapsedMilliseconds - from) + " " + end + " " + Path.GetFileName(files[i]);
                }
            });
            workers.Add(worker);
            worker.Start();
        }
        foreach (var worker in workers) worker.Join();
        return rows;
    }
}
'@

# The Windows shell's own extraction, which passes a download's zone mark on to the files.
$extractor = @'
param([string]$Zip, [string]$Folder)
[void][IO.Directory]::CreateDirectory($Folder)
$shell = New-Object -ComObject Shell.Application
$shell.NameSpace($Folder).CopyHere($shell.NameSpace($Zip).Items(), 4 + 16 + 1024)
'@

# Starts a script in the user's desktop session and returns its task's name. With -Until, the same guest session then waits
# for one of those files: every new session starts a PowerShell in the guest, which would compete with the measured start.
function Start-InDesktop([string]$Script, [string]$Arguments, [string[]]$Until = @(), [int]$Limit = 0) {
    Invoke-Guest -With $Script, $Arguments, $User.UserName, $Until, $Limit {
        param($Script, $Arguments, $User, $Until, $Limit)
        $name = 'FileCatFirstStart-' + [guid]::NewGuid().ToString('n')
        # conhost --headless: without it the default terminal opens a window for the watcher, beside the measured start.
        $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $Script $Arguments"
        # A local account by its computer: a plain name can also be the computer's own, which the task would then mean.
        if ($User -notmatch '[\\@]' -or $User.StartsWith('.\')) { $User = "$env:COMPUTERNAME\$($User -replace '^\.\\')" }
        $principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -Priority 4
        Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings | Out-Null
        Start-ScheduledTask -TaskName $name
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while ($clock.Elapsed.TotalSeconds -lt $Limit -and -not (@($Until) | Where-Object { Test-Path -LiteralPath $_ })) {
            Start-Sleep -Milliseconds 500
        }
        $name
    }
}

function Remove-DesktopTask([string]$Name) {
    Invoke-Guest -With $Name { param($Name) Unregister-ScheduledTask -TaskName $Name -Confirm:$false -ErrorAction SilentlyContinue }
}

function Save-Screen([string]$Path) {
    try {
        $service = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_VirtualSystemManagementService
        $vm = Get-CimInstance -Namespace root\virtualization\v2 -ClassName Msvm_ComputerSystem -Filter "ElementName='$($VMName.Replace("'", "''"))'"
        $settings = Get-CimAssociatedInstance -InputObject $vm -ResultClassName Msvm_VirtualSystemSettingData | Where-Object VirtualSystemType -eq 'Microsoft:Hyper-V:System:Realized'
        $screen = Get-CimAssociatedInstance -InputObject $vm -ResultClassName Msvm_VideoHead | Select-Object -First 1
        $width = [int]$screen.CurrentHorizontalResolution; $height = [int]$screen.CurrentVerticalResolution
        $image = Invoke-CimMethod -InputObject $service -MethodName GetVirtualSystemThumbnailImage -Arguments @{
            TargetSystem = $settings; WidthPixels = [uint16]$width; HeightPixels = [uint16]$height }
        if ($image.ReturnValue -ne 0) { return }
        Add-Type -AssemblyName System.Drawing
        $bitmap = [Drawing.Bitmap]::new($width, $height, [Drawing.Imaging.PixelFormat]::Format16bppRgb565)
        $data = $bitmap.LockBits([Drawing.Rectangle]::new(0, 0, $width, $height), [Drawing.Imaging.ImageLockMode]::WriteOnly, $bitmap.PixelFormat)
        for ($y = 0; $y -lt $height; $y++) {
            [Runtime.InteropServices.Marshal]::Copy([byte[]]$image.ImageData, $y * $width * 2, [IntPtr]::Add($data.Scan0, $y * $data.Stride), $width * 2)
        }
        $bitmap.UnlockBits($data)
        $bitmap.Save($Path, [Drawing.Imaging.ImageFormat]::Png)
        $bitmap.Dispose()
    }
    catch { Write-Warning "No screenshot: $_" }
}

# Restores the checkpoint, and waits until the guest is ready.
function Restore-Guest {
    Restore-VMSnapshot -VMName $VMName -Name $Checkpoint -Confirm:$false
    if ((Get-VM -Name $VMName).State -ne 'Running') { Start-VM -Name $VMName }
    Wait-Guest 0
}

function Restart-Guest {
    $boot = Get-GuestNumber { (Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().Ticks }
    Invoke-Guest { & shutdown.exe /r /t 0 | Out-Null }
    Wait-Guest $boot
}

# Waits until the guest answers from a later start than the one given, has its desktop, the right time and the network, and
# is quiet. Returns the seconds it took.
function Wait-Guest([double]$AfterBoot) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $state = 'it did not answer'
    while ($clock.Elapsed.TotalSeconds -lt 600) {
        try {
            # Ten seconds in one session, counted once the session itself has started: opening one costs the guest more.
            $sample = Invoke-Guest {
                Start-Sleep -Seconds 2
                $before = Get-CimInstance Win32_PerfRawData_PerfOS_Processor -Filter "Name='_Total'"
                Start-Sleep -Seconds 8
                $after = Get-CimInstance Win32_PerfRawData_PerfOS_Processor -Filter "Name='_Total'"
                [pscustomobject]@{
                    Busy = [Math]::Round(100 * (1 - ($after.PercentProcessorTime - $before.PercentProcessorTime) / ($after.Timestamp_Sys100NS - $before.Timestamp_Sys100NS)))
                    Boot = [double](Get-CimInstance Win32_OperatingSystem).LastBootUpTime.ToUniversalTime().Ticks
                    Desktop = @(Get-Process explorer -ErrorAction SilentlyContinue).Count -gt 0
                    Online = @(Get-NetConnectionProfile | Where-Object IPv4Connectivity -eq 'Internet').Count -gt 0
                    Utc = [DateTime]::UtcNow
                }
            }
            $offset = [Math]::Abs(([DateTime]::UtcNow - $sample.Utc.ToUniversalTime()).TotalSeconds)
            # The start time shifts a little when the guest corrects its clock.
            $booted = $AfterBoot -eq 0 -or $sample.Boot -gt $AfterBoot + 100000000
            if ($booted -and $sample.Desktop -and $sample.Online -and $offset -lt 5 -and $sample.Busy -lt 10) { return [Math]::Round($clock.Elapsed.TotalSeconds) }
            $state = "restarted $booted, desktop $($sample.Desktop), online $($sample.Online), $([Math]::Round($offset, 1)) s off, $($sample.Busy) % busy"
        }
        catch { $state = [string]$_ }
        Start-Sleep -Seconds 2
    }
    throw "The guest was not ready within ten minutes: $state."
}

function Get-GuestFacts {
    $json = Invoke-Guest {
        $windows = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
        $status = Get-MpComputerStatus
        $preference = Get-MpPreference
        [ordered]@{
            windows = "$($windows.ProductName) $($windows.DisplayVersion) $($windows.CurrentBuild).$($windows.UBR)"
            processors = [Environment]::ProcessorCount
            memoryMB = [int]((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1MB)
            defender = [ordered]@{
                mode = [string]$status.AMRunningMode
                product = [string]$status.AMProductVersion
                engine = [string]$status.AMEngineVersion
                signatures = [string]$status.AntivirusSignatureVersion
                realTime = [bool]$status.RealTimeProtectionEnabled
                behaviorMonitor = [bool]$status.BehaviorMonitorEnabled
                tamperProtected = [bool]$status.IsTamperProtected
                cloud = [int]$preference.MAPSReporting
                samples = [int]$preference.SubmitSamplesConsent
                blockAtFirstSight = -not $preference.DisableBlockAtFirstSeen
                cloudBlockLevel = [int]$preference.CloudBlockLevel
                excludedFolders = @($preference.ExclusionPath | Where-Object { $_ })
                smartAppControl = [string]$status.SmartAppControlState
            }
        } | ConvertTo-Json -Depth 4
    }
    [string]$json | ConvertFrom-Json
}

function Install-Setup([string]$Path) {
    Get-GuestNumber -With $Path {
        param($Path)
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $setup = Start-Process -FilePath $Path -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-' -PassThru -Wait
        if ($setup.ExitCode -ne 0) { throw "Setup ended with $($setup.ExitCode)." }
        [Math]::Round($clock.Elapsed.TotalSeconds, 1)
    }
}

function Expand-Portable([string]$Zip, [string]$Folder, [int]$Files) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $task = Start-InDesktop "$guestFolder\extract.ps1" "-Zip `"$Zip`" -Folder `"$Folder`""
    do {
        Start-Sleep -Seconds 1
        $count = Invoke-Guest -With $Folder { param($Folder) @(Get-ChildItem -LiteralPath $Folder -Recurse -File -ErrorAction SilentlyContinue).Count }
        if ($clock.Elapsed.TotalSeconds -gt 300) { throw "The shell extracted $count of $Files files in five minutes." }
    } while ($count -lt $Files)
    Start-Sleep -Seconds 2
    Remove-DesktopTask $task
    [Math]::Round($clock.Elapsed.TotalSeconds, 1)
}

function Get-DefenderProcessorMs {
    Get-GuestNumber {
        $process = Get-CimInstance Win32_Process -Filter "Name='MsMpEng.exe'"
        if ($process) { [Math]::Round(($process.KernelModeTime + $process.UserModeTime) / 10000) } else { 0 }
    }
}

# One start: what the watcher saw, and what FileCat wrote to its log meanwhile.
function Measure-Start([string]$Program, [string]$LogFile, [int]$Watch, [string]$Screenshot) {
    $result = "$guestFolder\start-" + [guid]::NewGuid().ToString('n') + '.json'
    $lines = [int](Get-GuestNumber -With $LogFile { param($File) if (Test-Path -LiteralPath $File) { @([IO.File]::ReadAllLines($File)).Count } else { 0 } })
    $defender = Get-DefenderProcessorMs
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $task = Start-InDesktop "$guestFolder\watch.ps1" "-Program `"$Program`" -Result $result -Watch $Watch -Limit $windowLimitSeconds" `
        -Until "$result.window", $result -Limit ($windowLimitSeconds + 30)
    if ($Screenshot) { Start-Sleep -Seconds 2; Save-Screen $Screenshot }
    $defender = (Get-DefenderProcessorMs) - $defender
    Start-Sleep -Seconds $Watch
    while ((Get-GuestNumber -With $result { param($Result) [int](Test-Path -LiteralPath $Result) }) -eq 0) {
        if ($clock.Elapsed.TotalSeconds -gt $windowLimitSeconds + $Watch + 90) { throw 'The watcher in the desktop session did not end.' }
        Start-Sleep -Seconds 2
    }
    Remove-DesktopTask $task
    $value = [string](Invoke-Guest -With $result { param($Result) [IO.File]::ReadAllText($Result) }) | ConvertFrom-Json
    if ($value.error) { throw "The start failed: $($value.error)" }
    $log = @(Invoke-Guest -With $LogFile, $lines { param($File, $Skip) if (Test-Path -LiteralPath $File) { [IO.File]::ReadAllLines($File) | Select-Object -Skip $Skip } } |
        ForEach-Object { [string]$_ })
    $timeline = [ordered]@{}
    foreach ($line in $log) {
        if ($line -match 'Startup timeline, ms since the process was created: (.+)$') {
            foreach ($part in $Matches[1].Trim().Split(' ')) {
                $name, $ms = $part.Split('=')
                $timeline[$name] = if ($ms -eq '-') { $null } else { [int]$ms }
            }
        }
    }
    [ordered]@{
        windowMs = $value.windowMs
        processMs = $value.processMs
        windowName = $value.windowName
        processorMs = $value.processorMs
        defenderProcessorMs = $defender
        closed = $value.closed
        exited = $value.exited
        timeline = $timeline
        stallsMs = @($log | ForEach-Object { if ($_ -match 'The UI thread was unresponsive for (\d+) ms') { [int]$Matches[1] } })
    }
}

function Start-Trace {
    if ($Trace -eq 'Windows') {
        Invoke-Guest -With $guestFolder {
            param($Folder)
            & wpr.exe -start GeneralProfile -start FileIO -filemode -recordtempto $Folder 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "wpr -start ended with $LASTEXITCODE." }
        }
    }
    elseif ($Trace -eq 'Defender') {
        # The recorder needs a console of its own time; it stops by itself.
        Invoke-Guest -With $guestFolder {
            param($Folder)
            $command = "New-MpPerformanceRecording -RecordTo '$Folder\defender.etl' -Seconds 90"
            $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -Command `"$command; Set-Content '$Folder\defender.done' 1`""
            $principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\SYSTEM' -LogonType ServiceAccount -RunLevel Highest
            Register-ScheduledTask -TaskName 'FileCatFirstStart-Recording' -Action $action -Principal $principal | Out-Null
            Start-ScheduledTask -TaskName 'FileCatFirstStart-Recording'
            Start-Sleep -Seconds 6
        }
    }
}

function Stop-Trace([string]$Folder) {
    if ($Trace -eq 'None') { return $null }
    $file = "$guestFolder\$($Trace.ToLowerInvariant()).etl"
    if ($Trace -eq 'Windows') {
        Invoke-Guest -With $file {
            param($File)
            & wpr.exe -stop $File 2>&1 | Out-Null
            if ($LASTEXITCODE -ne 0) { throw "wpr -stop ended with $LASTEXITCODE." }
        }
    }
    else {
        $report = Invoke-Guest -With $guestFolder {
            param($Folder)
            $clock = [Diagnostics.Stopwatch]::StartNew()
            while (-not (Test-Path -LiteralPath "$Folder\defender.done") -and $clock.Elapsed.TotalSeconds -lt 180) { Start-Sleep -Seconds 1 }
            Get-MpPerformanceReport -Path "$Folder\defender.etl" -TopFiles 400 -TopScansPerFile 5 -TopProcesses 20 -TopExtensions 20 -TopScans 200 -Raw | ConvertTo-Json -Depth 8
        }
        [IO.File]::WriteAllText((Join-Path $Folder 'defender-report.json'), [string]$report)
    }
    $session = New-PSSession -VMName $VMName -Credential $Administrator
    try { Copy-Item -FromSession $session -Path $file -Destination $Folder } finally { Remove-PSSession $session }
    [IO.Path]::GetFileName($file)
}

$results = [Collections.Generic.List[object]]::new()
for ($run = 1; $run -le $Runs; $run++) {
    try {
        $settled = Restore-Guest
        $folder = if ($portable) { "C:\Users\$(($User.UserName -split '\\')[-1])\Downloads\FileCat" } else { 'C:\Program Files\FileCat' }
        $facts = Get-GuestFacts
        Invoke-Guest -With $guestFolder, $watcher, $extractor {
            param($Folder, $Watcher, $Extractor)
            [void][IO.Directory]::CreateDirectory($Folder)
            & icacls.exe $Folder /grant '*S-1-5-32-545:(OI)(CI)M' | Out-Null
            [IO.File]::WriteAllText("$Folder\watch.ps1", $Watcher)
            [IO.File]::WriteAllText("$Folder\extract.ps1", $Extractor)
        }
        $session = New-PSSession -VMName $VMName -Credential $Administrator
        try {
            Copy-Item -ToSession $session -Path $Package -Destination "$guestFolder\$([IO.Path]::GetFileName($Package))"
            if ($UpgradeFrom) { Copy-Item -ToSession $session -Path $UpgradeFrom -Destination "$guestFolder\older-setup.exe" }
        }
        finally { Remove-PSSession $session }
        $copied = "$guestFolder\$([IO.Path]::GetFileName($Package))"
        $there = Invoke-Guest -With $copied { param($File) (Get-FileHash -Algorithm SHA256 -LiteralPath $File).Hash.ToLowerInvariant() }
        if ($there -ne $hash) { throw "The copy in the guest has SHA-256 $there." }

        $record = [ordered]@{ run = $run; settledAfterSeconds = $settled; hostProcessorPercent = $null; guest = $facts }
        $log = "C:\Users\$(($User.UserName -split '\\')[-1])\AppData\Local\FileCat\diagnostics\filecat.log"
        if ($portable) {
            $log = "$folder\Data\local\diagnostics\filecat.log"
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            # Its signature is checked here: reading the program in the guest would show it to Defender before its first start.
            $probe = Join-Path $Out 'probe.exe'
            $zip = [IO.Compression.ZipFile]::OpenRead($Package)
            try {
                $files = @($zip.Entries | Where-Object { $_.Name }).Count
                [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('FileCat.exe'), $probe, $true)
                $signed = (Get-AuthenticodeSignature -LiteralPath $probe).Status -eq 'Valid'
            }
            finally { $zip.Dispose(); Remove-Item -LiteralPath $probe -ErrorAction SilentlyContinue }
            # The mark a browser leaves. Windows then asks before it starts an unsigned program, so only a signed one has it.
            if ($signed) { Invoke-Guest -With $copied { param($Zip) Set-Content -LiteralPath $Zip -Stream Zone.Identifier -Value "[ZoneTransfer]`r`nZoneId=3" } }
            $record.zoneMarked = $signed
            $record.installSeconds = Expand-Portable $copied $folder $files
        }
        else {
            if ($UpgradeFrom) {
                $record.olderInstallSeconds = Install-Setup "$guestFolder\older-setup.exe"
                $record.olderFirst = Measure-Start "$folder\FileCat.exe" $log 10 $null
            }
            $record.installSeconds = Install-Setup $copied
        }
        if ($Condition -eq 'LoadedFirst') {
            $record.loads = @(Invoke-Guest -With $folder, $mapper {
                param($Folder, $Source)
                Add-Type -TypeDefinition $Source
                $files = @(Get-ChildItem -LiteralPath $Folder -Recurse -File | Where-Object { $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
                $clock = [Diagnostics.Stopwatch]::StartNew()
                [ProgramFileMapper]::Run([string[]]$files, 16)
                "total $($clock.ElapsedMilliseconds) ms for $($files.Count) files"
            } | ForEach-Object { [string]$_ })
        }
        if ($Condition -eq 'ScannedFirst') {
            $record.scanSeconds = Get-GuestNumber -With $folder {
                param($Folder)
                $clock = [Diagnostics.Stopwatch]::StartNew()
                & "$env:ProgramFiles\Windows Defender\MpCmdRun.exe" -Scan -ScanType 3 -File $Folder | Out-Null
                if ($LASTEXITCODE -ne 0) { throw "MpCmdRun ended with $LASTEXITCODE." }
                [Math]::Round($clock.Elapsed.TotalSeconds, 1)
            }
        }
        if ($RestartFirst) { $record.settledAfterRestartSeconds = Restart-Guest }
        $record.hostProcessorPercent = [int](Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor -Filter "Name='_Total'").PercentProcessorTime
        Start-Trace
        $record.first = Measure-Start "$folder\FileCat.exe" $log $WatchSeconds (Join-Path $Out "run-$run.png")
        $record.trace = Stop-Trace $Out
        $record.warm = @(for ($warm = 1; $warm -le $WarmStarts; $warm++) { Measure-Start "$folder\FileCat.exe" $log 8 $null })
        $results.Add($record)
    }
    catch {
        Stop-Measurement 2 "Run $run of $Runs failed: $_ $($_.ScriptStackTrace)"
    }
    $first = $record.first
    "run ${run}: window after {0:N1} s, {1:N1} s of it before the process existed; longest stall {2:N1} s; warm {3}" -f ($first.windowMs / 1000),
        ($first.processMs / 1000), ((@($first.stallsMs) + 0 | Measure-Object -Maximum).Maximum / 1000),
        ((@($record.warm) | ForEach-Object { '{0:N1} s' -f ($_.windowMs / 1000) }) -join ', ')
}

$windows = @($results | ForEach-Object { [double]$_.first.windowMs } | Sort-Object)
$median = ($windows[[Math]::Floor(($windows.Count - 1) / 2)] + $windows[[Math]::Floor($windows.Count / 2)]) / 2
$stall = (@($results | ForEach-Object { $_.first.stallsMs }) + 0 | Measure-Object -Maximum).Maximum
$warmest = (@($results | ForEach-Object { $_.warm } | ForEach-Object { $_.windowMs }) + 0 | Measure-Object -Maximum).Maximum
$report = [ordered]@{
    version = 2
    measuredUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ', [Globalization.CultureInfo]::InvariantCulture)
    package = [IO.Path]::GetFileName($Package)
    sha256 = $hash
    upgradeFrom = if ($UpgradeFrom) { [IO.Path]::GetFileName($UpgradeFrom) } else { $null }
    vm = $VMName
    checkpoint = $Checkpoint
    condition = $Condition
    restartedFirst = [bool]$RestartFirst
    trace = $Trace
    medianWindowMs = $median
    worstWindowMs = $windows[-1]
    longestStallMs = $stall
    slowestWarmMs = $warmest
    runs = $results
}
[IO.File]::WriteAllText((Join-Path $Out 'results.json'), ($report | ConvertTo-Json -Depth 10) + "`n")
"{0}, {1}: window median {2:N1} s, worst {3:N1} s; longest stall {4:N1} s; slowest warm start {5:N1} s" -f $report.package, $Condition,
    ($median / 1000), ($windows[-1] / 1000), ($stall / 1000), ($warmest / 1000)
"Gate W-FIRST-START: median at most 10 s, none over 15 s, no stall over 2 s, warm start within 3 s"
exit 0
