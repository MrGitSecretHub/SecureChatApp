param(
    [string]$Version = "1.0.0",
    [string]$Arm64 = ".tmp\rtch_arm64b\ru.rtch.chat-Signed.apk",
    [string]$Universal = ".tmp\rtch_icon_universal\ru.rtch.chat-Signed.apk",
    [string]$WindowsDir = ".tmp\rtch_win3",
    [string]$OutDir = "publish\release\1.0.0"
)

$ErrorActionPreference = "Stop"
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$full = (Resolve-Path $OutDir).Path

if (Test-Path $Arm64) {
    Copy-Item $Arm64 (Join-Path $full "RTCH-$Version-arm64.apk") -Force
} else { "MISSING arm64: $Arm64" }

if (Test-Path $Universal) {
    Copy-Item $Universal (Join-Path $full "RTCH-$Version-universal.apk") -Force
} else { "MISSING universal: $Universal" }

if (Test-Path $WindowsDir) {
    $zip = Join-Path $full "RTCH-$Version-win-x64.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $WindowsDir '*') -DestinationPath $zip -CompressionLevel Optimal
} else { "MISSING windows dir: $WindowsDir" }

Get-ChildItem $full | Select-Object Name, @{N='MB';E={[math]::Round($_.Length/1MB,1)}} | Format-Table -AutoSize
