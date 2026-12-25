param([string] $Stage, [string] $List, [string] $UserStore, [switch] $Catalogs, [switch] $Programs, [switch] $GuardOnly)
# One stage of the trust sandbox, as its disposable standard user at medium integrity (FileCat's trust helper itself runs
# at low integrity): an optional test certificate in this user's store, then the parity pass of the test build over the
# stage's cabinets. This user's stores are listed before and after (the checker requires them equal).
$results = 'C:\TrustResults'

function Save-UserStores([string] $name) {
    $lines = foreach ($store in 'Root', 'AuthRoot', 'CA', 'Trust', 'My', 'Disallowed', 'TrustedPublisher', 'AddressBook') {
        Get-ChildItem "Cert:\CurrentUser\$store" -ErrorAction SilentlyContinue |
            ForEach-Object { "CurrentUser\$store`t$($_.Thumbprint)`t$($_.Subject)" }
    }
    $lines | Sort-Object | Set-Content -LiteralPath (Join-Path $results "user-stores-$Stage-$name.txt") -Encoding UTF8
}

try {
    Save-UserStores 'before'
    whoami /groups | Select-String 'Mandatory Label' | Out-String |
        Set-Content -LiteralPath (Join-Path $results "integrity-$Stage.txt") -Encoding UTF8
    $added = $null
    if ($UserStore) {
        $store, $file = $UserStore -split ':'
        $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new("C:\TrustInput\$file")
        # certutil also makes a store PowerShell cannot create (AddressBook); a store that refuses this user (its
        # TrustedPublisher was refused in the sandbox) skips the stage, with the reason.
        $out = & "$env:WINDIR\System32\certutil.exe" -user -f -addstore $store "C:\TrustInput\$file" 2>&1
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path "Cert:\CurrentUser\$store\$($certificate.Thumbprint)")) {
            "certutil -user -addstore $store exit $LASTEXITCODE`r`n$($out | Out-String)" |
                Set-Content -LiteralPath (Join-Path $results "skipped-$Stage.txt") -Encoding UTF8
            Save-UserStores 'after'
            exit 0
        }
        $added = $certificate
        "added $file to CurrentUser\$store ($($added.Thumbprint))" |
            Add-Content -LiteralPath (Join-Path $results "user-$Stage.txt") -Encoding UTF8
    }
    try {
        $files = (Get-Content -LiteralPath $List | Where-Object { $_ }) -join ';'
        $method = 'A_trust_sandbox_stage_finds_the_guard_s_answer_to_be_Windows'
        if ($Catalogs) {
            $env:FILECAT_CAB_TRUST_SANDBOX_CATALOG_FILES = $files
            $method = 'A_trust_sandbox_catalog_stage_records_the_guard_s_chains_before_each_Windows_catalog_check'
        }
        elseif ($Programs) {
            $env:FILECAT_CAB_TRUST_SANDBOX_PROGRAMS = $files
            # The guard alone (V2-01 of the guard verification record): its own chain builds before a store snapshot.
            if ($GuardOnly) { $env:FILECAT_CAB_TRUST_SANDBOX_GUARD_ONLY = '1' }
            $method = 'A_trust_sandbox_program_stage_records_the_guard_and_Windows_for_signed_programs'
        }
        else { $env:FILECAT_CAB_TRUST_SANDBOX_CABS = $files }
        $env:FILECAT_CAB_TRUST_SANDBOX_OUT = Join-Path $results "answers-$Stage.txt"
        $runner = Join-Path $results "runner-$Stage.txt"
        & 'C:\Trust\build\FileCat.Platform.Windows.Tests.exe' -method "FileCat.Platform.Windows.Tests.CabinetTrustTests.$method" *> $runner
        "exit $LASTEXITCODE" | Add-Content -LiteralPath $runner
    }
    finally {
        if ($added) { & "$env:WINDIR\System32\certutil.exe" -user -delstore $store $added.Thumbprint | Out-Null }
        Save-UserStores 'after'
    }
}
catch {
    $_ | Out-String | Add-Content -LiteralPath (Join-Path $results "as-user-error-$Stage.txt") -Encoding UTF8
    exit 1
}
