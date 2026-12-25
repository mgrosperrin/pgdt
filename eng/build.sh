#!/usr/bin/env bash
# Usage: eng/build.sh [build|unit|integration|sdk|local-feed|format|all]   (default: build then unit)
#        eng/build.sh dist <runtime identifier>...   (such as linux-x64)
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

build()       { dotnet build PGDT.slnx --configuration Release; }
unit()        { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Unit; }
integration() { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Integration; }
# Builds projects with the packages of the local feed, as a user does.
sdk()         { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Build; }
# Puts PGDT.Sdk, PGDT.Templates and PGDT.Tool in artifacts/local-feed. NuGet keeps the extracted copy of a version: forget it.
local_feed() {
  dotnet build src/PGDT.Sdk --configuration Release
  dotnet build src/PGDT.Templates --configuration Release
  dotnet pack src/PGDT.Cli --configuration Release
  local packages
  packages="$(dotnet nuget locals global-packages --list --force-english-output)"
  rm -rf "${packages#*: }/pgdt.sdk"
}
# One file for each platform, that needs no .NET. It has no ICU, which small Linux images do not have: PGDT compares
# and writes texts in the same way everywhere, and its own messages do not need it.
dist() {
  local runtime folder
  for runtime in "$@"; do
    folder="artifacts/dist/$runtime"
    rm -rf "$folder"
    dotnet publish src/PGDT.Cli --configuration Release --runtime "$runtime" --self-contained --output "$folder" \
      -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true \
      -p:InvariantGlobalization=true -p:PredefinedCulturesOnly=false
    find "$folder" -name '*.xml' -delete
    if [ -f "$folder/PGDT.Cli.exe" ]; then mv "$folder/PGDT.Cli.exe" "$folder/pgdt.exe"; else mv "$folder/PGDT.Cli" "$folder/pgdt"; fi
    cp LICENSE THIRD-PARTY-NOTICES.md "$folder/"
    tar -czf "artifacts/dist/pgdt-$runtime.tar.gz" -C "$folder" .
  done
}
# dotnet format loads the projects in Debug, and needs the source generator to exist there.
format()      { dotnet build src/PGDT.Messages.Generator; dotnet format PGDT.slnx --verify-no-changes; }

case "${1:-default}" in
  default)     build; unit ;;
  build)       build ;;
  unit)        build; unit ;;
  integration) build; integration ;;
  sdk)         build; sdk ;;
  local-feed)  local_feed ;;
  format)      format ;;
  dist)        shift; [ $# -gt 0 ] || { echo "Give one runtime identifier or more, such as linux-x64" >&2; exit 2; }; dist "$@" ;;
  all)
    export PGDT_PG_VERSIONS="${PGDT_PG_VERSIONS:-15,16,17,18,19}" PGDT_REQUIRE_DOCKER=1
    format; build; unit; sdk; integration ;;
  *) echo "Unknown target: $1 (expected build, unit, integration, sdk, local-feed, format, dist or all)" >&2; exit 2 ;;
esac
