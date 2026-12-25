$ErrorActionPreference = 'Stop'
# Runs at logon in the trust sandbox (Start-TrustSandbox.ps1), as the sandbox's administrator. Each stage puts test
# certificates into stores, runs one parity pass as a disposable standard user at medium integrity (FileCat's trust helper
# itself runs at low integrity; the pass makes the guard's and Windows' calls in the test process), removes the
# certificates, and saves the stage's CAPI2 operational log and the machine's stores. Every certificate is a fixture's own
# self-signed test certificate, which no root program lists.
$results = 'C:\TrustResults'
$inputs = 'C:\TrustInput'
$log = Join-Path $results 'bootstrap.log'
$status = 'FAIL'
$stage = 'boot'

function Write-Log([string] $message) {
    Add-Content -LiteralPath $log -Value ('{0:o} {1}' -f (Get-Date).ToUniversalTime(), $message) -Encoding UTF8
}

function Save-Capi([string] $name) {
    & "$env:WINDIR\System32\wevtutil.exe" qe Microsoft-Windows-CAPI2/Operational /f:xml |
        Set-Content -LiteralPath (Join-Path $results "capi2-$name.xml") -Encoding UTF8
    if ($LASTEXITCODE -ne 0) { throw "wevtutil qe failed for $name`: $LASTEXITCODE" }
    & "$env:WINDIR\System32\wevtutil.exe" cl Microsoft-Windows-CAPI2/Operational
    if ($LASTEXITCODE -ne 0) { throw "wevtutil cl failed for $name`: $LASTEXITCODE" }
}

# The test process's CAPI2 events of chain builds (10 start, 11 end) and of WinVerifyTrust (80, 81).
function Measure-Capi {
    $xml = & "$env:WINDIR\System32\wevtutil.exe" qe Microsoft-Windows-CAPI2/Operational `
        /q:"*[System[(EventID=10 or EventID=11 or EventID=80 or EventID=81)]]" /f:xml
    if ($LASTEXITCODE -ne 0) { throw "wevtutil query failed: $LASTEXITCODE" }
    $counts = @{ CertGetCertificateChainStart = 0; CertGetCertificateChain = 0; WinVerifyTrustStart = 0; WinVerifyTrust = 0 }
    foreach ($match in [regex]::Matches(($xml -join "`n"), "<UserData><(\w+)[ >](?:(?!</UserData>).)*?ProcessName='([^']*)'", 'Singleline')) {
        if ($match.Groups[2].Value -eq 'FileCat.Platform.Windows.Tests.exe' -and $counts.ContainsKey($match.Groups[1].Value)) {
            $counts[$match.Groups[1].Value]++
        }
    }
    $counts
}

# CAPI2 delivers events after the calls return (run 9 to 11 lost the last events of a stage, V2-03 of the guard
# verification): before the log is saved, wait until every start has its end and Windows' calls cover the stage's rows.
function Wait-Capi([string] $name, [int] $rows) {
    $deadline = (Get-Date).AddSeconds(120)
    do {
        $counts = Measure-Capi
        $complete = $counts.WinVerifyTrust -eq $counts.WinVerifyTrustStart -and $counts.WinVerifyTrust -ge $rows -and
            $counts.CertGetCertificateChain -eq $counts.CertGetCertificateChainStart
        if (-not $complete) { Start-Sleep -Seconds 2 }
    } until ($complete -or (Get-Date) -gt $deadline)
    ($counts.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)`t$($_.Value)" }) + "rows`t$rows" |
        Set-Content -LiteralPath (Join-Path $results "capi2-counts-$name.txt") -Encoding UTF8
    if (-not $complete) { "incomplete after 120 seconds" | Set-Content -LiteralPath (Join-Path $results "capi2-incomplete-$name.txt") -Encoding UTF8 }
}

function Save-Stores([string] $name) {
    $lines = foreach ($store in 'Root', 'AuthRoot', 'CA', 'Trust', 'My', 'Disallowed', 'TrustedPublisher', 'AddressBook') {
        # A store nothing has created yet (AddressBook in a fresh sandbox) lists nothing.
        if (Test-Path "Cert:\LocalMachine\$store") {
            Get-ChildItem "Cert:\LocalMachine\$store" | ForEach-Object { "LocalMachine\$store`t$($_.Thumbprint)`t$($_.Subject)" }
        }
    }
    $lines | Sort-Object | Set-Content -LiteralPath (Join-Path $results "stores-$name.txt") -Encoding UTF8
}

