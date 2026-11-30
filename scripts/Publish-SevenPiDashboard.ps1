param(
    [string]$ServerRoot = "\\10.10.1.5\Softwares\applications\SevenPiDashboard",
    [string]$Version = (Get-Date -Format "yyyy.MM.dd.HHmm"),
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$dashboardProject = Join-Path $repoRoot "SevenPi.Dashboard\SevenPi.Dashboard.csproj"
$watchdogProject = Join-Path $repoRoot "SevenPi.Bin\SevenPi.Bin.csproj"
$updaterProject = Join-Path $repoRoot "SevenPi.Updater\SevenPi.Updater.csproj"
$installerProject = Join-Path $repoRoot "SevenPi.Installer\SevenPi.Installer.csproj"
$versionFile = Join-Path $repoRoot "SevenPi.Dashboard\version.json"
$localDatabaseSettings = Join-Path $repoRoot "SevenPi.Dashboard\Services\DatabaseSettings.Local.cs"
$currentPath = Join-Path $ServerRoot "Current"
$installerPath = Join-Path (Join-Path $ServerRoot "Installers") $Version
$installerShortcutPath = Join-Path $ServerRoot "SevenPi.Installer - Shortcut.lnk"
$releasePath = Join-Path (Join-Path $ServerRoot "Releases") $Version
$stagingPath = Join-Path $env:TEMP ("SevenPiDashboardPublish_" + $Version.Replace('.', '_'))
$updaterStagingPath = Join-Path $env:TEMP ("SevenPiDashboardUpdater_" + $Version.Replace('.', '_'))
$installerStagingPath = Join-Path $env:TEMP ("SevenPiDashboardInstaller_" + $Version.Replace('.', '_'))

if (-not (Test-Path -LiteralPath $localDatabaseSettings)) {
    throw "DatabaseSettings.Local.cs is required for a production release. Restore the ignored local settings file before publishing."
}

if (Test-Path $stagingPath) {
    Remove-Item $stagingPath -Recurse -Force
}

if (Test-Path $installerStagingPath) {
    Remove-Item $installerStagingPath -Recurse -Force
}

if (Test-Path $updaterStagingPath) {
    Remove-Item $updaterStagingPath -Recurse -Force
}

New-Item -ItemType Directory -Path $stagingPath -Force | Out-Null
New-Item -ItemType Directory -Path $updaterStagingPath -Force | Out-Null
New-Item -ItemType Directory -Path $installerStagingPath -Force | Out-Null
New-Item -ItemType Directory -Path $releasePath -Force | Out-Null
New-Item -ItemType Directory -Path $currentPath -Force | Out-Null
New-Item -ItemType Directory -Path $installerPath -Force | Out-Null

@{
    versionText = $Version
    publishedAt = (Get-Date).ToString("s")
} | ConvertTo-Json | Set-Content -Path $versionFile -Encoding UTF8

dotnet publish $dashboardProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $stagingPath
dotnet publish $watchdogProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $stagingPath
dotnet publish $updaterProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $updaterStagingPath
Copy-Item (Join-Path $updaterStagingPath "SevenPi.Updater.exe") (Join-Path $stagingPath "SevenPi.Updater.exe") -Force
dotnet publish $installerProject -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o $installerStagingPath

$publishedUpdater = Get-Item (Join-Path $stagingPath "SevenPi.Updater.exe")
if ($publishedUpdater.Length -lt 1MB) {
    throw "Updater packaging failed: expected a self-contained single-file executable, but the output was only $($publishedUpdater.Length) bytes."
}

$publishedInstaller = Get-Item (Join-Path $installerStagingPath "SevenPi.Installer.exe")
if ($publishedInstaller.Length -lt 1MB) {
    throw "Installer packaging failed: expected a self-contained single-file executable, but the output was only $($publishedInstaller.Length) bytes."
}

robocopy $stagingPath $releasePath /MIR /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to release folder failed with exit code $LASTEXITCODE"
}

# Some older installations run directly from the shared Current folder. Do
# not partially overwrite that folder while any such process is still open;
# leave its version marker unchanged and keep the completed release staged.
foreach ($liveFileName in @("SevenPi.Dashboard.exe", "SevenPi.Dashboard.dll", "SevenPi.Updater.exe", "bin.exe")) {
    $liveFilePath = Join-Path $currentPath $liveFileName
    if (-not (Test-Path -LiteralPath $liveFilePath)) {
        continue
    }

    try {
        $liveFile = [System.IO.File]::Open(
            $liveFilePath,
            [System.IO.FileMode]::Open,
            [System.IO.FileAccess]::ReadWrite,
            [System.IO.FileShare]::None)
        $liveFile.Dispose()
    }
    catch {
        throw "Current is in use ($liveFileName). The release is staged at '$releasePath', but Current was not changed. Close dashboards running from the server share and publish this same version again."
    }
}

robocopy $stagingPath $currentPath /MIR /XF "version.json" /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to current folder failed with exit code $LASTEXITCODE"
}

# Publish the marker last so running clients never see a new version until the
# matching application and self-contained updater are completely available.
Copy-Item (Join-Path $stagingPath "version.json") (Join-Path $currentPath "version.json") -Force

robocopy $installerStagingPath $installerPath /MIR /R:2 /W:1 | Out-Host
if ($LASTEXITCODE -gt 7) {
    throw "Robocopy to installer folder failed with exit code $LASTEXITCODE"
}

$installerShortcut = (New-Object -ComObject WScript.Shell).CreateShortcut($installerShortcutPath)
$installerShortcut.TargetPath = Join-Path $installerPath "SevenPi.Installer.exe"
$installerShortcut.WorkingDirectory = $installerPath
$installerShortcut.Description = "Install or repair 7Pi Dashboard $Version"
$installerShortcut.Save()

Write-Host "Published 7Pi Dashboard version $Version"
Write-Host "Current: $currentPath"
Write-Host "Release: $releasePath"
Write-Host "Installer: $installerPath"


