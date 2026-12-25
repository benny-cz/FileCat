<#
.SYNOPSIS
  Pictures everything FileCat's desktop windows show in several languages and lists what is worse than in English, or
  checks the shown texts of a run against the texts of the source.
.DESCRIPTION
  Localization tests (docs/design/localization/TESTS.md §5.1). With -Languages it runs the sweep of tests/FileCat.Screenshots
  for English and for each language at each size, at most eight runs at a time, and compares each layout report with the
  English one of the same size: the flags (trimmed, clipped, broken word, outside the window, overlap) that English lacks.
  Each run writes into <Out>/<language>-<size>[-min][-largest][-<theme>]/.

  With -Check Unconverted it reads the texts.tsv of a sweep or of a frame run of the terminal application and the units.tsv
  of `filecat-l10n inventory --units`. It lists every shown text without the test language's brackets, of either kind, that
  equals a literal of class A-01 or fits one of the interpolated ones that have at least three letters outside their holes.
  It refuses to run with an entry in the list of names and values that matches such a literal, because it would hide it.

  With -Languages and one or more of the following checks it runs the sweep as above and then lists for every language and
  for English:
    MenuKeys    the menu items of a command with a key that do not show the key or do not tell a screen reader, and those that
                set InputGesture;
    Names       the accessible names with a mark of a direction or of an access key, and under qps-ploc those that nobody
                has translated;
    AccessKeys  the menus and dialogs with an access key twice that English has once, and under qps-ploc those with other
                keys than English;
    Isolates    the texts that show a mark of a direction written out.

  Build tests/FileCat.Screenshots with -p:FileCatTestLanguages=true first, and run the sweep without an administrator's
  rights: FileCat refuses some commands with them.
.PARAMETER Languages
  Language IDs, separated by commas. English is always added.
.PARAMETER LargestFonts
  The largest fonts that Settings offers, in the comfortable density.
.PARAMETER Data
  The list of names and values, whose texts are no wording of FileCat's: by default the one that the sweep reads.
.PARAMETER Out
  The folder of the runs, relative to the repository's root. For -Check the default is the folder of -Texts.
.OUTPUTS
  Exit code 0: no finding. 1: findings of a check, printed and in <Out>/findings.tsv. 2: a run failed, or a parameter is
  wrong. Until package L-C3 names the places where trimming is by design, a layout finding is reported and leaves the exit
  code at 0.