# A stage: machine stores as "Store:file.cer" separated by commas, a user store the same way (one), and the cabinets.
# With -Optional, a stage whose certificates cannot be added is skipped (skipped-<stage>.txt says why) instead of
# failing the run: the sandbox's administrator was denied the machine's My store.
function Invoke-Stage($credential, [string] $name, [string] $machine, [string] $user, [string[]] $cabs, [switch] $Catalogs,
    [switch] $Optional, [switch] $Programs, [switch] $GuardOnly) {
    $script:stage = $name
    & "$env:WINDIR\System32\wevtutil.exe" cl Microsoft-Windows-CAPI2/Operational
    if ($LASTEXITCODE -ne 0) { throw "wevtutil cl failed before $name`: $LASTEXITCODE" }
    $added = @()
    try {
        foreach ($entry in ($machine -split ',' | Where-Object { $_ })) {
            $store, $file = $entry -split ':'
            try {
                if (-not (Test-Path "Cert:\LocalMachine\$store")) { New-Item -Path "Cert:\LocalMachine\$store" | Out-Null }
                $certificate = Import-Certificate -FilePath (Join-Path $inputs $file) -CertStoreLocation "Cert:\LocalMachine\$store"
            }
            catch {
                if (-not $Optional) { throw }
                $_ | Out-String | Set-Content -LiteralPath (Join-Path $results "skipped-$name.txt") -Encoding UTF8
                Write-Log "stage $name skipped: $file could not be added to LocalMachine\$store"
                return
            }
            $added += "Cert:\LocalMachine\$store\$($certificate.Thumbprint)"
            Write-Log "stage $name added $file to LocalMachine\$store ($($certificate.Thumbprint))"
        }
        $list = Join-Path $results "cabs-$name.txt"
        $cabs | ForEach-Object { if ([IO.Path]::IsPathRooted($_)) { $_ } else { "C:\Trust\cabs\$_" } } |
            Set-Content -LiteralPath $list -Encoding UTF8
        $arguments = "-NoProfile -ExecutionPolicy Bypass -File C:\TrustScripts\as-user.ps1 -Stage $name -List `"$list`" -UserStore `"$user`""
        if ($Catalogs) { $arguments += ' -Catalogs' }
        if ($Programs) { $arguments += ' -Programs' }
        if ($GuardOnly) { $arguments += ' -GuardOnly' }
        $process = Start-Process -FilePath "$env:WINDIR\System32\WindowsPowerShell\v1.0\powershell.exe" -ArgumentList $arguments `
            -Credential $credential -WorkingDirectory 'C:\Trust' -WindowStyle Hidden -Wait -PassThru
        Write-Log "stage $name exit=$($process.ExitCode)"
    }
    finally {
        foreach ($path in $added) { Remove-Item -LiteralPath $path; Write-Log "stage $name removed $path" }
        # Windows was asked once per row of a cabinet or program stage, once per asked row of the catalog stage, and never in
        # a stage of the guard alone.
        $answers = Join-Path $results "answers-$name.txt"
        $rows = if ($GuardOnly -or -not (Test-Path -LiteralPath $answers)) { 0 } else {
            @(Get-Content -LiteralPath $answers | Where-Object { $_ -and (-not $Catalogs -or $_ -match "`tasked`t") }).Count
        }
        Wait-Capi $name $rows
        Save-Capi $name
        Save-Stores $name
    }
}

try {
    Write-Log 'started'
    [Environment]::OSVersion.VersionString | Set-Content -LiteralPath (Join-Path $results 'os.txt') -Encoding UTF8
    Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion' | Select-Object CurrentBuild, UBR, DisplayVersion |
        Out-String | Add-Content -LiteralPath (Join-Path $results 'os.txt') -Encoding UTF8

    $stage = 'copy'
    foreach ($copy in @(('C:\TrustRuntime', 'C:\Program Files\dotnet'), ('C:\TrustBuild', 'C:\Trust\build'),
                        ((Join-Path $inputs 'cabs'), 'C:\Trust\cabs'))) {
        & "$env:WINDIR\System32\robocopy.exe" $copy[0] $copy[1] /E /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "copy of $($copy[0]) failed: $LASTEXITCODE" }
    }

    $stage = 'user'
    $user = 'trustuser'
    $password = [guid]::NewGuid().ToString('N').Substring(0, 10) + 'aA1!'
    & "$env:WINDIR\System32\net.exe" user $user $password /add *> (Join-Path $results 'user.log')
    if ($LASTEXITCODE -ne 0) { throw 'could not create the standard user' }
    $credential = New-Object System.Management.Automation.PSCredential(".\$user", (ConvertTo-SecureString $password -AsPlainText -Force))
    & "$env:WINDIR\System32\wevtutil.exe" sl Microsoft-Windows-CAPI2/Operational /e:true /ms:209715200
    # A first start of the test build, whose stage test skips without its variables: Windows checks the signatures of
    # the build's signed third-party assemblies when they first load, which may add a root to AuthRoot (seen in the first
    # run: xUnit's). That happens here, before the first snapshot, so that the stages' snapshots show only their own.
    $stage = 'warm-up'
    $warmUp = Join-Path $results 'runner-warm-up.txt'
    & 'C:\Trust\build\FileCat.Platform.Windows.Tests.exe' -method `
        'FileCat.Platform.Windows.Tests.CabinetTrustTests.A_trust_sandbox_stage_finds_the_guard_s_answer_to_be_Windows' *> $warmUp
    Wait-Capi 'warm-up' 0
    Save-Capi 'warm-up'
    Save-Stores '0-initial'

    # The program experiment (the guard review's question 2), when Start-TrustSandbox.ps1 was given programs: only its
    # stages run, and Windows is asked about each program also where the guard would keep it from being asked, so the
    # store snapshots show whether Windows added a root; with each given root installed in turn, then with none. Before
    # any of Windows' checks, the guard alone in each of those configurations (V2-01 of the guard verification record:
    # its own builds, with their flags, before a snapshot). Given CA certificates (Start-TrustSandbox.ps1 -ProgramCAs) are
    # put into the machine's CA store and the first into the user's, with every given root installed, in stages of their
    # own: the guard alone, then Windows, before the other configurations (a cross-certificate outside the bags).
    if (Test-Path -LiteralPath (Join-Path $inputs 'programs')) {
        & "$env:WINDIR\System32\robocopy.exe" (Join-Path $inputs 'programs') 'C:\Trust\programs' /E /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "copy of the programs failed: $LASTEXITCODE" }
        $programs = @(Get-ChildItem 'C:\Trust\programs' -File | Sort-Object Name | ForEach-Object { $_.FullName })
        $roots = @(Get-ChildItem (Join-Path $inputs 'program-roots') -Filter '*.cer' -ErrorAction SilentlyContinue | Sort-Object Name)
        $cas = @(Get-ChildItem (Join-Path $inputs 'program-cas') -Filter '*.cer' -ErrorAction SilentlyContinue | Sort-Object Name)
        $withCas = (@($roots | ForEach-Object { "Root:program-roots\$($_.Name)" }) + @($cas | ForEach-Object { "CA:program-cas\$($_.Name)" })) -join ','
        $userCa = if ($cas) { "CA:program-cas\$($cas[0].Name)" } else { '' }
        foreach ($root in $roots) {
            Invoke-Stage $credential "g01-programs-root-$($root.BaseName)" "Root:program-roots\$($root.Name)" '' $programs -Programs -GuardOnly
        }
        if ($cas) { Invoke-Stage $credential 'g02-programs-ca' $withCas $userCa $programs -Programs -GuardOnly }
        Invoke-Stage $credential 'g03-programs' '' '' $programs -Programs -GuardOnly
        if ($cas) { Invoke-Stage $credential 'p00-programs-ca' $withCas $userCa $programs -Programs }
        # Each given root first: a root Windows adds in one stage stays for the stages after it.
        foreach ($root in $roots) {
            Invoke-Stage $credential "p01-programs-root-$($root.BaseName)" "Root:program-roots\$($root.Name)" '' $programs -Programs
        }
        Invoke-Stage $credential 'p02-programs' '' '' $programs -Programs
        Save-Stores '9-final'
        $status = 'PASS'
        return
    }

    $all = @(Get-ChildItem 'C:\Trust\cabs' -Filter '*.cab' | Sort-Object Name | ForEach-Object { $_.Name })
    $stamps = @('cs-valid.cab', 'tok-valid.cab', 'both-valid.cab', 'cs-without-time.cab', 'cs-valid-tok-placeholder.cab',
        'tok-first-placeholder-cs-valid.cab', 'tok-valid-cs-placeholder.cab', 'cs-no-certificate.cab', 'tok-no-certificate.cab',
        'two-tok-valid.cab', 'no-certificate-unrelated-tok-valid.cab', 'no-certificate-unrelated-tok-no-certificate.cab')
    Invoke-Stage $credential 's00-none' '' '' $all
    Invoke-Stage $credential 's01-root-signer' 'Root:signer.cer' '' $all
    Invoke-Stage $credential 's02-root-signer-second' 'Root:signer.cer,Root:second.cer' '' $all
    Invoke-Stage $credential 's03-root-second' 'Root:second.cer' '' $all
    Invoke-Stage $credential 's04-root-signer-countersigner' 'Root:signer.cer,Root:countersigner.cer' '' $all
    Invoke-Stage $credential 's05-root-signer-stamper' 'Root:signer.cer,Root:stamper.cer' '' $all
    Invoke-Stage $credential 's06-root-all' 'Root:signer.cer,Root:second.cer,Root:countersigner.cer,Root:stamper.cer' '' $all
    Invoke-Stage $credential 's07-ca-signer' 'CA:signer.cer' '' $all
    Invoke-Stage $credential 's08-my-signer' '' 'My:signer.cer' $all
    Invoke-Stage $credential 's09-trust-signer' 'Trust:signer.cer' '' $all
    Invoke-Stage $credential 's10-root-signer-ca-second' 'Root:signer.cer,CA:second.cer' '' $all
    Invoke-Stage $credential 's11-root-signer-ca-stamps' 'Root:signer.cer,CA:countersigner.cer,CA:stamper.cer' '' $stamps
    Invoke-Stage $credential 's12-root-signer-my-stamper' 'Root:signer.cer' 'My:stamper.cer' $stamps
    Invoke-Stage $credential 's13-root-signer-ca-unrelated' 'Root:signer.cer,CA:unrelated.cer' '' $all
    # Two countersignatures (the guard review's G-03): each countersigner's root missing in turn, the other's installed.
    $two = @(Get-ChildItem 'C:\Trust\cabs' -Filter 'two-cs-*.cab' | Sort-Object Name | ForEach-Object { $_.Name })
    Invoke-Stage $credential 's14-root-signer-both-countersigners' 'Root:signer.cer,Root:countersigner.cer,Root:second-countersigner.cer' '' $two
    Invoke-Stage $credential 's15-root-signer-first-countersigner' 'Root:signer.cer,Root:countersigner.cer' '' $two
    Invoke-Stage $credential 's16-root-signer-second-countersigner' 'Root:signer.cer,Root:second-countersigner.cer' '' $two
    # Negative controls (the guard review's question 3): the signer's certificate only in a store that is none of the
    # signer stores, where Windows should not find it (the user's TrustedPublisher and AddressBook; the machine's My and
    # TrustedPublisher at the end, where the sandbox's administrator was denied them); and the signer distrusted (the
    # user's Disallowed) under its installed root.
    $missing = @(Get-ChildItem 'C:\Trust\cabs' -Filter '*no-certificate*.cab' | Sort-Object Name | ForEach-Object { $_.Name })
    Invoke-Stage $credential 's18-user-trustedpublisher-signer' '' 'TrustedPublisher:signer.cer' $missing
    Invoke-Stage $credential 's19-user-addressbook-signer' '' 'AddressBook:signer.cer' $missing
    Invoke-Stage $credential 's20-root-signer-user-disallowed' 'Root:signer.cer' 'Disallowed:signer.cer' $all
    # The catalog check (the guard review's question 4): system files that Windows' catalogs list, Microsoft's own roots.
    $system = "$env:WINDIR\System32"
    $catalogFiles = @('notepad.exe', 'kernel32.dll', 'ntdll.dll', 'cmd.exe', 'calc.exe', 'regedit.exe', 'write.exe',
        'drivers\ntfs.sys', 'drivers\tcpip.sys', 'drivers\usbhub3.sys') | ForEach-Object { Join-Path $system $_ } |
        Where-Object { Test-Path -LiteralPath $_ }
    Invoke-Stage $credential 's21-catalogs' '' '' $catalogFiles -Catalogs
    Invoke-Stage $credential 's22-machine-my-signer' 'My:signer.cer' '' $missing -Optional
    Invoke-Stage $credential 's23-machine-trustedpublisher-signer' 'TrustedPublisher:signer.cer' '' $missing -Optional
    Save-Stores '9-final'
    $status = 'PASS'
}
catch {
    $_ | Out-String | Set-Content -LiteralPath (Join-Path $results 'bootstrap-error.txt') -Encoding UTF8
}
finally {
    @{ Status = $status; Stage = $stage; CompletedUtc = (Get-Date).ToUniversalTime().ToString('o') } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $results 'bootstrap-status.json') -Encoding UTF8
}
