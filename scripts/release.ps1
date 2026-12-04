<#
.SYNOPSIS
  Builds, packages and publishes a Pulse release on GitHub (Velopack): the installer
  (PulseTaskbar-win-Setup.exe), the full package and a delta against the previous release.
  Installed copies find it on their next update check.
.PARAMETER Version
  The new version, e.g. 0.6.1 (higher than the last release).
.PARAMETER Notes
  A Markdown file with the release notes (shown on GitHub).
.PARAMETER Draft
  Leave the release as a draft on GitHub instead of publishing it.
.EXAMPLE
  .\scripts\release.ps1 -Version 0.6.1 -Notes .\notes.md
.NOTES
  Needs: gh, logged in with the repo scope; the vpk tool (dotnet tool restore).
  Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
#>
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Notes,
    [switch]$Draft,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$repo = 'https://github.com/BLINT15/Pulse'
$packId = 'PulseTaskbar'   # also the install folder: %LOCALAPPDATA%\PulseTaskbar
$work = Join-Path $root 'artifacts\release'
$publish = Join-Path $work 'publish'
$packages = Join-Path $work 'packages'
$tag = "v$Version"

# Runs a native command; its exit code decides, not its stderr output. (With the output redirected,
# Windows PowerShell 5.1 turns every stderr line into an error, and 'Stop' would end the script at
# git's "To https://..." progress line.)
function Invoke-Native([string]$what, [string]$exe, [string[]]$arguments, [switch]$AllowFailure) {
    $ErrorActionPreference = 'Continue'
    & $exe @arguments
    if ($LASTEXITCODE -ne 0 -and -not $AllowFailure) { throw "$what failed (exit code $LASTEXITCODE)" }
}

function Invoke-Checked([string]$what, [string[]]$arguments) { Invoke-Native $what 'dotnet' $arguments }

if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw 'The version must look like 1.2.3.' }
if ($Notes -and -not (Test-Path $Notes)) { throw "No such notes file: $Notes" }

Push-Location $root
try {
    if (git status --porcelain) { throw 'Commit or stash the changes first: a release is built from a clean tree.' }
    if (git tag --list $tag) { throw "The tag $tag exists already." }
    $token = (gh auth token)
    if (-not $token) { throw 'gh is not logged in (gh auth login).' }

    Invoke-Checked 'tool restore' @('tool', 'restore')
    if (-not $SkipTests) { Invoke-Checked 'tests' @('test', '--nologo', '-v', 'q') }

    if (Test-Path $publish) { Remove-Item -Recurse -Force $publish }
    Invoke-Checked 'publish' @('publish', 'src\Pulse.App\Pulse.App.csproj', '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'false', "-p:Version=$Version", '-o', $publish, '--nologo')

    # The latest release, so vpk can build a small delta package against it (none before the first).
    # An empty folder first: a failed run may have left a package of this same version.
    if (Test-Path $packages) { Remove-Item -Recurse -Force $packages }
    New-Item -ItemType Directory -Force $packages | Out-Null
    Invoke-Native 'vpk download' 'dotnet' @('vpk', 'download', 'github', '--repoUrl', $repo, '--token', $token, '-o', $packages) -AllowFailure
    if ($LASTEXITCODE -ne 0) { Write-Warning 'No earlier release downloaded: this one has no delta package.' }

    $pack = @('vpk', 'pack', '--packId', $packId, '--packVersion', $Version, '--packDir', $publish,
        '--mainExe', 'Pulse.exe', '--packTitle', 'Pulse', '--packAuthors', 'BLINT15',
        '--icon', 'src\Pulse.App\Assets\Pulse.ico', '--runtime', 'win-x64', '--framework', 'net10.0-x64-desktop',
        '--shortcuts', 'StartMenuRoot', '-o', $packages)
    if ($Notes) { $pack += @('--releaseNotes', (Resolve-Path $Notes).Path) }
    Invoke-Checked 'vpk pack' $pack

    Invoke-Native 'git tag' 'git' @('tag', '-a', $tag, '-m', "Pulse $Version")
    Invoke-Native 'pushing the tag' 'git' @('push', 'origin', $tag)

    $upload = @('vpk', 'upload', 'github', '--repoUrl', $repo, '--token', $token, '-o', $packages,
        '--releaseName', "Pulse $Version", '--tag', $tag)
    if (-not $Draft) { $upload += '--publish' }
    Invoke-Checked 'vpk upload' $upload

    Write-Host "Released: $repo/releases/tag/$tag"
}
finally {
    Pop-Location
}
