param(
    [Parameter(Mandatory = $true)][string]$Project,
    [Parameter(Mandatory = $true)][string]$LogFileName,
    [string]$Filter,
    [switch]$BlameHang
)

$ErrorActionPreference = 'Stop'
$testArguments = @('test', $Project, '-c', 'Release', '--no-build', '--logger', "trx;LogFileName=$LogFileName")
if ($Filter) { $testArguments += @('--filter', $Filter) }
if ($BlameHang) { $testArguments += @('--blame-hang-timeout', '4m', '--blame-hang-dump-type', 'mini') }

# The hosted Windows ARM64 runner starts as Administrator. Lowering its integrity label leaves privileges that
# FileCat correctly refuses for analysis and the private permission journal. Use a standard logon on this VM.
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted' -and $env:RUNNER_ARCH -eq 'ARM64') {
    . (Join-Path $PSScriptRoot 'Invoke-WithHostedWindowsTestUser.ps1')
    exit (Invoke-WithHostedWindowsTestUser -Project $Project -TestArguments $testArguments)
}

# A runner that sets FILECAT_CI_SESSION_SHELL_TOKEN=1 runs the tests under the session shell's own medium token (see there).
. (Join-Path $PSScriptRoot 'Invoke-WithSessionShellToken.ps1')
if (Test-SessionShellTokenRoute) {
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    exit (Invoke-WithSessionShellToken -FilePath $dotnet -ArgumentList $testArguments)
}
. (Join-Path $PSScriptRoot 'Enter-MediumIntegrityTestProcess.ps1')
& dotnet @testArguments
exit $LASTEXITCODE
