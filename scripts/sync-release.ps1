param(
    [string]$Tag
)

$ErrorActionPreference = 'Stop'

$gh = (Get-Command gh -ErrorAction SilentlyContinue | Select-Object -First 1).Source
if (-not $gh) {
    $localGh = Join-Path $PSScriptRoot '..\.tmp\gh\bin\gh.exe'
    if (Test-Path $localGh) { $gh = (Resolve-Path $localGh).Path }
}
if (-not $gh) { throw 'gh CLI not found. Install GitHub CLI or run .tmp\gh setup.' }

if (-not $env:GH_TOKEN) {
    $cred = "protocol=https`nhost=github.com`n`n" | git credential fill
    $tokenLine = $cred | Where-Object { $_ -like 'password=*' } | Select-Object -First 1
    if ($tokenLine) { $env:GH_TOKEN = $tokenLine.Substring(9) }
}

$repo = 'MrGitSecretHub/SecureChatApp'
if (-not $Tag) {
    $Tag = (& $gh release view --repo $repo --json tagName --jq '.tagName').Trim()
}
if (-not $Tag) { throw 'Cannot determine release tag.' }

$root = Join-Path $PSScriptRoot '..\publish\release'
$dir = Join-Path $root $Tag
New-Item -ItemType Directory -Force -Path $dir | Out-Null

Write-Host "Downloading release $Tag to $dir"
& $gh release download $Tag --repo $repo --dir $dir --clobber

$zip = Get-ChildItem $dir -Filter '*-win-x64.zip' -ErrorAction SilentlyContinue | Select-Object -First 1
if ($zip) {
    $winDir = Join-Path $dir 'win'
    Expand-Archive -Force -LiteralPath $zip.FullName -DestinationPath $winDir
    Write-Host "Windows build: $winDir\SecureChat.App.exe"
}

Get-ChildItem $dir | Select-Object Name, Length
