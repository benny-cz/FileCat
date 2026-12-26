# Dot-source on a disposable GitHub-hosted Windows ARM64 runner. The caller still runs the high-integrity controls.
function Invoke-WithHostedWindowsTestUser {
    param([string]$Project, [string[]]$TestArguments)

    $workspace = (Get-Item -LiteralPath $env:GITHUB_WORKSPACE).FullName
    $projectDirectory = (Get-Item -LiteralPath $Project).FullName
    if (-not $IsWindows -or (Get-Location).ProviderPath -ne $workspace -or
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
        } | ConvertTo-Json -Compress
        $encoded = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($configuration))
        $childScript = @'
$ErrorActionPreference = 'Stop'
$test = ConvertFrom-Json ([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__CONFIGURATION__')))
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if ($identity.User.Value -ne $test.Sid -or [Environment]::IsPrivilegedProcess -or
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'The CI tests must run as the provisioned standard user.'
}
Write-Host 'CI test token: standard Windows logon on the hosted ARM64 VM.'
$env:GITHUB_ACTIONS = 'true'
$env:DOTNET_ROOT = Split-Path -Parent $test.DotNet
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_NOLOGO = 'true'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = 'true'
$arguments = @($test.TestArguments)
& $test.DotNet @arguments
exit $LASTEXITCODE
'@
        $childScript = $childScript.Replace('__CONFIGURATION__', $encoded)

        $start = [Diagnostics.ProcessStartInfo]::new([Environment]::ProcessPath)
        $start.UseShellExecute = $false
        $start.UserName = $name
        $start.Domain = $env:COMPUTERNAME
        $start.Password = $password
        $start.LoadUserProfile = $true
        $start.WorkingDirectory = $workspace
        $start.RedirectStandardOutput = $true
        $start.RedirectStandardError = $true
        foreach ($argument in '-NoLogo', '-NoProfile', '-NonInteractive', '-EncodedCommand',
            [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($childScript))) {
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
        icacls.exe $results /remove:g "*$sid" /Q | Out-Host
        icacls.exe $workspace /remove:g "*$sid" /Q | Out-Host
        Remove-LocalUser -SID $account.SID
        $password.Dispose()
    }
}
