<#
Installs the .NET runtime that FileCat's packages carry (FileCatServicedRuntimeVersion in Directory.Build.targets) beside
the SDK in use, so that CI's tests run on what the users get. global.json pins an SDK whose own runtime is much older, and
a framework-dependent program such as a test project runs on the newest patch it finds. Builds don't change: they take the
packages' runtime from its NuGet packs.

CI's test jobs run this after setup-dotnet. The variable it sets makes RuntimeVersionTests (Core) check which runtime a
test really runs on.
#>
param(
    # To test this script: a dotnet-install script on this machine, instead of Microsoft's.
    [string]$InstallScript
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$targets = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '../Directory.Build.targets'))
if ($targets -notmatch '<FileCatServicedRuntimeVersion>((\d+\.\d+)\.(\d+))</FileCatServicedRuntimeVersion>') {
    throw 'Directory.Build.targets does not name FileCatServicedRuntimeVersion.'
}
$version = $Matches[1]; $line = $Matches[2]; $patch = [int]$Matches[3]

# The newest installed patch of the packages' .NET, which the tests run on; -1 if there is none.
function Get-NewestPatch {
    $listed = @(dotnet --list-runtimes)
    if ($LASTEXITCODE -ne 0) { throw 'dotnet --list-runtimes failed.' }
    $newest = -1
    foreach ($text in $listed) {
        if ($text -match "^Microsoft\.NETCore\.App $([regex]::Escape($line))\.(\d+) \[") { $newest = [Math]::Max($newest, [int]$Matches[1]) }
    }
    $newest
}

if ((Get-NewestPatch) -lt $patch) {
    # <root>/sdk names the SDK's root, the only folder whose shared runtimes its programs use.
    $sdk = @(dotnet --list-sdks) | Select-Object -Last 1
    if ($sdk -notmatch ' \[(.+)\]$') { throw 'dotnet --list-sdks named no SDK.' }
    $root = Split-Path -Parent $Matches[1]
    $architecture = [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
    foreach ($text in @(dotnet --info)) { if ($text -match '^\s*Architecture:\s*(\S+)\s*$') { $architecture = $Matches[1]; break } }
    if (-not $InstallScript) {
        $name = $IsWindows ? 'dotnet-install.ps1' : 'dotnet-install.sh'
        $InstallScript = Join-Path ([IO.Directory]::CreateTempSubdirectory('filecat-dotnet-install-').FullName) $name
        # -MaximumRetryCount would not try again after a lost connection.
        for ($try = 1; ; $try++) {
            try { Invoke-WebRequest -Uri "https://dot.net/v1/$name" -OutFile $InstallScript -ConnectionTimeoutSeconds 30 -OperationTimeoutSeconds 60; break }
            catch { if ($try -eq 5) { throw }; Write-Host "Try $try to get $name failed: $($_.Exception.Message)"; Start-Sleep -Seconds (5 * $try) }
        }
    }
    # Microsoft's scripts copy straight into the root and take an existing folder for installed. .NET doesn't list this one, so a
    # canceled job left it half copied.
    $torso = Join-Path $root "shared/Microsoft.NETCore.App/$version"
    if (Test-Path -LiteralPath $torso) { Remove-Item -LiteralPath $torso -Recurse -Force }
    Write-Host "Installing the runtime that the packages ship, .NET $version ($architecture), into $root"
    # The SDK's own dotnet program stays: on Windows a build server of an earlier job may still run it.
    if ($IsWindows) {
        & ([Environment]::ProcessPath) -NoProfile -File $InstallScript -Runtime dotnet -Version $version -Architecture $architecture -InstallDir $root -NoPath -SkipNonVersionedFiles
    } else {
        bash $InstallScript --runtime dotnet --version $version --architecture $architecture --install-dir $root --no-path --skip-non-versioned-files
    }
    if ($LASTEXITCODE -ne 0) { throw "Installing .NET $version failed (exit code $LASTEXITCODE)." }
    if ((Get-NewestPatch) -lt $patch) { throw ".NET $version is still not among the installed runtimes." }
}
Write-Host "The packages ship .NET $version; tests run on .NET $line.$(Get-NewestPatch)."
if ($env:GITHUB_ENV) { Add-Content -LiteralPath $env:GITHUB_ENV -Value 'FILECAT_REQUIRE_SHIPPED_RUNTIME=1' }
