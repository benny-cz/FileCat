<#
.SYNOPSIS
Writes the compiled catalogs of tests/Shared/Catalogs again, from the source in tests/FileCat.Localization.Tests/SharedFixtureTests.cs.
.DESCRIPTION
The test projects without a reference to the localization tool read these files. Run this after a change of the catalog format
or of that source, and commit what changed.
#>
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot '../../tests/FileCat.Localization.Tests'
$before = $env:FILECAT_WRITE_BASELINE
try {
    $env:FILECAT_WRITE_BASELINE = '1'
    dotnet test $project -c Release --filter 'FullyQualifiedName~SharedFixtureTests.Checked_in_catalogs_are_what_the_tool_compiles'
    if ($LASTEXITCODE -ne 0) { throw "The fixture catalogs were not written (exit code $LASTEXITCODE)." }
}
finally { $env:FILECAT_WRITE_BASELINE = $before }
