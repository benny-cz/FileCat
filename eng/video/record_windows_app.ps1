param(
    [Parameter(Mandatory = $true)][string]$Output,
    [int]$Seconds = 12
)

$ErrorActionPreference = 'Stop'
$log = [IO.Path]::ChangeExtension($Output, '.log')
$encoder = 'C:\Users\fcqa\FileCat-video\tools\ffmpeg.exe'
"Recording guest screen rectangle 0,0 to 1600,900 for $Seconds seconds" | Set-Content -LiteralPath $log
try {
    $ErrorActionPreference = 'Continue'
    & $encoder -hide_banner -y -loglevel error -f gdigrab -framerate 30 -offset_x 0 -offset_y 0 -video_size 1600x900 -i desktop -t $Seconds -vf 'scale=1920:1080:flags=lanczos' -c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p -movflags +faststart $Output 2>> $log
    "ffmpeg exit: $LASTEXITCODE" | Add-Content -LiteralPath $log
    exit $LASTEXITCODE
} catch {
    ($_ | Out-String) | Add-Content -LiteralPath $log
    exit 1
}
