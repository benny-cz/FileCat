<#
.SYNOPSIS
  Measures published FileCat builds from process start to the first drawn frame, in interleaved pairs of starts.
.DESCRIPTION
  Localization plan §4.13. Starts the program of folder -A and of folder -B (default: -A) in turn, A, B, A, B, …, each
  start with --benchmark-startup in a new, empty profile: two warm-up pairs, then -Pairs counted ones. Prints, and
  writes to -Out as JSON, the median and the 90th percentile of firstFrameMs and of privateBytes for A, for B and for
  the paired differences B - A. It judges no budget: that is the reader's part.

  With -StartCheck it starts the program of -A once per language instead and checks that FileCat reports that language
  (or the one of -Expect) and that its log holds no line whose message begins with "Localization: ".

  FileCat's windows open on the desktop of the process that runs this script, one after the other. Run it at medium
  integrity: an elevated FileCat keeps no log and starts another way.
.PARAMETER A
  A published folder (eng/publish.ps1: publish/<rid>), holding FileCat.exe on Windows and FileCat elsewhere.
.PARAMETER StartCheck
  Language IDs, separated by commas.
.OUTPUTS
  Exit code 0: every run was measured, or every language passed. 1: a wrong parameter or a missing program.
  2: a run did not end within 60 seconds, or two runs in a row wrote no valid object. 3: a start check failed.
#>
#Requires -Version 7
[CmdletBinding()]
param(
    [string]$A,
    [string]$B,
    [string]$LanguageA,
    [string]$LanguageB,
    [int]$Pairs = 40,
    [string]$Out,
    [string[]]$StartCheck,
    [string]$Expect
)

$ErrorActionPreference = 'Stop'
$invariant = [Globalization.CultureInfo]::InvariantCulture
$warmUpPairs = 2
$secondsPerRun = 60

function Stop-Measurement([int]$Code, [string]$Message) {
    [Console]::Error.WriteLine($Message)
    exit $Code
}

function Resolve-Program([string]$Folder, [string]$Name) {
    if ([string]::IsNullOrWhiteSpace($Folder)) { Stop-Measurement 1 "Name a published folder with -$Name." }
    $full = $PSCmdlet.GetUnresolvedProviderPathFromPSPath($Folder)
    $program = Join-Path $full ($IsWindows ? 'FileCat.exe' : 'FileCat')
    if (-not (Test-Path -LiteralPath $program -PathType Leaf)) { Stop-Measurement 1 "-$Name holds no program: $program" }
    [pscustomobject]@{ Folder = $full; Program = $program }
}

function Assert-Language([string]$Language, [string]$Name) {
    if ($Language -and $Language -cnotmatch '^[A-Za-z0-9]+(-[A-Za-z0-9]+)*$') { Stop-Measurement 1 "-$Name is not a language ID: $Language" }
}

# One start in a new profile. Returns the written object, the log's lines and what the program printed.
function Invoke-Start([string]$Program, [string]$Language) {
    $run = Join-Path ([IO.Path]::GetTempPath()) ('filecat-startup-' + [guid]::NewGuid().ToString('N'))
    $data = Join-Path $run 'data'
    $written = Join-Path $run 'start.json'
    New-Item -ItemType Directory -Path $data | Out-Null
    try {
        $start = [Diagnostics.ProcessStartInfo]::new($Program)
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $start.RedirectStandardError = $true
        if ($Language) { $start.ArgumentList.Add('--ui-language'); $start.ArgumentList.Add($Language) }
        foreach ($argument in '--benchmark-startup', '--benchmark-out', $written, '--data', $data) { $start.ArgumentList.Add($argument) }
        $process = [Diagnostics.Process]::Start($start)
        $output = $process.StandardOutput.ReadToEndAsync()
        $errors = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit($secondsPerRun * 1000)) {
            $process.Kill($true) # this start and the helpers it started
            $process.WaitForExit()
            Stop-Measurement 2 "FileCat (process $($process.Id)) did not end within $secondsPerRun seconds and was stopped: $Program"
        }
        $process.WaitForExit()
        $value = $null
        if ($process.ExitCode -eq 0 -and (Test-Path -LiteralPath $written -PathType Leaf)) {
            try { $value = [IO.File]::ReadAllText($written) | ConvertFrom-Json -DateKind String } catch { $value = $null }
            if ($value.kind -cne 'startup' -or $value.version -ne 1 -or $value.language -isnot [string] -or
                $value.firstFrameMs -isnot [ValueType] -or $value.firstFrameMs -le 0 -or
                $value.privateBytes -isnot [ValueType] -or $value.privateBytes -le 0) { $value = $null }
        }
        $log = @(Get-ChildItem -LiteralPath $data -Recurse -File -Filter 'filecat.log' | ForEach-Object { [IO.File]::ReadAllLines($_.FullName) })
        [pscustomobject]@{ Value = $value; Log = $log; Printed = "exit code $($process.ExitCode)`n$($output.Result)$($errors.Result)" }
        $process.Dispose()
    }
    finally {
        # A helper of the ended program can hold its folder a moment longer.
        for ($attempt = 1; Test-Path -LiteralPath $run; $attempt++) {
            try { Remove-Item -LiteralPath $run -Recurse -Force } catch { if ($attempt -ge 20) { throw }; Start-Sleep -Milliseconds 250 }
        }
    }
}

