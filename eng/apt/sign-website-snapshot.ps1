param(
    [Parameter(Mandatory)][string]$SnapshotPath,
    [string]$GpgPath = 'C:\Program Files (x86)\GnuPG\bin\gpg.exe'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Security.Cryptography.ProtectedData

$snapshot = (Get-Item -LiteralPath $SnapshotPath).FullName
$signingHome = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FileCat\AptSigning'
$protectedFile = Join-Path $signingHome 'signing-passphrase.dpapi'
$fingerprint = '72007348715FBBAC82476A5A74DC017E83E60E41'
$releases = foreach ($suite in @('trixie', 'noble', 'resolute')) {
    (Get-Item -LiteralPath (Join-Path $snapshot "dists/$suite/Release")).FullName
}

function Invoke-ArchiveGpg {
    param([string[]]$Arguments, [switch]$Unlock)

    $settings = [Diagnostics.ProcessStartInfo]::new($GpgPath)
    $settings.UseShellExecute = $false
    $settings.CreateNoWindow = $true
    $settings.RedirectStandardInput = $true
    $settings.RedirectStandardOutput = $true
    $settings.RedirectStandardError = $true
    foreach ($argument in @('--homedir', $signingHome, '--batch', '--yes', '--no-tty')) {
        $settings.ArgumentList.Add($argument)
    }
    if ($Unlock) {
        foreach ($argument in @('--pinentry-mode', 'loopback', '--passphrase-fd', '0')) {
            $settings.ArgumentList.Add($argument)
        }
    }
    foreach ($argument in $Arguments) { $settings.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($settings)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if ($Unlock) { $process.StandardInput.WriteLine($archivePassphrase) }
        $process.StandardInput.Close()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) {
            throw "GnuPG failed with exit code $($process.ExitCode): $($stderr.GetAwaiter().GetResult())"
        }
        $stdout.GetAwaiter().GetResult()
    } finally {
        $process.Dispose()
    }
}

$key = Invoke-ArchiveGpg @('--list-secret-keys', '--with-colons', $fingerprint)
if ($key -notmatch ('(?m)^fpr:::::::::' + $fingerprint + ':\r?$')) {
    throw 'The previously published FileCat archive key is unavailable.'
}
$passBytes = [Security.Cryptography.ProtectedData]::Unprotect(
    [IO.File]::ReadAllBytes($protectedFile), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
try {
    $archivePassphrase = [Convert]::ToHexString($passBytes)
} finally {
    [Array]::Clear($passBytes, 0, $passBytes.Length)
}

try {
    foreach ($release in $releases) {
        $directory = Split-Path -Parent $release
        $inline = Join-Path $directory 'InRelease'
        $detached = Join-Path $directory 'Release.gpg'
        Invoke-ArchiveGpg -Arguments @('--local-user', $fingerprint, '--digest-algo', 'SHA256', '--output',
            $inline, '--clearsign', $release) -Unlock | Out-Null
        Invoke-ArchiveGpg -Arguments @('--local-user', $fingerprint, '--digest-algo', 'SHA256', '--armor', '--output',
            $detached, '--detach-sign', $release) -Unlock | Out-Null
        foreach ($arguments in @(@('--verify', $inline), @('--verify', $detached, $release))) {
            $verified = Invoke-ArchiveGpg (@('--status-fd', '1') + $arguments)
            if ($verified -notmatch "(?m)^\[GNUPG:\] VALIDSIG $fingerprint ") {
                throw "The signature in $directory did not verify against the FileCat archive fingerprint."
            }
        }
        Write-Output "Verified signed indexes in $directory"
    }

    $keyring = Join-Path $snapshot 'filecat-archive-keyring.gpg'
    $armored = Join-Path $snapshot 'filecat-archive-keyring.asc'
    Invoke-ArchiveGpg @('--output', $keyring, '--export', $fingerprint) | Out-Null
    Invoke-ArchiveGpg @('--armor', '--output', $armored, '--export', $fingerprint) | Out-Null
} finally {
    Remove-Variable archivePassphrase
}
