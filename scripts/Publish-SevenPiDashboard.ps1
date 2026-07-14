param(
    [string]$ServerRoot = "\\10.10.1.5\Softwares\applications\SevenPiDashboard",
    [string]$Version = (Get-Date -Format "yyyy.MM.dd.HHmm"),
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$dashboardProject = Join-Path $repoRoot "SevenPi.Dashboard\SevenPi.Dashboard.csproj"
$updaterProject = Join-Path $repoRoot "SevenPi.Updater\SevenPi.Updater.csproj"
$installerProject = Join-Path $repoRoot "SevenPi.Installer\SevenPi.Installer.csproj"
$versionFile = Join-Path $repoRoot "SevenPi.Dashboard\version.json"
$currentPath = Join-Path $ServerRoot "Current"
$installerPath = Join-Path $ServerRoot "Installer"
$releasePath = Join-Path (Join-Path $ServerRoot "Releases") $Version
$stagingPath = Join-Path $env:TEMP ("SevenPiDashboardPublish_" + $Version.Replace('.', '_'))
$installerStagingPath = Join-Path $env:TEMP ("SevenPiDashboardInstaller_" + $Version.Replace('.', '_'))

if (Test-Path $stagingPath) {
    Remove-Item $stagingPath -Recurse -Force
}

if (Test-Path $installerStagingPath) {
    Remove-Item $installerStagingPath -Recurse -Force
}

New-Item -ItemType Directory -Path $stagingPath -Force | Out-Null
New-Item -ItemType Directory -Path $installerStagingPath -Force | Out-Null
New-Item -ItemType Directory -Path $releasePath -Force | Out-Null
New-Item -ItemType Directory -Path $currentPath -Force | Out-Null
New-Item -ItemType Directory -Path $installerPath -Force | Out-Null

@{
    versionText = $Version
    publishedAt = (Get-Date).ToString("s")
} | ConvertTo-Json | Set-Content -Path $versionFile -Encoding UTF8

dotnet publish $dashboardProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $stagingPath
dotnet publish $updaterProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $stagingPath
dotnet publish $installerProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $installerStagingPath

robocopy $stagingPath $releasePath /MIR /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to release folder failed with exit code $LASTEXITCODE"
}

robocopy $stagingPath $currentPath /MIR /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to current folder failed with exit code $LASTEXITCODE"
}

robocopy $installerStagingPath $installerPath /MIR /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to installer folder failed with exit code $LASTEXITCODE"
}

Write-Host "Published 7Pi Dashboard version $Version"
Write-Host "Current: $currentPath"
Write-Host "Release: $releasePath"
Write-Host "Installer: $installerPath"


