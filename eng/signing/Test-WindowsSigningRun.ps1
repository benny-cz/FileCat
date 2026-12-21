<# Verify the signed package inventory, then test each product whose Setup can run natively on this host. #>
param(
    [Parameter(Mandatory)][string]$WorkDirectory,
    [switch]$CheckRevocation,
    [switch]$PrivateIdentity
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$run = Get-Content -LiteralPath (Join-Path $WorkDirectory 'run.json') -Raw | ConvertFrom-Json
$artifacts = Join-Path $WorkDirectory 'artifacts'
$version = ($run.Version -split '-')[0]
$products = if ($run.CandidateRef -and [version]$run.ProductVersion -le [version]'1.1.1') { @('Desktop') } else { @('Desktop', 'Terminal') }
$installedRuntime = 'win-' + [Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString().ToLowerInvariant()
$installers = foreach ($runtime in $run.Runtimes) {
    foreach ($product in $products) {
        $name = if ($product -eq 'Terminal') { "filecat-tui-$version-$runtime-setup.exe" } else { "FileCat-$version-$runtime-setup.exe" }
        $match = @($run.Outputs.Installers | Where-Object { (Split-Path -Leaf $_) -ceq $name })
        if ($match.Count -ne 1) { throw "Expected exactly one signed $name." }
        $receiptKey = if ($product -eq 'Terminal') { "terminal-$runtime" } else { $runtime }
        $receipt = Get-Content -LiteralPath (Join-Path $run.InnoReceipts "installer-$receiptKey.json") -Raw | ConvertFrom-Json
        if ($receipt.Product -cne $product -or $receipt.Architecture -cne $runtime.Substring(4) -or
            $receipt.Output.SHA256 -cne (Get-FileHash -LiteralPath $match[0]).Hash.ToLowerInvariant()) {
            throw "The signed $name differs from its compiler receipt."
        }
        $kind = if ($product -eq 'Terminal') { 'terminal-setup-payload' } else { 'setup-payload' }
        $sboms = @(Get-ChildItem -LiteralPath $artifacts -File -Filter "sbom-$version*-$runtime-$kind.spdx.json")
        if ($sboms.Count -ne 1) { throw "Expected exactly one SBOM for $name." }
        [pscustomobject]@{ Runtime = $runtime; Product = $product; Path = $match[0]; Sbom = $sboms[0].FullName }
    }
}
if (@($installers).Count -ne @($run.Outputs.Installers).Count) { throw 'The signed installer inventory has unexpected files.' }
$verify = @{
    ExpectedSignerSha256 = $run.ExpectedSignerSHA256
    SigningManifest = @($run.Runtimes | ForEach-Object { Join-Path $artifacts "signing/$_/signed-outputs.json" })
    CheckRevocation = $CheckRevocation.IsPresent
    PrivateIdentity = $PrivateIdentity.IsPresent
}
if ($run.TrustedRootFile) { $verify.TrustedRootFile = $run.TrustedRootFile }
$verifyScript = Join-Path $PSScriptRoot 'Test-WindowsSignatures.ps1'
& $verifyScript @verify -Path (@($run.Outputs.Payload) + @($run.Outputs.Zips) + @($installers.Path)) `
    -ReportPath (Join-Path $WorkDirectory 'verification.json')
foreach ($setup in @($installers | Where-Object Runtime -ceq $installedRuntime)) {
    $receiptName = "verification-$($setup.Product.ToLowerInvariant())-$($setup.Runtime).json"
    & $verifyScript @verify -Path $setup.Path -Installer $setup.Path -InstallerSbom $setup.Sbom `
        -ReportPath (Join-Path $WorkDirectory $receiptName)
}
