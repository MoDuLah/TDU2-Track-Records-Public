param(
    [string]$Python = 'python'
)

$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'build_release.ps1') -Edition Public -Python $Python
