<# Compiles the installer with verified tool inputs and retains its recipe/output identity. #>
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [ValidateSet('x64', 'arm64')][string]$Architecture = 'x64',
    [ValidateSet('Desktop', 'Terminal')][string]$Product = 'Desktop',
    [Parameter(Mandatory)][string]$CompilerRoot,
    [Parameter(Mandatory)][string]$ReceiptDirectory,
    [ValidatePattern('^[0-9a-f]{40}$')][string]$SourceCommit = $env:GITHUB_SHA,
    # The folder eng/publish.ps1 wrote the payload and its SBOMs to (its -ArtifactDirectory); artifacts/ by default.
    [string]$ArtifactDirectory,
    # Signs Setup and its uninstaller while compiling, with the identity eng/signing/Invoke-Jsign.ps1 is configured for.
    [switch]$Sign
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$artifacts = if ([string]::IsNullOrWhiteSpace($ArtifactDirectory)) { Join-Path $repo 'artifacts' } else { [IO.Path]::GetFullPath($ArtifactDirectory) }
$terminal = $Product -eq 'Terminal'
$recipe = Join-Path $PSScriptRoot $(if ($terminal) { 'installer/FileCatTerminal.iss' } else { 'installer/FileCat.iss' })
$rid = "win-$Architecture"
$publish = Join-Path $artifacts $(if ($terminal) { "publish/$rid-terminal" } else { "publish/$rid" })
# The texts of Setup, which the script that built the payload wrote beside it. Nothing that was built runs here.
$texts = Join-Path $artifacts $(if ($terminal) { 'publish/setup-text-terminal' } else { 'publish/setup-text-desktop' })
$output = Join-Path $artifacts $(if ($terminal) { "filecat-tui-$Version-$rid-setup.exe" } else { "FileCat-$Version-$rid-setup.exe" })
$receiptKey = if ($terminal) { "terminal-$rid" } else { $rid }
function RepoPath([string]$Path) {
    if ($Path.StartsWith($repo + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { $Path.Substring($repo.Length + 1).Replace('\', '/') } else { $Path.Replace('\', '/') }
}
if (Test-Path -LiteralPath $output) { throw 'Installer output already exists; use a clean package workspace.' }
if (-not (Test-Path -LiteralPath $ReceiptDirectory -PathType Container)) { throw 'Compiler receipt directory is missing.' }
$compiler = & (Join-Path $PSScriptRoot 'Assert-InnoSetupCompiler.ps1') -ToolRoot $CompilerRoot
function InputInventory {
    $files = @(Get-ChildItem -LiteralPath $publish -Recurse -File)
    if (-not $files.Count) { throw 'Published installer payload is missing.' }
    $textFiles = @(if (Test-Path -LiteralPath $texts -PathType Container) { Get-ChildItem -LiteralPath $texts -Recurse -File })
    if (-not $textFiles.Count) { throw "The texts of the installer are missing in $texts; build the payload again." }
    $files += $textFiles
    $files += @(Get-Item -LiteralPath $recipe, (Join-Path $repo 'LICENSE'),
        (Join-Path $repo 'src/FileCat.App/Assets/filecat.ico'), (Join-Path $PSScriptRoot 'installer/licenses/InnoSetup-6.7.1.txt'))
    @($files | Sort-Object FullName | ForEach-Object {
        [pscustomobject]@{
            Path = RepoPath $_.FullName
            Bytes = $_.Length
            SHA256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        }
    })
}
$before = InputInventory
# The installer packages exactly the payload its setup SBOM describes, from the folder publish.ps1 wrote, into that folder.
$kind = if ($terminal) { 'terminal-setup-payload' } else { 'setup-payload' }
$sboms = @(Get-ChildItem -LiteralPath $artifacts -File -Filter "sbom-$Version*-$rid-$kind.spdx.json")
if ($sboms.Count -ne 1) { throw "Expected one setup SBOM for $Version win-$Architecture in $artifacts; found $($sboms.Count)." }
$sbomCheck = & (Join-Path $PSScriptRoot 'Assert-SetupPayloadMatchesSbom.ps1') -Payload $publish -Sbom $sboms[0].FullName
$signArguments = ''
$signedUninstallers = $null
if ($Sign) {
    # Inno Setup signs its uninstaller once and caches that signature in this folder for later builds; Setup applies it
    # when it writes unins000.exe. A fresh folder per build means a signature by another identity (a dry run's test
    # certificate, say) is never reused.
    $signedUninstallers = Join-Path $artifacts "signing/$receiptKey-uninstaller"
    if (Test-Path -LiteralPath $signedUninstallers) { throw 'The signed-uninstaller folder already exists; use a clean package workspace.' }
    [void][IO.Directory]::CreateDirectory($signedUninstallers)
    # Inno Setup replaces $q with a quote and $f with the quoted file to sign.
    $signTool = 'filecat=$q' + (Get-Process -Id $PID).Path + '$q -NoLogo -NoProfile -NonInteractive -File $q' +
        (Join-Path $PSScriptRoot 'signing/Invoke-Jsign.ps1') + '$q $f'
    $signArguments = ' "/DSignToolName=filecat" "/DSignedUninstallerDir=' + $signedUninstallers + '" "/S' + $signTool + '"'
}
$arguments = '"/DAppVersion=' + $Version + '" "/DArch=' + $Architecture + '" "/DPayloadDir=' + $publish + '" "/DTextDir=' + $texts + '" "/O' + $artifacts + '"' + $signArguments + ' "' + $recipe + '"'
$start = [Diagnostics.ProcessStartInfo]::new($compiler.Executable)
$start.Arguments = $arguments
$start.WorkingDirectory = $repo
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$child = [Diagnostics.Process]::new()
$child.StartInfo = $start
[void]$child.Start()
$stdout = $child.StandardOutput.ReadToEndAsync()
$stderr = $child.StandardError.ReadToEndAsync()
$timedOut = -not $child.WaitForExit(600000)
if ($timedOut) { $child.Kill(); $child.WaitForExit() }
$exitCode = $child.ExitCode
$child.Dispose()
$outText = $stdout.GetAwaiter().GetResult()
$errText = $stderr.GetAwaiter().GetResult()
[IO.File]::WriteAllText((Join-Path $ReceiptDirectory "compile-$receiptKey.log"), $outText)
[IO.File]::WriteAllText((Join-Path $ReceiptDirectory "compile-$receiptKey-stderr.log"), $errText)
$after = InputInventory
$unchanged = ($before | ConvertTo-Json -Depth 4 -Compress) -ceq ($after | ConvertTo-Json -Depth 4 -Compress)
$compilerAfter = & (Join-Path $PSScriptRoot 'Assert-InnoSetupCompiler.ps1') -ToolRoot $CompilerRoot
$outputPin = $null
$outputSigner = $null
if (Test-Path -LiteralPath $output) {
    $outputPin = [ordered]@{ Path = RepoPath $output; Bytes = (Get-Item -LiteralPath $output).Length
        SHA256 = (Get-FileHash -LiteralPath $output -Algorithm SHA256).Hash.ToLowerInvariant() }
    $outputSigner = (Get-AuthenticodeSignature -LiteralPath $output).SignerCertificate
}
$receipt = [ordered]@{
    UTC = [DateTime]::UtcNow.ToString('o'); SourceCommit = $SourceCommit; Version = $Version; Architecture = $Architecture; Product = $Product
    Arguments = $arguments; CompilerSHA256 = (Get-FileHash -LiteralPath $compiler.Executable -Algorithm SHA256).Hash.ToLowerInvariant()
    CompilerVersion = $compiler.Version; CompilerManifestSHA256 = $compiler.ManifestSHA256
    FrozenFilesVerifiedBeforeAndAfter = $compilerAfter.FilesVerified; Inputs = $before; InputsUnchanged = $unchanged
    SetupSbom = RepoPath $sbomCheck.Sbom; PayloadMatchesSetupSbom = $true
    ExitCode = $exitCode; TimedOut = $timedOut; Output = $outputPin
    Signed = $Sign.IsPresent; SignedUninstallerDirectory = if ($signedUninstallers) { RepoPath $signedUninstallers }
    OutputSignerSHA256 = if ($outputSigner) { $outputSigner.GetCertHashString([Security.Cryptography.HashAlgorithmName]::SHA256) }
}
[IO.File]::WriteAllText((Join-Path $ReceiptDirectory "installer-$receiptKey.json"), ($receipt | ConvertTo-Json -Depth 7))
Write-Host $outText
if ($errText) { Write-Host $errText }
if ($timedOut -or $exitCode -ne 0 -or -not $outputPin -or -not $unchanged) { throw 'Pinned installer compilation or input verification failed; receipt retained.' }
# The compiler only warns of a message that a language lacks or that it does not know, and goes on with the English one.
$messageWarnings = @($outText -split '\r?\n' | Where-Object { $_ -match '^\s*warning: .*\bmessages?\b' })
if ($messageWarnings.Count) { throw 'The texts of the installer do not fit this compiler; receipt retained. ' + ($messageWarnings -join ' ') }
# Full verification is eng/signing/Test-WindowsSignatures.ps1; this only refuses a -Sign build that came out unsigned.
if ($Sign -and -not $outputSigner) { throw 'The installer was compiled with -Sign but carries no signature; receipt retained.' }
[pscustomobject]@{ Path = $output; SHA256 = $outputPin.SHA256; Bytes = $outputPin.Bytes; SignedUninstallerDirectory = $signedUninstallers }
