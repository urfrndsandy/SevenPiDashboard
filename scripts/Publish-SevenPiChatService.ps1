param(
    [string]$OutputPath = (Join-Path (Split-Path -Parent $PSScriptRoot) "artifacts\SevenPiChatService"),
    [string]$Runtime = "win-x64",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$artifactRoot = Join-Path $repoRoot "artifacts"
$project = Join-Path $repoRoot "SevenPi.ChatService\SevenPi.ChatService.csproj"
$resolvedOutputPath = [IO.Path]::GetFullPath($OutputPath)
$resolvedArtifactRoot = [IO.Path]::GetFullPath($artifactRoot).TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $resolvedOutputPath.StartsWith($resolvedArtifactRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "OutputPath must stay inside the repository artifacts folder: $resolvedArtifactRoot"
}
$OutputPath = $resolvedOutputPath

if (Test-Path -LiteralPath $OutputPath) {
    Remove-Item -LiteralPath $OutputPath -Recurse -Force
}

New-Item -ItemType Directory -Path $OutputPath -Force | Out-Null
dotnet publish $project -c $Configuration -r $Runtime --self-contained true -p:PublishSingleFile=false -o $OutputPath
if ($LASTEXITCODE -ne 0) {
    throw "Publishing SevenPi.ChatService failed with exit code $LASTEXITCODE."
}

Write-Host "Chat service package created at $OutputPath"
