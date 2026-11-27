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

# Safety check: never package Solo Test Suite into public Nexus build
if (Test-Path (Join-Path $RepoRoot "9 Kings Mod\Testing")) {
    throw "SAFETY CHECK FAILED: '9 Kings Mod\Testing' exists! Run package-nexus.ps1 from the public 'main' branch."
}

Write-Host "Building NineKingsPvP v$Version (Release) for Nexus Mods..." -ForegroundColor Cyan
dotnet build $Csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DllPath = Join-Path $RepoRoot "9 Kings Mod\bin\Release\net6.0\NineKingsPvP.dll"
$StageDir = Join-Path $RepoRoot "releases\NineKingsPvP-Nexus-v$Version"
$ZipPath = Join-Path $RepoRoot "releases\NineKingsPvP-Nexus-v$Version.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
$PluginOutDir = Join-Path $StageDir "BepInEx\plugins\NineKingsPvP"
New-Item -ItemType Directory -Force -Path $PluginOutDir | Out-Null

# Clean Vortex / manual game-root extract layout (no orphan manifest.json/icon.png in game root)
Copy-Item $DllPath (Join-Path $PluginOutDir "NineKingsPvP.dll") -Force
Copy-Item (Join-Path $RepoRoot "README.md") (Join-Path $PluginOutDir "README.md") -Force
Copy-Item (Join-Path $RepoRoot "CHANGELOG.md") (Join-Path $PluginOutDir "CHANGELOG.md") -Force
Copy-Item (Join-Path $RepoRoot "LICENSE") (Join-Path $PluginOutDir "LICENSE") -Force

if (Test-Path $ZipPath) { Remove-Item $ZipPath -Force }
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::Open($ZipPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $stageRoot = (Resolve-Path $StageDir).Path.TrimEnd('\', '/')
    Get-ChildItem -Path $StageDir -Recurse -File | ForEach-Object {
        $rel = $_.FullName.Substring($stageRoot.Length + 1).Replace('\', '/')
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $rel, [System.IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally {
    $zip.Dispose()
}

Write-Host "Packaged Nexus Mods release:" -ForegroundColor Green
Write-Host "  ZIP: $ZipPath"
