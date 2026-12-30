#!/usr/bin/env pwsh
# Builds the extension and installs it in the experimental instance of Visual Studio, never in the normal one.
# Close the experimental instance first. MSBuild.exe is needed: 'dotnet build' makes the VSIX but cannot install it.
param([string] $RootSuffix = 'Exp')
$ErrorActionPreference = 'Stop'
if (-not $RootSuffix) { throw 'A root suffix is needed: without one, this is the normal instance.' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -version '[18.0,19.0)' -requires Microsoft.VisualStudio.Workload.VisualStudioExtension -latest -property installationPath
if (-not $vs) { throw 'Visual Studio 2026 with the workload for extensions is needed.' }
& "$vs\MSBuild\Current\Bin\amd64\MSBuild.exe" "$PSScriptRoot\PGDT.VisualStudio\PGDT.VisualStudio.csproj" -restore -v:m -nologo -p:DeployExtension=true "-p:VSSDKTargetPlatformRegRootSuffix=$RootSuffix"
if ($LASTEXITCODE) { exit $LASTEXITCODE }
# Makes Visual Studio read the registration of the extensions again at its next start.
& "$vs\Common7\IDE\devenv.com" /rootsuffix $RootSuffix /updateconfiguration
"Done. Start it with: & '$vs\Common7\IDE\devenv.exe' /rootsuffix $RootSuffix"
