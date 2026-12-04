<#
.SYNOPSIS
  Produce a runnable folder: artifacts\publish\Pulse.exe (framework-dependent, win-x64).
.PARAMETER ReadyToRun
  Precompile for faster startup (downloads the crossgen package on first use).
.NOTES
  Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less UTF-8 as ANSI.
#>
param([switch]$ReadyToRun)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'artifacts\publish'

$publishArgs = @(
    'publish', (Join-Path $root 'src\Pulse.App\Pulse.App.csproj'),
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', 'false',
    '-o', $out
)
if ($ReadyToRun) { $publishArgs += '-p:PublishReadyToRun=true' }

dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "Done: $out\Pulse.exe"