# A run that wrote no valid object is repeated once.
function Get-Start([string]$Program, [string]$Language) {
    $result = Invoke-Start $Program $Language
    if ($null -eq $result.Value) { $result = Invoke-Start $Program $Language }
    if ($null -eq $result.Value) { Stop-Measurement 2 "Two runs in a row wrote no valid object: $Program`n$($result.Printed)" }
    $result
}

if ($StartCheck) {
    foreach ($name in 'B', 'LanguageA', 'LanguageB', 'Pairs', 'Out') {
        if ($PSBoundParameters.ContainsKey($name)) { Stop-Measurement 1 "-$name has no use with -StartCheck." }
    }
    $languages = @($StartCheck | ForEach-Object { $_ -split ',' } | ForEach-Object Trim)
    foreach ($language in $languages) {
        if (-not $language) { Stop-Measurement 1 '-StartCheck needs language IDs, separated by commas.' }
        Assert-Language $language 'StartCheck'
    }
    Assert-Language $Expect 'Expect'
    $subject = Resolve-Program $A 'A'
    $failed = 0
    foreach ($language in $languages) {
        $expected = $Expect ? $Expect : $language
        $result = Get-Start $subject.Program $language
        # A record is its time, its level and its message (AppLog.Record).
        $reports = @($result.Log | Where-Object { $_ -cmatch '^\S+ \S+ +Localization: ' })
        $problems = @(if ($result.Value.language -cne $expected) { "ran in $($result.Value.language), not in $expected" }) + $reports
        if ($problems.Count -eq 0) { "${language}: started in $expected" }
        else { $failed++; "${language}: FAILED: " + ($problems -join '; ') }
    }
    exit ($failed -eq 0 ? 0 : 3)
}

if ($PSBoundParameters.ContainsKey('Expect')) { Stop-Measurement 1 '-Expect needs -StartCheck.' }
if ($Pairs -lt 1) { Stop-Measurement 1 '-Pairs needs at least one pair.' }
Assert-Language $LanguageA 'LanguageA'
Assert-Language $LanguageB 'LanguageB'
$first = Resolve-Program $A 'A'
$second = $PSBoundParameters.ContainsKey('B') ? (Resolve-Program $B 'B') : $first
$destination = $Out ? $PSCmdlet.GetUnresolvedProviderPathFromPSPath($Out) :
    [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts/l10n/startup.json'))

$samples = [Collections.Generic.List[object]]::new()
for ($pair = 1 - $warmUpPairs; $pair -le $Pairs; $pair++) {
    $a1 = Get-Start $first.Program $LanguageA
    $b1 = Get-Start $second.Program $LanguageB
    if ($pair -gt 0) { $samples.Add([ordered]@{ a = $a1.Value; b = $b1.Value }) }
    Write-Progress -Activity 'Measuring starts' -Status "pair $([Math]::Max(0, $pair)) of $Pairs" -PercentComplete (100 * [Math]::Max(0, $pair) / $Pairs)
}
Write-Progress -Activity 'Measuring starts' -Completed

# The median of an even number of values is the mean of the two middle ones; the 90th percentile is the value at
# position ceil(0.9 n) of the sorted list.
function Get-Statistics([double[]]$Values) {
    $sorted = [double[]]($Values | Sort-Object)
    $n = $sorted.Length
    [ordered]@{
        median = [Math]::Round(($sorted[[Math]::Floor(($n - 1) / 2)] + $sorted[[Math]::Floor($n / 2)]) / 2, 2)
        p90 = [Math]::Round($sorted[[Math]::Ceiling(0.9 * $n) - 1], 2)
    }
}
function Get-Comparison([string]$Member) {
    [ordered]@{
        a = Get-Statistics @($samples | ForEach-Object { $_.a.$Member })
        b = Get-Statistics @($samples | ForEach-Object { $_.b.$Member })
        difference = Get-Statistics @($samples | ForEach-Object { $_.b.$Member - $_.a.$Member })
    }
}
$report = [ordered]@{
    version = 1
    pairs = $Pairs
    a = [ordered]@{ folder = $first.Folder; language = $samples[0].a.language }
    b = [ordered]@{ folder = $second.Folder; language = $samples[0].b.language }
    firstFrameMs = Get-Comparison 'firstFrameMs'
    privateBytes = Get-Comparison 'privateBytes'
    samples = $samples
}
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $destination) | Out-Null
[IO.File]::WriteAllText($destination, ($report | ConvertTo-Json -Depth 6) + "`n")

foreach ($side in @(@('A', $LanguageA, $report.a), @('B', $LanguageB, $report.b))) {
    "$($side[0]): $($side[2].folder), language $($side[2].language)"
    if ($side[1] -and $side[1] -cne $side[2].language) { "   note: asked for $($side[1])" }
}
"$Pairs pairs after $warmUpPairs warm-up pairs"
foreach ($member in 'firstFrameMs', 'privateBytes') {
    foreach ($part in 'a', 'b', 'difference') {
        $label = $part -eq 'difference' ? 'B - A' : $part.ToUpperInvariant()
        '{0,-13}{1,-6} median {2,14}   p90 {3,14}' -f $member, $label,
            $report.$member.$part.median.ToString('#,0.##', $invariant), $report.$member.$part.p90.ToString('#,0.##', $invariant)
    }
}
"Written to $destination"
exit 0
