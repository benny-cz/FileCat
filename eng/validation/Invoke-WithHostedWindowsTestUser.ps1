# Dot-source on a disposable GitHub-hosted Windows runner. The caller runs the high-integrity controls separately.
function Test-HostedWindowsTestUser {
    return $IsWindows -and $env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted'
}

function Invoke-WithHostedWindowsTestUser {
    param([string]$Project, [string[]]$TestArguments)

    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE).FullName
    $item = Get-Item -LiteralPath $Project
    $projectDirectory = if ($item.PSIsContainer) { $item.FullName } else { $item.DirectoryName }
    if (-not (Test-HostedWindowsTestUser) -or (Get-Location).ProviderPath -ne $workspace -or
        -not $projectDirectory.StartsWith($workspace + '\tests\', [StringComparison]::OrdinalIgnoreCase)) {
        throw 'The hosted Windows test account requires a test project in the runner checkout.'
    }

    $results = Join-Path $projectDirectory 'TestResults'
    New-Item -ItemType Directory -Path $results -Force | Out-Null
    $dotnet = (Get-Command dotnet -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $name = 'fcTest_' + [guid]::NewGuid().ToString('N').Substring(0, 10)
    $password = ConvertTo-SecureString ([guid]::NewGuid().ToString('N') + 'Aa1!') -AsPlainText -Force
    $account = New-LocalUser -Name $name -Password $password -Description 'Disposable FileCat CI standard user'
    $sid = $account.SID.Value
    $scriptPath = Join-Path $results "$name.ps1"
    $configurationPath = Join-Path $results "$name.json"

    try {
        Add-LocalGroupMember -SID 'S-1-5-32-545' -Member $account
        icacls.exe $workspace /grant "*${sid}:(OI)(CI)RX" /Q | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Could not grant the test account read access to the runner checkout.' }
        icacls.exe $results /grant "*${sid}:(OI)(CI)M" /Q | Out-Host
        if ($LASTEXITCODE -ne 0) { throw 'Could not grant the test account write access to its test results.' }

        $configuration = @{
            DotNet = $dotnet
            TestArguments = $TestArguments + @('--results-directory', $results)
            Sid = $sid
            UiLanguage = $env:FILECAT_UI_LANGUAGE
            RequireShippedRuntime = $env:FILECAT_REQUIRE_SHIPPED_RUNTIME
            Python = if ($env:FILECAT_PYTHON) { $env:FILECAT_PYTHON } else {
                (Get-Command python -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1).Source
            }
        } | ConvertTo-Json -Compress
        Set-Content -LiteralPath $configurationPath -Value $configuration -Encoding utf8
        # CreateProcessWithLogonW limits the command line to 1,024 characters. Keep test filters in the config file.
        $childScript = @'
param([string]$ConfigurationPath)
$ErrorActionPreference = 'Stop'
$test = Get-Content -LiteralPath $ConfigurationPath -Raw | ConvertFrom-Json
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if ($identity.User.Value -ne $test.Sid -or [Environment]::IsPrivilegedProcess -or
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'The CI tests must run as the provisioned standard user.'
}
Write-Host 'CI test token: standard Windows logon on the hosted VM.'
$env:GITHUB_ACTIONS = 'true'
$env:DOTNET_ROOT = Split-Path -Parent $test.DotNet
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_NOLOGO = 'true'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
$env:AVALONIA_TELEMETRY_OPTOUT = '1'
$env:FILECAT_UI_LANGUAGE = $test.UiLanguage
$env:FILECAT_REQUIRE_SHIPPED_RUNTIME = $test.RequireShippedRuntime
$env:FILECAT_PYTHON = $test.Python
$arguments = @($test.TestArguments)
& $test.DotNet @arguments
exit $LASTEXITCODE
'@
        Set-Content -LiteralPath $scriptPath -Value $childScript -Encoding utf8

        $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
        $start.UseShellExecute = $false
        $start.UserName = $name
        $start.Domain = $env:COMPUTERNAME
        $start.Password = $password
        $start.LoadUserProfile = $true
        $start.WorkingDirectory = $workspace
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($argument in '-NoLogo', '-NoProfile', '-NonInteractive', '-File', $scriptPath,
            '-ConfigurationPath', $configurationPath) {
            $start.ArgumentList.Add($argument)
        }

        $process = [Diagnostics.Process]::Start($start)
        try {
            $stdout = $process.StandardOutput.ReadToEndAsync()
            $stderr = $process.StandardError.ReadToEndAsync()
            $process.WaitForExit()
            [Console]::Out.Write($stdout.GetAwaiter().GetResult())
            [Console]::Error.Write($stderr.GetAwaiter().GetResult())
            return $process.ExitCode
        }
        finally { $process.Dispose() }
    }
    finally {
        Remove-Item -LiteralPath $scriptPath, $configurationPath -Force -ErrorAction SilentlyContinue
        icacls.exe $results /remove:g "*$sid" /Q | Out-Host
        icacls.exe $workspace /remove:g "*$sid" /Q | Out-Host
        Remove-LocalUser -SID $account.SID
        $password.Dispose()
    }
}