#>
#Requires -Version 7
[CmdletBinding()]
param(
    [string[]]$Languages,
    [string[]]$Sizes = @('1280x720'),
    [switch]$MinSize,
    [switch]$LargestFonts,
    [string]$Theme = 'Classic',
    [string]$Out,
    [string[]]$Check,
    [string]$Texts,
    [string]$Units,
    [string]$Data = 'tests/FileCat.Screenshots/sweep-data.txt'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$mostRuns = 8
$findingColumns = "check`tpicture`tsize`tplace`twhat`ttext`tsource"

function Stop-Sweep([string]$Message) {
    [Console]::Error.WriteLine($Message)
    exit 2
}

function Get-FullPath([string]$Path) { [IO.Path]::GetFullPath($Path, $root) }

# "a,b" arrives as one value from a shell that is not PowerShell.
function Split-List([string[]]$Values) { @($Values | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }

function Write-Findings([string[]]$Lines, [string]$Folder) {
    $file = Join-Path $Folder 'findings.tsv'
    [IO.File]::WriteAllLines($file, [string[]](@($findingColumns) + $Lines))
    $Lines | Select-Object -First 200 | ForEach-Object { Write-Output $_ }
    if ($Lines.Count -gt 200) { Write-Output "… and $($Lines.Count - 200) more" }
    Write-Output "findings: $($Lines.Count), in $file"
}

# A sweep has thousands of texts and the product tens of thousands of literals, which a loop of PowerShell takes minutes for.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

public static class UnconvertedTexts
{
    private sealed record Pattern(string[] Pieces, string Text, string Source);

    private static readonly Regex Hole = new(@"\{\d+\}", RegexOptions.CultureInvariant);

    public static string[] Find(string textsFile, string unitsFile, string dataFile)
    {
        var literals = new Dictionary<string, string>(StringComparer.Ordinal);
        var patterns = new List<Pattern>();
        foreach (var unit in Rows(unitsFile, 7).Skip(1))
        {
            if (unit[3] != "A-01") continue;
            string text = Plain(unit[6]), source = unit[0] + ":" + unit[1];
            string[] pieces = Hole.Split(text);
            if (pieces.Length == 1) literals.TryAdd(text.Trim(), source);
            else if (pieces.Sum(piece => piece.Count(char.IsLetter)) >= 3) patterns.Add(new(pieces, unit[6], source));
        }
        literals.Remove("");
        CheckEntries(dataFile, literals);
        var known = new Dictionary<string, (string What, string Source)?>(StringComparer.Ordinal);
        var findings = new List<string>();
        foreach (var shown in Rows(textsFile, 6))
        {
            if (shown[3] is not ("0" or "1") || shown[4] is not ("message" or "data")) throw new InvalidDataException(textsFile + ": no line of a texts.tsv: " + string.Join(" | ", shown));
            if (shown[3] == "1") continue;
            string text = shown[5].Replace("\\t", "\t").Replace("\\n", "\n").Trim();
            if (!known.TryGetValue(text, out var match))
            {
                match = literals.TryGetValue(text, out string source) ? ("literal", source)
                    : patterns.Find(pattern => Fits(text, pattern.Pieces)) is { } pattern ? (pattern.Text, pattern.Source) : null;
                known.Add(text, match);
            }
            if (match is { } found) findings.Add(string.Join('\t', "Unconverted", shown[0], shown[1], shown[2], found.What, shown[5], found.Source));
        }
        return findings.ToArray();
    }

    // A text that an entry of the data file holds counts as a name or a value on every picture (SweepData in tests/FileCat.Screenshots).
    private static void CheckEntries(string dataFile, Dictionary<string, string> literals)
    {
        var hidden = new List<string>();
        foreach (string entry in File.ReadLines(dataFile, Encoding.UTF8).Select(line => line.TrimEnd()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var form = entry[0] switch
            {
                '=' => null,
                '~' => new Regex(@"\A(?:" + entry.Substring(1) + @")\z", RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromSeconds(1)),
                _ => throw new InvalidDataException($"{dataFile}: \"{entry}\" begins with neither = nor ~."),
            };
            foreach (var (text, source) in literals)
                if (form is null ? text == entry.Substring(1) : form.IsMatch(text)) hidden.Add($"{dataFile}: the entry \"{entry}\" would hide the text \"{text}\" of {source}.");
        }
        if (hidden.Count > 0) throw new InvalidDataException(string.Join('\n', hidden));
    }

    // The pieces stand in the text in their order, the first one at its start and the last one at its end.
    private static bool Fits(string text, string[] pieces)
    {
        string first = pieces[0].TrimStart(), last = pieces[^1].TrimEnd();
        if (text.Length < first.Length + last.Length || !text.StartsWith(first, StringComparison.Ordinal) || !text.EndsWith(last, StringComparison.Ordinal)) return false;
        int at = first.Length, end = text.Length - last.Length;
        for (int i = 1; i < pieces.Length - 1; i++)
        {
            int found = text.IndexOf(pieces[i], at, end - at, StringComparison.Ordinal);
            if (found < 0) return false;
            at = found + pieces[i].Length;
        }
        return true;
    }

    private static IEnumerable<string[]> Rows(string file, int columns)
    {
        foreach (string line in File.ReadLines(file, Encoding.UTF8))
        {
            string[] fields = line.Split('\t');
            if (fields.Length != columns) throw new InvalidDataException($"{file}: a line has {fields.Length} columns, not {columns}: {line}");
            yield return fields;
        }
    }

    private static string Plain(string field) => Regex.Replace(field, @"\\(.)", match => match.Groups[1].Value switch { "t" => "\t", "r" => "\r", "n" => "\n", var other => other });
}
'@

$checks = @(Split-List $Check)
$known = 'Unconverted', 'MenuKeys', 'Names', 'AccessKeys', 'Isolates'
foreach ($name in $checks) { if ($name -cnotin $known) { Stop-Sweep "There is no check $name. The checks are: $($known -join ', ')." } }
if ($checks -ccontains 'Unconverted') {
    if ($checks.Count -gt 1) { Stop-Sweep '-Check Unconverted reads the files of a run that has ended: ask for it alone.' }
    if (-not $Texts -or -not $Units) { Stop-Sweep '-Check Unconverted needs -Texts <texts.tsv> and -Units <units.tsv>.' }
    $textsFile = Get-FullPath $Texts
    $unitsFile = Get-FullPath $Units
    $dataFile = Get-FullPath $Data
    foreach ($file in $textsFile, $unitsFile, $dataFile) { if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { Stop-Sweep "There is no file $file." } }
    try { $found = [string[]][UnconvertedTexts]::Find($textsFile, $unitsFile, $dataFile) }
    catch { Stop-Sweep $_.Exception.GetBaseException().Message }
    $folder = $Out ? (Get-FullPath $Out) : (Split-Path -Parent $textsFile)
    [IO.Directory]::CreateDirectory($folder) | Out-Null
    Write-Findings $found $folder
    exit ($found.Count -eq 0 ? 0 : 1)
}

$others = @(Split-List $Languages | Where-Object { $_ -ne 'en' } | Select-Object -Unique)
if ($others.Count -eq 0 -or -not $Out) { Stop-Sweep 'Name the languages with -Languages and a folder with -Out, or a check with -Check.' }
$tool = Join-Path $root 'tests/FileCat.Screenshots/bin/Release/net10.0/FileCat.Screenshots.dll'
if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { Stop-Sweep "Build tests/FileCat.Screenshots first (Release): there is no $tool." }
$folder = Get-FullPath $Out
$options = @()
$suffix = ''
if ($MinSize) { $options += '--min-size'; $suffix += '-min' }
if ($LargestFonts) { $options += '--density', 'Comfortable', '--list-font', '24', '--content-font', '32'; $suffix += '-largest' }
if ($Theme -ne 'Classic') { $suffix += '-' + $Theme }

$runs = @(foreach ($size in Split-List $Sizes) {
    if ($size -cnotmatch '^[1-9][0-9]*x[1-9][0-9]*$') { Stop-Sweep "$size is no size: write <width>x<height>." }
    foreach ($language in @('en') + $others) {
        $name = "$language-$size$suffix"
        [pscustomobject]@{ Name = $name; Language = $language; Size = $size; Folder = (Join-Path $folder $name); English = (Join-Path $folder "en-$size$suffix") }
    }
})
# A run draws with several processes; all runs together draw with about as many as one run alone would.
$each = [Math]::Max(1, [int][Math]::Floor([Math]::Min(8, [Environment]::ProcessorCount / 3) / [Math]::Min($mostRuns, $runs.Count)))
$results = $runs | ForEach-Object -ThrottleLimit $mostRuns -Parallel {
    $run = $_
    [IO.Directory]::CreateDirectory($run.Folder) | Out-Null
    $report = Join-Path $run.Folder 'layout.json'
    $said = & dotnet $using:tool --ui-language $run.Language $run.Folder sweep sample: $using:Theme --size $run.Size @using:options --layout-report $report --jobs $using:each 2>&1
    [pscustomobject]@{ Name = $run.Name; Exit = $LASTEXITCODE; Said = @($said | ForEach-Object { "$_" }) }
}
$failed = 0
foreach ($run in $runs) {
    $result = $results | Where-Object Name -CEQ $run.Name
    Write-Output "== $($run.Name)"
    $result.Said | Write-Output
    if ($result.Exit -ne 0) { $failed++; Write-Output "exit code $($result.Exit)"; continue }
    if ($run.Language -eq 'en') { continue }
    & dotnet $tool --ui-language en $run.Folder compare (Join-Path $run.Folder 'layout.json') (Join-Path $run.English 'layout.json') | Write-Output
    if ($LASTEXITCODE -ne 0) { $failed++ }
}
if ($failed -gt 0) { Stop-Sweep "$failed of the runs failed." }
if ($checks.Count -eq 0) { exit 0 }

$found = foreach ($name in $checks) {
    foreach ($run in $runs) {
        & dotnet $tool --ui-language en $run.Folder check $name (Join-Path $run.Folder 'layout.json') (Join-Path $run.English 'layout.json') | Out-Null
        if ($LASTEXITCODE -ne 0) { Stop-Sweep "The check $name of $($run.Name) failed." }
        foreach ($line in [IO.File]::ReadAllLines((Join-Path $run.Folder "$name.tsv"))) { "$line$($run.Name)" }
    }
}
Write-Findings @($found) $folder
exit (@($found).Count -eq 0 ? 0 : 1)
