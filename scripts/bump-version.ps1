<#
.SYNOPSIS
    Bumps or sets the project semantic version (VERSION), verifies build + tests,
    and optionally creates a Git commit & vX.Y.Z tag for GitHub Actions Release CI.

.EXAMPLE
    .\scripts\bump-version.ps1 patch
    .\scripts\bump-version.ps1 minor -Commit -Tag
    .\scripts\bump-version.ps1 1.2.0 -Commit -Tag -Push
#>
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Target,

    [switch]$Commit,
    [switch]$Tag,
    [switch]$Push
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$VersionFile = Join-Path $RepoRoot "VERSION"

if (-not (Test-Path $VersionFile)) {
    throw "VERSION file not found at $VersionFile"
}

$Current = (Get-Content $VersionFile -Raw).Trim().TrimStart('v', 'V')
if ($Current -notmatch '^(\d+)\.(\d+)\.(\d+)(?:[-+].*)?$') {
    throw "Current VERSION '$Current' is not valid SemVer (X.Y.Z)."
}

$Major = [int]$Matches[1]
$Minor = [int]$Matches[2]
$Patch = [int]$Matches[3]

switch ($Target.ToLowerInvariant()) {
    "major" { $NewVersion = "$($Major + 1).0.0" }
    "minor" { $NewVersion = "$Major.$($Minor + 1).0" }
    "patch" { $NewVersion = "$Major.$Minor.$($Patch + 1)" }
    default {
        $Clean = $Target.Trim().TrimStart('v', 'V')
        if ($Clean -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') {
            throw "Invalid version target '$Target'. Use major, minor, patch, or X.Y.Z (e.g. 1.2.0)."
        }
        $NewVersion = $Clean
    }
}

Write-Host "Updating VERSION: $Current -> $NewVersion" -ForegroundColor Cyan
Set-Content -Path $VersionFile -Value "$NewVersion`n" -NoNewline -Encoding UTF8

Push-Location $RepoRoot
try {
    & cmd.exe /c build.cmd
    if ($LASTEXITCODE -ne 0) { throw "Build failed for v$NewVersion" }

    if (Test-Path ".\tests\test_wing_split.py") {
        & python ".\tests\test_wing_split.py"
        if ($LASTEXITCODE -ne 0) { throw "Tests failed for v$NewVersion" }
    }

    if ($Commit -or $Tag -or $Push) {
        & git add VERSION
        & git commit -m "chore(release): v$NewVersion"
        if ($LASTEXITCODE -ne 0) { throw "git commit failed" }
    }

    if ($Tag -or $Push) {
        & git tag -a "v$NewVersion" -m "Release v$NewVersion"
        if ($LASTEXITCODE -ne 0) { throw "git tag failed" }
        Write-Host "Created git tag v$NewVersion" -ForegroundColor Green
    }

    if ($Push) {
        & git push origin main --follow-tags
        if ($LASTEXITCODE -ne 0) { throw "git push failed" }
        Write-Host "Pushed main and v$NewVersion to origin!" -ForegroundColor Green
    }
}
finally {
    Pop-Location
}
