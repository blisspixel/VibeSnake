# Bootstrap and launch the native Godot/C# Vibe Snake player from GitHub main.
# Usage:
#   irm https://raw.githubusercontent.com/blisspixel/VibeSnake/main/scripts/install_player.ps1 | iex
#   or: ./scripts/install_player.ps1 [-InstallDir path]

[CmdletBinding()]
param(
    [string]$InstallDir = (Join-Path $PWD "VibeSnake"),
    [string]$Branch = "main",
    [string]$RepoUrl = "https://github.com/blisspixel/VibeSnake.git"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

Write-Host "Installing Vibe Snake into $InstallDir (branch $Branch)"

if (-not (Test-Path -LiteralPath $InstallDir)) {
    & git clone --branch $Branch $RepoUrl $InstallDir
    if ($LASTEXITCODE -ne 0) {
        throw "Could not clone $RepoUrl into $InstallDir."
    }
} else {
    $currentBranch = (& git -C $InstallDir branch --show-current).Trim()
    if ($LASTEXITCODE -ne 0 -or $currentBranch -ne $Branch) {
        throw "Existing checkout at $InstallDir is on branch '$currentBranch'; switch to '$Branch' before updating."
    }

    $dirty = & git -C $InstallDir status --porcelain
    if ($LASTEXITCODE -ne 0 -or $dirty) {
        throw "Existing checkout at $InstallDir has uncommitted changes; preserving local work."
    }

    Write-Host "Directory exists; pulling latest $Branch"
    & git -C $InstallDir fetch origin $Branch
    if ($LASTEXITCODE -ne 0) {
        throw "Could not fetch origin/$Branch."
    }

    & git -C $InstallDir pull --ff-only origin $Branch
    if ($LASTEXITCODE -ne 0) {
        throw "Could not fast-forward $InstallDir to origin/$Branch."
    }
}

Set-Location -LiteralPath $InstallDir
& (Join-Path $InstallDir "play.ps1")
exit $LASTEXITCODE
