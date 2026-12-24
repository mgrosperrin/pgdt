#!/usr/bin/env bash
# Usage: eng/build.sh [build|unit|integration|format|all]   (default: build then unit)
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."

build()       { dotnet build PGDT.slnx --configuration Release; }
unit()        { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Unit; }
integration() { dotnet test PGDT.slnx --configuration Release --no-build --filter Category=Integration; }
# dotnet format loads the projects in Debug, and needs the source generator to exist there.
format()      { dotnet build src/PGDT.Messages.Generator; dotnet format PGDT.slnx --verify-no-changes; }

case "${1:-default}" in
  default)     build; unit ;;
  build)       build ;;
  unit)        build; unit ;;
  integration) build; integration ;;
  format)      format ;;
  all)
    export PGDT_PG_VERSIONS="${PGDT_PG_VERSIONS:-15,16,17,18,19}" PGDT_REQUIRE_DOCKER=1
    format; build; unit; integration ;;
  *) echo "Unknown target: $1 (expected build, unit, integration, format or all)" >&2; exit 2 ;;
esac
