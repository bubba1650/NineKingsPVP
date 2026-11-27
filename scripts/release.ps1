param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Csproj = Join-Path $RepoRoot "9 Kings Mod\9 Kings Mod.csproj"
$PluginCs = Join-Path $RepoRoot "9 Kings Mod\Plugin.cs"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $content = Get-Content $PluginCs -Raw
    if ($content -match 'PLUGIN_VERSION\s*=\s*"([^"]+)"') {
        $Version = $Matches[1]
    } else {
        throw "Could not read PLUGIN_VERSION from $PluginCs"
    }
}

Write-Host "Building NineKingsPvP-SoloTest v$Version (Release with F10 Solo Bot Test Suite enabled)..." -ForegroundColor Cyan
dotnet build $Csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DllPath = Join-Path $RepoRoot "9 Kings Mod\bin\Release\net6.0\NineKingsPvP.dll"
$OutDir = Join-Path $RepoRoot "releases\NineKingsPvP-SoloTest-v$Version"
$ZipPath = Join-Path $RepoRoot "releases\NineKingsPvP-SoloTest-v$Version.zip"

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
Copy-Item $DllPath (Join-Path $OutDir "NineKingsPvP.dll") -Force
Copy-Item (Join-Path $RepoRoot "README.md") (Join-Path $OutDir "README.md") -Force
Copy-Item (Join-Path $RepoRoot "CHANGELOG.md") (Join-Path $OutDir "CHANGELOG.md") -Force

if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Compress-Archive -Path "$OutDir\*" -DestinationPath $ZipPath

Write-Host "Packaged release:" -ForegroundColor Green
Write-Host "  DLL: $OutDir\NineKingsPvP.dll"
Write-Host "  ZIP: $ZipPath"

