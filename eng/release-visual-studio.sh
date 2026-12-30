#!/usr/bin/env bash
# Usage: eng/release-visual-studio.sh   (on Windows, after eng/release.sh made artifacts/release)
# Makes the extension of Visual Studio with the programs of the release, in artifacts/visual-studio-release, and looks at what is in it.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
export ContinuousIntegrationBuild=true

for runtime in win-x64 win-arm64; do
  for program in pgdt pgdt-language-server; do
    rm -rf "artifacts/dist/$program-$runtime"
    mkdir -p "artifacts/dist/$program-$runtime"
    tar -xzf "artifacts/release/programs/$program-$runtime.tar.gz" -C "artifacts/dist/$program-$runtime"
  done
done

release=artifacts/visual-studio-release
rm -rf artifacts/visual-studio-release artifacts/bin/PGDT.VisualStudio/release
mkdir -p "$release"
dotnet build extensions/visualstudio/PGDT.VisualStudio --configuration Release
cp artifacts/bin/PGDT.VisualStudio/release/PGDT.VisualStudio.vsix "$release/pgdt-visual-studio.vsix"
(cd "$release" && sha256sum pgdt-visual-studio.vsix > SHA256SUMS && sha256sum --check SHA256SUMS)
node eng/check-visual-studio.mjs "$release/pgdt-visual-studio.vsix"
