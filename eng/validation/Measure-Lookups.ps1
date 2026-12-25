<#
.SYNOPSIS
  Measures what a text costs: a lookup, a format with two values, the start of a process and its first 600 texts.
.DESCRIPTION
  Localization plan §4.13. Publishes tests/FileCat.Localization.Benchmark for this machine as the product is published
  (Release, ReadyToRun), runs it and prints the JSON object that it writes. The program takes the best of five repetitions
  of each number; the budgets are the reader's part. It needs a machine that does nothing else meanwhile.
.OUTPUTS
  The program's exit code, or 1 when it cannot be published.
#>
#Requires -Version 7
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$system = $IsWindows ? 'win' : $IsMacOS ? 'osx' : 'linux'
$runtime = "$system-$([Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant())"
$folder = Join-Path ([IO.Path]::GetTempPath()) ('filecat-lookups-' + [guid]::NewGuid().ToString('N'))
try {
    $project = Join-Path $root 'tests/FileCat.Localization.Benchmark/FileCat.Localization.Benchmark.csproj'
    $printed = dotnet publish $project -c Release -r $runtime --self-contained false -p:PublishReadyToRun=true -nodeReuse:false -o $folder
    if ($LASTEXITCODE -ne 0) {
        $printed | ForEach-Object { [Console]::Error.WriteLine($_) }
        exit 1
    }
    & (Join-Path $folder ($IsWindows ? 'FileCat.Localization.Benchmark.exe' : 'FileCat.Localization.Benchmark'))
    exit $LASTEXITCODE
}
finally {
    Remove-Item -LiteralPath $folder -Recurse -Force -ErrorAction SilentlyContinue
}
