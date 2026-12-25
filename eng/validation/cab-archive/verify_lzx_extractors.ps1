param(
    [Parameter(Mandatory=$true)][string] $MatrixRoot,
    [Parameter(Mandatory=$true)][string] $CorpusRecord,
    [Parameter(Mandatory=$true)][string] $Scratch,
    [Parameter(Mandatory=$true)][string] $Output,
    [string] $Case,
    [string] $Cabinet,
    [switch] $SkipBsdtar
)

$ErrorActionPreference = 'Stop'
$workspace = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$scratchRoot = [IO.Path]::GetFullPath($Scratch).TrimEnd('\')
if (-not $scratchRoot.StartsWith($workspace + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The scratch folder must be inside this worktree.'
}
New-Item -ItemType Directory -Force -Path $scratchRoot | Out-Null
$sevenZip = 'C:\Program Files\7-Zip\7z.exe'
if (-not (Test-Path -LiteralPath $sevenZip)) { throw '7-Zip is missing.' }
$expected = @{}
foreach ($item in ((Get-Content -LiteralPath $CorpusRecord -Raw | ConvertFrom-Json).items)) {
    $expected[$item.id] = $item
}
$reports = @(Get-ChildItem -LiteralPath $MatrixRoot -Directory |
    Where-Object { -not $Case -or $_.Name -eq $Case } |
    ForEach-Object {
        $report = Join-Path $_.FullName 'report.json'
        if (Test-Path -LiteralPath $report) { Get-Item -LiteralPath $report }
    } | Sort-Object FullName)
if ($reports.Count -eq 0) { throw 'No benchmark reports matched.' }
$shell = New-Object -ComObject Shell.Application
$rows = [Collections.Generic.List[object]]::new()
$selected = if ($SkipBsdtar) { @('expand', 'extrac32', 'explorer', '7zip') } else {
    @('expand', 'extrac32', 'explorer', 'bsdtar', '7zip')
}
foreach ($reportFile in $reports) {
    $report = Get-Content -LiteralPath $reportFile.FullName -Raw | ConvertFrom-Json
    foreach ($result in $report.Results) {
        $caseName = $reportFile.Directory.Name
        $cabFolder = if ($report.Layout -eq 'solid') { 'solid' } else { $result.Items[0] }
        if ($Cabinet -and $cabFolder -ne $Cabinet) { continue }
        $cab = Join-Path (Join-Path $reportFile.Directory.FullName $cabFolder) 'filecat.cab'
        if (-not (Test-Path -LiteralPath $cab)) { throw "Missing cabinet: $cab" }
        $cabHash = (Get-FileHash -LiteralPath $cab -Algorithm SHA256).Hash.ToLowerInvariant()
        foreach ($extractor in $selected) {
            $directory = Join-Path $scratchRoot ($caseName + '-' + $cabFolder + '-' + $extractor)
            $resolved = [IO.Path]::GetFullPath($directory)
            if (-not $resolved.StartsWith($scratchRoot + '\', [StringComparison]::OrdinalIgnoreCase)) {
                throw 'An extraction folder escaped the scratch root.'
            }
            if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
            New-Item -ItemType Directory -Path $directory | Out-Null
            try {
                switch ($extractor) {
                    'expand' {
                        & "$env:SystemRoot\System32\expand.exe" '-F:*' $cab $directory *> $null
                        if ($LASTEXITCODE -ne 0) { throw "expand exited $LASTEXITCODE" }
                    }
                    'extrac32' {
                        & "$env:SystemRoot\System32\extrac32.exe" '/Y' '/E' '/L' $directory $cab *> $null
                        if ($LASTEXITCODE -ne 0) { throw "extrac32 exited $LASTEXITCODE" }
                    }
                    'bsdtar' {
                        & "$env:SystemRoot\System32\tar.exe" '-xf' $cab '-C' $directory *> $null
                        if ($LASTEXITCODE -ne 0) { throw "bsdtar exited $LASTEXITCODE" }
                    }
                    '7zip' {
                        & $sevenZip 'x' '-y' "-o$directory" $cab *> $null
                        if ($LASTEXITCODE -ne 0) { throw "7-Zip exited $LASTEXITCODE" }
                    }
                    'explorer' {
                        $source = $shell.NameSpace($cab)
                        $target = $shell.NameSpace($directory)
                        if ($null -eq $source -or $null -eq $target) { throw 'Explorer did not open the CAB namespace.' }
                        $target.CopyHere($source.Items(), 4 + 16 + 512 + 1024)
                    }
                }
                $valid = $false
                $limit = if ($extractor -eq 'explorer') { 600 } else { 20 }
                for ($attempt = 0; $attempt -lt $limit; $attempt++) {
                    try {
                        $files = @(Get-ChildItem -LiteralPath $directory -Recurse -File)
                        if ($files.Count -eq $result.Items.Count) {
                            $valid = $true
                            for ($i = 0; $i -lt $result.Items.Count; $i++) {
                                $item = $expected[$result.Items[$i]]
                                $file = if ($result.Items.Count -eq 1) { $files[0] } else {
                                    @($files | Where-Object { $_.Name -eq $item.file }) | Select-Object -First 1
                                }
                                if ($null -eq $file -or $file.Length -ne $item.bytes -or
                                    (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash -ine $item.sha256) {
                                    $valid = $false
                                    break
                                }
                            }
                        }
                    } catch [IO.IOException] { $valid = $false }
                    if ($valid) { break }
                    Start-Sleep -Milliseconds 100
                }
                if (-not $valid) {
                    $observed = @(Get-ChildItem -LiteralPath $directory -Recurse -File |
                        ForEach-Object { "$($_.Name):$($_.Length)" }) -join ', '
                    throw "Extracted bytes differ for $caseName/$cabFolder with ${extractor}: $observed"
                }
                $rows.Add([pscustomobject]@{ case = $caseName; cabinet = $cabFolder; extractor = $extractor;
                    cabinetSha256 = $cabHash; members = $result.Items.Count; result = 'passed' })
                Write-Host "PASS $caseName $cabFolder $extractor"
            } finally {
                if (Test-Path -LiteralPath $directory) { Remove-Item -LiteralPath $directory -Recurse -Force }
            }
        }
    }
}
$receipt = [ordered]@{ schema = 'filecat-cab-lzx-extractors/1'; matrixRoot = [IO.Path]::GetFullPath($MatrixRoot);
    corpusRecordSha256 = (Get-FileHash -LiteralPath $CorpusRecord -Algorithm SHA256).Hash.ToLowerInvariant();
    selectedExtractors = $selected;
    extractors = [ordered]@{ expand = (Get-Item "$env:SystemRoot\System32\expand.exe").VersionInfo.FileVersion;
        extrac32 = (Get-Item "$env:SystemRoot\System32\extrac32.exe").VersionInfo.FileVersion;
        explorer = (Get-Item "$env:SystemRoot\explorer.exe").VersionInfo.FileVersion;
        bsdtar = (& "$env:SystemRoot\System32\tar.exe" '--version' | Select-Object -First 1);
        sevenZip = (Get-Item $sevenZip).VersionInfo.FileVersion }; rows = $rows }
$receipt | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $Output -Encoding utf8
