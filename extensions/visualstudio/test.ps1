#!/usr/bin/env pwsh
# Tests the extension in the experimental instance of Visual Studio: do not use the mouse or the keyboard meanwhile.
# It needs the packages of PGDT (eng/build.ps1 local-feed) and an experimental instance that is closed.
param([switch] $NoDeploy, [string] $Filter)
$ErrorActionPreference = 'Stop'
if (-not $NoDeploy) {
    & "$PSScriptRoot/deploy.ps1"
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
$arguments = @('test', "$PSScriptRoot/PGDT.VisualStudio.IntegrationTests", '--logger', 'console;verbosity=normal')
if ($Filter) { $arguments += @('--filter', $Filter) }
dotnet @arguments
exit $LASTEXITCODE
