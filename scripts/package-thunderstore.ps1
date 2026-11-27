param(
    [string]$Version = ""
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$Csproj = Join-Path $RepoRoot "9 Kings Mod\9 Kings Mod.csproj"
$PluginCs = Join-Path $RepoRoot "9 Kings Mod\Plugin.cs"
$TsDir = Join-Path $RepoRoot "thunderstore"
$ManifestSrc = Join-Path $TsDir "manifest.json"
$IconSrc = Join-Path $TsDir "icon.png"

if ([string]::IsNullOrWhiteSpace($Version)) {
    $content = Get-Content $PluginCs -Raw
    if ($content -match 'PLUGIN_VERSION\s*=\s*"([^"]+)"') {
        $Version = $Matches[1]
    } else {
        throw "Could not read PLUGIN_VERSION from $PluginCs"
    }
}

if (-not (Test-Path $ManifestSrc)) { throw "Missing $ManifestSrc" }
if (-not (Test-Path $IconSrc)) { throw "Missing $IconSrc (must be 256x256 PNG)" }

# Verify icon.png is strictly 256x256 PNG (Thunderstore requirement)
Add-Type -AssemblyName System.Drawing
$img = [System.Drawing.Image]::FromFile($IconSrc)
try {
    if ($img.Width -ne 256 -or $img.Height -ne 256) {
        throw "Thunderstore icon.png must be exactly 256x256 (got $($img.Width)x$($img.Height))."
    }
} finally {
    $img.Dispose()
}

# Validate manifest.json fields and sync version_number
$manifestObj = Get-Content $ManifestSrc -Raw | ConvertFrom-Json
if ($manifestObj.description.Length -gt 250) {
    throw "Thunderstore description exceeds 250 chars ($($manifestObj.description.Length))."
}
if ($manifestObj.version_number -ne $Version) {
    Write-Host "Updating manifest.json version_number -> $Version" -ForegroundColor Yellow
    $manifestText = (Get-Content $ManifestSrc -Raw) -replace '"version_number"\s*:\s*"[^"]+"', "`"version_number`": `"$Version`""
    [System.IO.File]::WriteAllText($ManifestSrc, $manifestText, [System.Text.UTF8Encoding]::new($false))
}

# Safety check: never package Solo Test Suite into public Thunderstore build
if (Test-Path (Join-Path $RepoRoot "9 Kings Mod\Testing")) {
    throw "SAFETY CHECK FAILED: '9 Kings Mod\Testing' exists! Run package-thunderstore.ps1 from the public 'main' branch."
}

Write-Host "Building NineKingsPvP v$Version (Release) for Thunderstore..." -ForegroundColor Cyan
dotnet build $Csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$DllPath = Join-Path $RepoRoot "9 Kings Mod\bin\Release\net6.0\NineKingsPvP.dll"
$StageDir = Join-Path $RepoRoot "releases\NineKingsPvP-Thunderstore-v$Version"
$ZipPath = Join-Path $RepoRoot "releases\NineKingsPvP-Thunderstore-v$Version.zip"

if (Test-Path $StageDir) { Remove-Item $StageDir -Recurse -Force }
$PluginOutDir = Join-Path $StageDir "BepInEx\plugins\NineKingsPvP"
New-Item -ItemType Directory -Force -Path $PluginOutDir | Out-Null

Copy-Item $ManifestSrc (Join-Path $StageDir "manifest.json") -Force
Copy-Item $IconSrc (Join-Path $StageDir "icon.png") -Force
Copy-Item (Join-Path $RepoRoot "README.md") (Join-Path $StageDir "README.md") -Force
Copy-Item (Join-Path $RepoRoot "CHANGELOG.md") (Join-Path $StageDir "CHANGELOG.md") -Force
Copy-Item $DllPath (Join-Path $PluginOutDir "NineKingsPvP.dll") -Force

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

Write-Host "Packaged Thunderstore release:" -ForegroundColor Green
Write-Host "  ZIP: $ZipPath"
Write-Host "  Manifest: $($manifestObj.name) v$Version (desc=$($manifestObj.description.Length)/250 chars)"

