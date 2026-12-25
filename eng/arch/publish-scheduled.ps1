param(
    [Parameter(Mandatory)][string]$Python,
    [Parameter(Mandatory)][string]$StateDirectory
)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $StateDirectory | Out-Null
$log = Join-Path $StateDirectory 'publisher.log'
[IO.File]::WriteAllText($log, "Started $([DateTime]::UtcNow.ToString('o')) UTC`n")
$powerShell = (Get-Process -Id $PID).Path
& $Python -I -u (Join-Path $PSScriptRoot 'publish_repo.py') --state-dir $StateDirectory --pwsh $powerShell *>> $log
exit $LASTEXITCODE
