#!/usr/bin/env pwsh
# Usage: eng/build.ps1 [build|unit|integration|format|all]   (default: build then unit)
param(
    [ValidateSet('default', 'build', 'unit', 'integration', 'format', 'all')]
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
# dotnet format loads the projects in Debug, and needs the source generator to exist there.
function Format { Invoke-DotNet build src/PGDT.Messages.Generator; Invoke-DotNet format PGDT.slnx --verify-no-changes }

Push-Location (Join-Path $PSScriptRoot '..')
try {
    switch ($Target) {
        'default' { Build; Test Unit }
        'build' { Build }
        'unit' { Build; Test Unit }
        'integration' { Build; Test Integration }
        'format' { Format }
        'all' {
            if (-not $env:PGDT_PG_VERSIONS) { $env:PGDT_PG_VERSIONS = '15,16,17,18,19' }
            $env:PGDT_REQUIRE_DOCKER = '1'
            Format; Build; Test Unit; Test Integration
        }
    }
}
finally {
    Pop-Location
}
