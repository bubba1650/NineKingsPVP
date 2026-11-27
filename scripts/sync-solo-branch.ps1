param(
    [switch]$Push
)

$ErrorActionPreference = "Stop"

# Locate git (PATH or Visual Studio bundled git)
$git = (Get-Command git -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue)
if (-not $git) {
    $vsGit = "C:\Program Files\Microsoft Visual Studio\18\Community\Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git\cmd\git.exe"
    if (Test-Path $vsGit) { $git = $vsGit }
    else { throw "git executable not found in PATH or Visual Studio 18." }
}

$origBranch = (& $git rev-parse --abbrev-ref HEAD).Trim()
Write-Host "Syncing 'solo-test' branch in lockstep with 'main'..." -ForegroundColor Cyan

& $git checkout solo-test
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

& $git merge main --no-edit
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

if ($Push) {
    Write-Host "Pushing main, solo-test, and tags to origin..." -ForegroundColor Cyan
    & $git push origin main solo-test --tags
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

& $git checkout $origBranch
Write-Host "Done! 'solo-test' is now in lockstep with 'main' (back on '$origBranch')." -ForegroundColor Green
