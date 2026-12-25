#!/usr/bin/env pwsh
# Usage: eng/build.ps1 [build|unit|integration|sdk|local-feed|format|all]   (default: build then unit)
# The builds that need no .NET come from eng/build.sh dist, on Linux or with Git Bash.
param(
    [ValidateSet('default', 'build', 'unit', 'integration', 'sdk', 'local-feed', 'format', 'all')]
    [string] $Target = 'default'
)

$ErrorActionPreference = 'Stop'

function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}

function Build { Invoke-DotNet build PGDT.slnx --configuration Release }
function Test([string] $Category) {
    Invoke-DotNet test PGDT.slnx --configuration Release --no-build --filter "Category=$Category"
}
# Puts PGDT.Sdk, PGDT.Templates and PGDT.Tool in artifacts/local-feed. NuGet keeps the extracted copy of a version: forget it.
function LocalFeed {
    Invoke-DotNet build src/PGDT.Sdk --configuration Release
    Invoke-DotNet build src/PGDT.Templates --configuration Release
    Invoke-DotNet pack src/PGDT.Cli --configuration Release
    $packages = (& dotnet nuget locals global-packages --list --force-english-output) -replace '^[^:]*: ', ''
    $extracted = Join-Path $packages 'pgdt.sdk'
    if (Test-Path $extracted) { Remove-Item $extracted -Recurse -Force }
}
# dotnet format loads the projects in Debug, and needs the source generator to exist there.
function Format { Invoke-DotNet build src/PGDT.Messages.Generator; Invoke-DotNet format PGDT.slnx --verify-no-changes }

Push-Location (Join-Path $PSScriptRoot '..')
try {
    switch ($Target) {
        'default' { Build; Test Unit }
        'build' { Build }
        'unit' { Build; Test Unit }
        'integration' { Build; Test Integration }
        # Builds projects with the packages of the local feed, as a user does.
        'sdk' { Build; Test Build }
        'local-feed' { LocalFeed }
        'format' { Format }
        'all' {
            if (-not $env:PGDT_PG_VERSIONS) { $env:PGDT_PG_VERSIONS = '15,16,17,18,19' }
            $env:PGDT_REQUIRE_DOCKER = '1'
            Format; Build; Test Unit; Test Build; Test Integration
        }
    }
}
finally {
    Pop-Location
}
