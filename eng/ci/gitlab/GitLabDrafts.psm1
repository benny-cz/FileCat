<#
.SYNOPSIS
  Private drafts in a GitLab project's generic package registry, for FileCat's release scripts when they run on GitLab
  CI through eng/ci/gitlab/run_github_job.py (FILECAT_CI_PROVIDER=gitlab).
.DESCRIPTION
  On GitHub a draft release holds a candidate's files privately. On GitLab the same files go into a version of a generic
  package in the (private) project: package <Package>, version <Version>, one package file per asset. The job token
  reaches these functions as GH_TOKEN, because the workflows pass `github.token` / `secrets.GITHUB_TOKEN` there and the
  GitLab runner maps those to CI_JOB_TOKEN. Nothing is ever overwritten: an existing file of the same name is an error.
  An upload that gets no answer is checked patiently, and made again only while the draft does not hold the file.
#>
Set-StrictMode -Version Latest

# An upload to a draft that gets no answer may still have been stored, and a stored file is never uploaded again. So the
# draft is checked first, patiently: a network loss between a runner and GitLab can last minutes (about 95 s once, in a
# candidate's signing job). The checks wait these seconds before each try, about four minutes in all, as the gh-release
# emulation of run_github_job.py does; tests set FCGH_UPLOAD_RETRY_DELAYS to zeros. Only while the draft does not hold
# the file is it uploaded again, up to $UploadAttempts uploads in all.
$script:UploadRetryDelays = '5,10,20,40,60,60,60'
$script:UploadAttempts = 3

function Get-FileCatGitLabRetryDelays {
    $text = if ($env:FCGH_UPLOAD_RETRY_DELAYS) { $env:FCGH_UPLOAD_RETRY_DELAYS } else { $script:UploadRetryDelays }
    , [double[]]@($text.Split(',') | Where-Object { $_.Trim() } |
        ForEach-Object { [double]::Parse($_.Trim(), [Globalization.CultureInfo]::InvariantCulture) })
}

function Test-FileCatGitLabTryLater([Exception]$Exception) {
    <# True when a registry request failed without telling anything about the draft: no connection, a request that broke
       off or timed out, 408 or a 5xx answer. Such a request is asked again after a wait. #>
    for ($e = $Exception; $null -ne $e; $e = $e.InnerException) {
        if ($e -is [Microsoft.PowerShell.Commands.HttpResponseException]) {
            $status = [int]$e.Response.StatusCode
            return ($status -eq 408 -or $status -ge 500)
        }
        if ($e -is [System.Net.Http.HttpRequestException]) {
            if ($null -eq $e.StatusCode) { return $true }
            $status = [int]$e.StatusCode
            return ($status -eq 408 -or $status -ge 500)
        }
        if ($e -is [System.OperationCanceledException] -or $e -is [System.TimeoutException] -or
            $e -is [System.IO.IOException] -or $e -is [System.Net.Sockets.SocketException]) {
            return $true
        }
    }
    $false
}

function Invoke-FileCatGitLabPatiently {
    <# Runs $Script after each wait of $Delays (seconds) in turn until the registry's answer tells something about the
       draft. Any other error ends it at once. #>
    param([Parameter(Mandatory)][string]$What, [Parameter(Mandatory)][double[]]$Delays, [Parameter(Mandatory)][scriptblock]$Script)
    for ($try = 1; $try -le $Delays.Count; $try++) {
        $wait = $Delays[$try - 1]
        if ($wait -gt 0) {
            Write-Host "GitLab drafts: ${What}: waiting $wait s before try $try of $($Delays.Count)"
            Start-Sleep -Milliseconds ([int]($wait * 1000))
        }
        try {
            return (& $Script)
        } catch {
            if (-not (Test-FileCatGitLabTryLater $_.Exception)) { throw }
            Write-Host "GitLab drafts: ${What}: try $try of $($Delays.Count) got no answer ($($_.Exception.Message))"
        }
    }
    throw "${What}: no answer from the registry in $($Delays.Count) tries; nothing was overwritten."
}

function Get-FileCatGitLabContext {
    $api = $env:CI_API_V4_URL; $project = $env:CI_PROJECT_ID; $token = $env:GH_TOKEN
    if (-not $api -or -not $project) { throw 'GitLab drafts need CI_API_V4_URL and CI_PROJECT_ID (a GitLab CI job).' }
    if (-not $token) { throw 'GitLab drafts need the job token in GH_TOKEN (github.token in the workflow).' }
    [pscustomobject]@{ Api = $api.TrimEnd('/'); Project = $project; Headers = @{ 'JOB-TOKEN' = $token } }
}

function Get-FileCatGitLabDraftUri([string]$Package, [string]$Version, [string]$Name) {
    $c = Get-FileCatGitLabContext
    if ($Version -cnotmatch '^[A-Za-z0-9._+-]+$' -or $Version -match '\.\.') { throw "Unusable draft version '$Version'." }
    if ($Name -cnotmatch '^[A-Za-z0-9._+~@-]+$') { throw "Unusable draft file name '$Name'." }
    "$($c.Api)/projects/$($c.Project)/packages/generic/$([uri]::EscapeDataString($Package))/$([uri]::EscapeDataString($Version))/$([uri]::EscapeDataString($Name))"
}

