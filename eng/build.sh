#!/usr/bin/env bash
# Usage: eng/build.sh [build|unit|integration|sdk|local-feed|format|all]   (default: build then unit)
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

build()       { dotnet build PGDT.slnx --configuration Release; }
unit()        { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Unit; }
integration() { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Integration; }
# Builds projects with the packages of the local feed, as a user does.
sdk()         { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Build; }
# Puts PGDT.Sdk and PGDT.Templates in artifacts/local-feed. NuGet keeps the extracted copy of a version: forget it.
local_feed() {
  dotnet build src/PGDT.Sdk --configuration Release
  dotnet build src/PGDT.Templates --configuration Release
  local packages
  packages="$(dotnet nuget locals global-packages --list --force-english-output)"
  rm -rf "${packages#*: }/pgdt.sdk"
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
  all)
    export PGDT_PG_VERSIONS="${PGDT_PG_VERSIONS:-15,16,17,18,19}" PGDT_REQUIRE_DOCKER=1
    format; build; unit; sdk; integration ;;
  *) echo "Unknown target: $1 (expected build, unit, integration, sdk, local-feed, format or all)" >&2; exit 2 ;;
esac
