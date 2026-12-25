<#
.SYNOPSIS
  Compares the size of two package files with a budget, in units of 1,048,576 bytes (localization plan §7.5.5).
.DESCRIPTION
  -A is the candidate, -B the file it is compared with (the English-only package of the same commit). The unrounded
  difference A - B is held against -BudgetMB; the printed one has one decimal place.
.OUTPUTS
  Exit code 0: within the budget. 1: above it. 2: a missing or invalid input.
#>
#Requires -Version 7
param([string]$A, [string]$B, [string]$BudgetMB) # texts, and no attributes: a wrong value reaches the checks below

$ErrorActionPreference = 'Stop'
$invariant = [Globalization.CultureInfo]::InvariantCulture

function Stop-Comparison([string]$Message) {
    [Console]::Error.WriteLine($Message)
    exit 2
}

if ($args.Count -gt 0) { Stop-Comparison "Unknown argument: $($args[0])" }
$budget = 0.0
if (-not [double]::TryParse($BudgetMB, [Globalization.NumberStyles]::Float, $invariant, [ref]$budget) -or -not [double]::IsFinite($budget) -or $budget -lt 0) {
    Stop-Comparison '-BudgetMB needs a number of units of 1,048,576 bytes, such as 9.'
}
$bytes = foreach ($side in @(@('A', $A), @('B', $B))) {
    if ([string]::IsNullOrWhiteSpace($side[1])) { Stop-Comparison "Name a package file with -$($side[0])." }
    $file = [IO.FileInfo]::new($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($side[1]))
    if (-not $file.Exists) { Stop-Comparison "-$($side[0]) names no file: $($file.FullName)" }
    '{0}: {1} bytes  {2}' -f $side[0], $file.Length.ToString('N0', $invariant), $file.FullName | Out-Host
    $file.Length
}
$difference = ($bytes[0] - $bytes[1]) / 1048576
$passed = $difference -le $budget
'A - B: {0} MB, budget {1} MB: {2}' -f $difference.ToString('+0.0;-0.0;0.0', $invariant), $budget.ToString($invariant), ($passed ? 'PASS' : 'FAIL')
exit ($passed ? 0 : 1)