function Test-FileCatGitLabDraftFile {
    <# True when <Package>/<Version>/<Name> exists. Does not download it (redirects to storage are not followed). #>
    param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Name)
    $c = Get-FileCatGitLabContext
    # HttpClient without redirects and with headers only: an existing file answers with a redirect to storage, and
    # Invoke-WebRequest treats a refused redirect as an error.
    $handler = [System.Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [System.Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(60)
    try {
        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Get, (Get-FileCatGitLabDraftUri $Package $Version $Name))
        foreach ($h in $c.Headers.GetEnumerator()) { [void]$request.Headers.TryAddWithoutValidation($h.Key, $h.Value) }
        $response = $client.SendAsync($request, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        $status = [int]$response.StatusCode
        $response.Dispose()
    } finally {
        $client.Dispose()
    }
    switch ($status) {
        { $_ -in 200, 301, 302, 303, 307, 308 } { return $true }
        404 { return $false }
        default {
            throw [System.Net.Http.HttpRequestException]::new("The GitLab package registry answered $status for $Package/$Version/$Name.",
                $null, [System.Net.HttpStatusCode]$status)
        }
    }
}

function Get-FileCatGitLabDraftFile {
    <# Downloads <Package>/<Version>/<Name> into a temporary file; returns its name, size and SHA-256, or $null if absent. #>
    param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Name)
    $c = Get-FileCatGitLabContext
    $temp = Join-Path ([IO.Path]::GetTempPath()) ("fc-gitlab-draft-" + [guid]::NewGuid().ToString('N'))
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(30))
    try {
        $uri = [uri](Get-FileCatGitLabDraftUri $Package $Version $Name)
        for ($hop = 0; $hop -le 5; $hop++) {
            $request = [Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::Get, $uri)
            try {
                if ($hop -eq 0) { foreach ($h in $c.Headers.GetEnumerator()) { [void]$request.Headers.TryAddWithoutValidation($h.Key, $h.Value) } }
                $response = $client.SendAsync($request, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $timeout.Token).GetAwaiter().GetResult()
                try {
                    $status = [int]$response.StatusCode
                    if ($status -in 301, 302, 303, 307, 308) {
                        if (-not $response.Headers.Location) { throw 'The registry sent a redirect without a location.' }
                        $next = [uri]::new($uri, $response.Headers.Location)
                        if ($next.Scheme -notin 'https', 'http' -or ($uri.Scheme -eq 'https' -and $next.Scheme -ne 'https')) {
                            throw 'The registry download could not retain HTTPS.'
                        }
                        $uri = $next
                        continue
                    }
                    if ($status -eq 404 -and $hop -eq 0) { return $null }
                    if ($status -ne 200) {
                        throw [System.Net.Http.HttpRequestException]::new(
                            "The GitLab package registry answered $status for $Package/$Version/$Name.", $null, [System.Net.HttpStatusCode]$status)
                    }
                    $file = [IO.File]::Open($temp, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
                    try { [void]$response.Content.CopyToAsync($file, $timeout.Token).GetAwaiter().GetResult() }
                    finally { $file.Dispose() }
                    return [pscustomobject]@{ Name = $Name; Size = (Get-Item -LiteralPath $temp).Length
                        SHA256 = (Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash.ToLowerInvariant() }
                } finally { $response.Dispose() }
            } finally { $request.Dispose() }
        }
        throw "The GitLab download exceeded its redirect limit for $Package/$Version/$Name."
    } finally {
        $client.Dispose()
        $timeout.Dispose()
        Remove-Item -LiteralPath $temp -Force -ErrorAction SilentlyContinue
    }
}

function Read-GitLabPackageList([string]$Uri, [hashtable]$Headers) {
    $separator = if ($Uri.Contains('?')) { '&' } else { '?' }
    for ($page = 1; $page -le 100; $page++) {
        $rows = Invoke-RestMethod -Uri "$Uri${separator}per_page=100&page=$page" -Headers $Headers -Method Get `
            -TimeoutSec 60 -MaximumRedirection 0 -ErrorAction Stop
        if ($rows -isnot [array]) { throw 'The GitLab package inventory is malformed.' }
        $rows | Write-Output
        if ($rows.Count -lt 100) { return }
    }
    throw 'The GitLab package inventory reached its page limit.'
}

function Get-FileCatGitLabDraftInventory {
    param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Version)
    $c = Get-FileCatGitLabContext
    $uri = "$($c.Api)/projects/$($c.Project)/packages"
    $query = "package_type=generic&package_name=$([uri]::EscapeDataString($Package))&package_version=$([uri]::EscapeDataString($Version))"
    $packages = @(Read-GitLabPackageList "$($uri)?$query" $c.Headers | Where-Object {
        $_.name -ceq $Package -and $_.version -ceq $Version -and $_.package_type -ceq 'generic'
    })
    if ($packages.Count -ne 1 -or [long]$packages[0].id -le 0) {
        throw "The registry could not identify one exact draft package for $Package/$Version."
    }
    $id = [long]$packages[0].id
    $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $ids = [Collections.Generic.HashSet[long]]::new()
    foreach ($row in (Read-GitLabPackageList "$uri/$id/package_files" $c.Headers)) {
        if ([long]$row.id -le 0 -or -not $ids.Add([long]$row.id) -or
            -not $names.Add([string]$row.file_name)) {
            throw "Duplicate or invalid registry file identity in $Package/$Version."
        }
        [pscustomobject]@{ id = [long]$row.id; package_id = $id; name = $row.file_name
            size = [long]$row.size; digest = "sha256:$($row.file_sha256)" }
    }
}

function Get-FileCatGitLabStoredUpload {
    <# The registry's row for an upload that got no answer, or $null when the draft does not hold the file. Other stored
       bytes, or a row that does not match them, end the upload at once. #>
    param([string]$Package, [string]$Version, [string]$Name, [long]$Size, [string]$Sha256)
    $remote = Get-FileCatGitLabDraftFile -Package $Package -Version $Version -Name $Name
    if ($null -eq $remote) { return $null }
    if ($remote.Size -ne $Size -or $remote.SHA256 -cne $Sha256) {
        throw "The upload of $Name did not complete with verifiable stored bytes. Inspect the private draft before retrying."
    }
    $receipt = @(Get-FileCatGitLabDraftInventory -Package $Package -Version $Version | Where-Object name -CEQ $Name)
    if ($receipt.Count -ne 1 -or $receipt[0].size -ne $Size -or $receipt[0].digest -cne "sha256:$Sha256") {
        throw "The registry entry for $Name does not match the stored bytes."
    }
    $receipt[0]
}

function Send-FileCatGitLabDraftFile {
    <# Uploads a file as <Package>/<Version>/<file name>; refuses an existing name; checks GitLab's own SHA-256. An upload
       that gets no answer is checked patiently and made again only while the draft does not hold the file. #>
    param([Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$Version, [Parameter(Mandatory)][string]$Path)
    $c = Get-FileCatGitLabContext
    $name = [IO.Path]::GetFileName($Path)
    $delays = Get-FileCatGitLabRetryDelays
    $exists = Invoke-FileCatGitLabPatiently "checking the draft for $name" (@(0) + $delays) {
        Test-FileCatGitLabDraftFile -Package $Package -Version $Version -Name $name
    }
    if ($exists) {
        throw "$Package/$Version/$name already exists; a draft file is never replaced."
    }
    $sha = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    $size = (Get-Item -LiteralPath $Path).Length
    for ($attempt = 1; $attempt -le $script:UploadAttempts; $attempt++) {
        if ($attempt -gt 1) {
            # A lost upload that the registry stores only after the check found nothing would leave two files of this
            # name; Get-FileCatGitLabDraftInventory refuses such a draft.
            Write-Host "GitLab drafts: the draft does not hold $name; uploading it again (attempt $attempt of $($script:UploadAttempts))"
        }
        try {
            $r = Invoke-RestMethod -Uri ((Get-FileCatGitLabDraftUri $Package $Version $name) + '?select=package_file') -Headers $c.Headers `
                -Method Put -InFile $Path -ContentType 'application/octet-stream' -TimeoutSec 3600 -MaximumRedirection 0 -ErrorAction Stop
        } catch {
            if (-not (Test-FileCatGitLabTryLater $_.Exception)) { throw }
            Write-Host "GitLab drafts: upload of $name (attempt $attempt of $($script:UploadAttempts)) got no answer ($($_.Exception.Message))"
            # A lost answer can follow a committed upload. Read the stored bytes and exact registry row before accepting it.
            $stored = Invoke-FileCatGitLabPatiently "checking the draft for $name after its upload" $delays {
                Get-FileCatGitLabStoredUpload -Package $Package -Version $Version -Name $name -Size $size -Sha256 $sha
            }
            if ($null -ne $stored) { return $stored }
            continue
        }
        if ([long]$r.id -le 0 -or [long]$r.package_id -le 0 -or $r.file_name -cne $name -or
            $r.file_sha256 -cne $sha -or [long]$r.size -ne $size) {
            throw "GitLab's identity, SHA-256 or size of $name differs from the uploaded file."
        }
        return [pscustomobject]@{ id = [long]$r.id; package_id = [long]$r.package_id; name = $name; size = $size; digest = "sha256:$sha" }
    }
    throw "The private draft still does not hold $name after $($script:UploadAttempts) uploads that got no answer; nothing was overwritten."
}

Export-ModuleMember -Function Test-FileCatGitLabDraftFile, Get-FileCatGitLabDraftFile, Get-FileCatGitLabDraftInventory, Send-FileCatGitLabDraftFile
