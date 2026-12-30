#!/usr/bin/env pwsh
# Builds the extension and installs it in the experimental instance of Visual Studio, never in the normal one.
# Close the experimental instance first. -NoPrograms keeps the language server and pgdt of the last time. MSBuild.exe is needed: 'dotnet build' makes the VSIX but cannot install it.
param([string] $RootSuffix = 'Exp', [switch] $NoPrograms)
$ErrorActionPreference = 'Stop'
if (-not $RootSuffix) { throw 'A root suffix is needed: without one, this is the normal instance.' }
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -version '[18.0,19.0)' -requires Microsoft.VisualStudio.Workload.VisualStudioExtension -latest -property installationPath
if (-not $vs) { throw 'Visual Studio 2026 with the workload for extensions is needed.' }
if (-not $NoPrograms) {
    # The language server and pgdt, for this processor. The Bash of Git runs the script.
    $runtime = if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'win-arm64' } else { 'win-x64' }
    $bash = Join-Path (Split-Path (Split-Path (Get-Command git).Source)) 'bin/bash.exe'
    Push-Location "$PSScriptRoot/../.."
    try { & $bash eng/build.sh dist $runtime } finally { Pop-Location }
    if ($LASTEXITCODE) { exit $LASTEXITCODE }
}
function Deploy {
    & "$vs\MSBuild\Current\Bin\amd64\MSBuild.exe" "$PSScriptRoot\PGDT.VisualStudio\PGDT.VisualStudio.csproj" -restore -v:m -nologo -p:DeployExtension=true "-p:VSSDKTargetPlatformRegRootSuffix=$RootSuffix"
}
$instances = "$env:LOCALAPPDATA\Microsoft\VisualStudio\18.0_*$RootSuffix"
if (-not (Test-Path $instances)) {
    'Making the experimental instance'
    & "$vs\Common7\IDE\devenv.com" /rootsuffix $RootSuffix /updateconfiguration
    # Without settings, its first start asks a person to sign in and to choose colors.
    $first = Start-Process "$vs\Common7\IDE\devenv.exe" -ArgumentList "/rootsuffix $RootSuffix /resetsettings General.vssettings /nosplash /command File.Exit" -PassThru
    if (-not $first.WaitForExit(180000)) { 'It did not close alone'; $first.Kill() }
}
Deploy | Tee-Object -Variable log
if ($LASTEXITCODE) {
    # The program does not compile, for example.
    if (-not ($log -match 'VSSDK1031')) { exit $LASTEXITCODE }
    # VSSDK1031: MSBuild copied the files, and the instance did not see them. The installer of Visual Studio does the same work.
    'Trying again with the installer of Visual Studio'
    Get-ChildItem $instances -Directory | ForEach-Object { Join-Path $_ 'Extensions\PGDT contributors' } | Where-Object { Test-Path $_ } | Remove-Item -Recurse
    $vsix = Get-ChildItem "$PSScriptRoot/../../artifacts/bin/PGDT.VisualStudio" -Recurse -Filter *.vsix | Sort-Object LastWriteTime | Select-Object -Last 1
    $install = Start-Process "$vs\Common7\IDE\VSIXInstaller.exe" -ArgumentList '/quiet', "/rootSuffix:$RootSuffix", '/logFile:pgdt-deploy.log', "`"$($vsix.FullName)`"" -Wait -PassThru
    if ($install.ExitCode) { Get-Content "$env:TEMP\pgdt-deploy.log" | Select-Object -Last 40; exit $install.ExitCode }
}
# Makes Visual Studio read the registration of the extensions again at its next start.
& "$vs\Common7\IDE\devenv.com" /rootsuffix $RootSuffix /updateconfiguration
"Done. Start it with: & '$vs\Common7\IDE\devenv.exe' /rootsuffix $RootSuffix"
