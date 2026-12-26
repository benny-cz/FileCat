param([Parameter(Mandatory)][string]$InputFile)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.Security.Cryptography.ProtectedData

$file = (Get-Item -LiteralPath $InputFile).FullName
$signature = "$file.sig"
if (Test-Path -LiteralPath $signature) { throw 'The signing input already has a signature.' }
$signingHome = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FileCat\AptSigning'
$fingerprint = '72007348715FBBAC82476A5A74DC017E83E60E41'
$gpgPath = 'C:\Program Files (x86)\GnuPG\bin\gpg.exe'
$settings = [Diagnostics.ProcessStartInfo]::new($gpgPath)
$settings.UseShellExecute = $false
$settings.CreateNoWindow = $true
$settings.RedirectStandardInput = $true
foreach ($argument in @('--homedir', $signingHome, '--batch', '--no-tty', '--pinentry-mode', 'loopback',
        '--passphrase-fd', '0', '--local-user', $fingerprint, '--digest-algo', 'SHA256', '--output',
        $signature, '--detach-sign', $file)) {
    $settings.ArgumentList.Add($argument)
}

$protectedFile = Join-Path $signingHome 'signing-passphrase.dpapi'
$passBytes = [Security.Cryptography.ProtectedData]::Unprotect(
    [IO.File]::ReadAllBytes($protectedFile), $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
try {
    $process = [Diagnostics.Process]::Start($settings)
    try {
        $process.StandardInput.WriteLine([Convert]::ToHexString($passBytes))
        $process.StandardInput.Close()
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "GnuPG signing failed with exit code $($process.ExitCode)." }
    } finally { $process.Dispose() }
} finally { [Array]::Clear($passBytes, 0, $passBytes.Length) }
