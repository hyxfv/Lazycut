$ErrorActionPreference = "Stop"
$binDir = Join-Path $PSScriptRoot "bin"
New-Item -ItemType Directory -Force -Path $binDir | Out-Null

$zipUrl = "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
$tempZip = Join-Path $env:TEMP "lazycut-ffmpeg.zip"
$tempExtract = Join-Path $env:TEMP "lazycut-ffmpeg-extract"

Write-Host "Downloading FFmpeg Essentials..." -ForegroundColor Cyan
Invoke-WebRequest -Uri $zipUrl -OutFile $tempZip

if (Test-Path $tempExtract) { Remove-Item $tempExtract -Recurse -Force }
Write-Host "Extracting..." -ForegroundColor Cyan
Expand-Archive -Path $tempZip -DestinationPath $tempExtract -Force

$ffmpegExe = Get-ChildItem -Path $tempExtract -Filter "ffmpeg.exe" -Recurse | Select-Object -First 1
$ffprobeExe = Get-ChildItem -Path $tempExtract -Filter "ffprobe.exe" -Recurse | Select-Object -First 1

Copy-Item $ffmpegExe.FullName -Destination (Join-Path $binDir "ffmpeg.exe") -Force
Copy-Item $ffprobeExe.FullName -Destination (Join-Path $binDir "ffprobe.exe") -Force

Remove-Item $tempZip -Force -ErrorAction SilentlyContinue
Remove-Item $tempExtract -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "Done! ffmpeg.exe and ffprobe.exe are ready in ./bin/" -ForegroundColor Green
