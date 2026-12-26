param(
    [Parameter(Mandatory = $true)]
    [string]$EvidenceDirectory
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
New-Item -ItemType Directory -Path $EvidenceDirectory -Force | Out-Null
$platform = 'tests/FileCat.Platform.Windows.Tests/FileCat.Platform.Windows.Tests.csproj'
$pageViews = 'FullyQualifiedName~FileCat.Platform.Windows.Tests.PageViewTests'
$projects = @(
    $platform,
    'tests/FileCat.Remote.Tests/FileCat.Remote.Tests.csproj',
    'tests/FileCat.Rendering.Tests/FileCat.Rendering.Tests.csproj',
    'tests/FileCat.Terminal.Tests/FileCat.Terminal.Tests.csproj',
    'tests/FileCat.Application.Tests/FileCat.Application.Tests.csproj',
    'tests/FileCat.Localization.Tests/FileCat.Localization.Tests.csproj'
)
$results = [Collections.Generic.List[object]]::new()

Push-Location $repo
try {
    # WebView2's browser process does not start under the hosted runner's administrator token once that token is
    # lowered to medium integrity (the page reports RPC_E_DISCONNECTED), so the page view tests run first, at the
    # runner's own token, and the medium-integrity run of their project below leaves them out.
    $started = [DateTimeOffset]::UtcNow
    Write-Host "::group::Windows tests: page view at the runner's token"
    & dotnet test $platform -c Release --no-build --filter $pageViews --logger 'trx;LogFileName=page-view-results.trx' --blame-hang-timeout 4m --blame-hang-dump-type mini
    $code = $LASTEXITCODE
    Write-Host "::endgroup::"
    $results.Add([ordered]@{
        Project = "$platform (page view)"
        StartedUtc = $started.ToString('O')
        EndedUtc = [DateTimeOffset]::UtcNow.ToString('O')
        ExitCode = $code
    })
    Write-Host "Windows tests: $platform (page view) exited $code"
}
finally {
    Pop-Location
}
# Hosted VMs use a standard account for ordinary tests. Self-hosted runners keep their configured token route.
. (Join-Path $PSScriptRoot 'Invoke-WithHostedWindowsTestUser.ps1')
$hostedTestUser = Test-HostedWindowsTestUser
$sessionShell = $false
if (-not $hostedTestUser) {
    . (Join-Path $PSScriptRoot 'Invoke-WithSessionShellToken.ps1')
    $sessionShell = Test-SessionShellTokenRoute
    if (-not $sessionShell) { . (Join-Path $PSScriptRoot 'Enter-MediumIntegrityTestProcess.ps1') }
}
$dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

Push-Location $repo
try {
    foreach ($project in $projects) {
        $started = [DateTimeOffset]::UtcNow
        Write-Host "::group::Windows tests: $project"
        $arguments = @('test', $project, '-c', 'Release', '--no-build')
        if ($project -eq $platform) { $arguments += @('--filter', 'FullyQualifiedName!~FileCat.Platform.Windows.Tests.PageViewTests') }
        # Methods with the trait Gate=release run once per release candidate, not here.
        elseif ($project -match 'Terminal|Application|Localization') { $arguments += @('--filter', 'Gate!=release') }
        $arguments += @('--logger', 'trx;LogFileName=results.trx', '--blame-hang-timeout', '4m', '--blame-hang-dump-type', 'mini')
        if ($hostedTestUser) { $code = Invoke-WithHostedWindowsTestUser -Project $project -TestArguments $arguments }
        elseif ($sessionShell) { $code = Invoke-WithSessionShellToken -FilePath $dotnet -ArgumentList $arguments }
        else {
            & $dotnet @arguments
            $code = $LASTEXITCODE
        }
        Write-Host "::endgroup::"
        $results.Add([ordered]@{
            Project = $project
            StartedUtc = $started.ToString('O')
            EndedUtc = [DateTimeOffset]::UtcNow.ToString('O')
            ExitCode = $code
        })
        Write-Host "Windows tests: $project exited $code"
    }
}
finally {
    Pop-Location
}

$receipt = Join-Path $EvidenceDirectory 'results.json'
$results | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath $receipt -Encoding utf8
$failed = @($results | Where-Object { $_.ExitCode -ne 0 })
if ($failed.Count) {
    throw "Windows test projects failed: $(($failed | ForEach-Object { $_.Project }) -join ', '). All project commands and the result receipt were retained."
}
