#!/usr/bin/env bash
# Usage: eng/release.sh [<runtime identifier>...]   (without one, all of them)
# Makes everything that a release publishes in artifacts/release, and looks at what is in it. It publishes nothing.
# The extension of Visual Studio needs Windows: eng/release-visual-studio.sh makes it afterwards.
# Before it: npm ci in extensions/vscode and integrations/azure-pipelines. TAG is the tag of the release, such as v1.2.0.
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/.."
export ContinuousIntegrationBuild=true

runtimes=("$@")
[ $# -gt 0 ] || runtimes=(win-x64 win-arm64 linux-x64 linux-arm64 linux-musl-x64 osx-x64 osx-arm64)
if [ -n "${TAG:-}" ]; then node eng/set-version.mjs --check "${TAG#v}"; else node eng/set-version.mjs --check; fi
version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)"
release="$PWD/artifacts/release"
rm -rf "$PWD/artifacts/release"
rm -f "$PWD"/artifacts/local-feed/*.nupkg
mkdir -p "$release"/{nuget,programs,vscode,azure-pipelines,sbom}

echo "== NuGet packages"
eng/build.sh local-feed
cp artifacts/local-feed/PGDT.{Sdk,Templates,Tool}."$version".nupkg "$release/nuget/"

echo "== Programs"
eng/build.sh dist "${runtimes[@]}"
for runtime in "${runtimes[@]}"; do cp artifacts/dist/pgdt{,-language-server}-"$runtime".tar.gz "$release/programs/"; done

echo "== Extension of VS Code"
targets=()
for runtime in "${runtimes[@]}"; do
  case "$runtime" in
    win-*) targets+=("win32-${runtime#win-}") ;;
    osx-*) targets+=("darwin-${runtime#osx-}") ;;
    linux-musl-*) targets+=("alpine-${runtime#linux-musl-}") ;;
    *) targets+=("$runtime") ;;
  esac
done
(cd extensions/vscode && npm run --silent package -- "${targets[@]}")
for target in "${targets[@]}"; do mv "extensions/vscode/pgdt-$target.vsix" "$release/vscode/"; done

echo "== Extension of Azure DevOps"
(cd integrations/azure-pipelines && npm run --silent package)
mv integrations/azure-pipelines/*.vsix "$release/azure-pipelines/"

echo "== What each part is made of"
tools="$PWD/artifacts/tools"
[ -x "$tools/dotnet-CycloneDX" ] || dotnet tool install CycloneDX --version 6.2.0 --tool-path "$tools"
for project in PGDT.Cli PGDT.LanguageServer; do
  "$tools/dotnet-CycloneDX" "src/$project/$project.csproj" --output "$release/sbom" --filename "$project.cdx.json" --output-format Json \
    --set-version "$version" --exclude-dev --disable-package-restore --base-intermediate-output-path "$PWD/artifacts/obj" > /dev/null
done
# What a bundle has is in devDependencies: with it, these files also have the tools that made it.
for folder in extensions/vscode integrations/azure-pipelines actions; do
  (cd "$folder" && npm sbom --sbom-format cyclonedx --package-lock-only > "$release/sbom/$(basename "$folder").cdx.json")
done

# The notes of this version, or what is not released yet.
awk -v version="$version" '
  /^## \[/ { show = index($0, "[" version "]") > 0 || (!found && index($0, "[Unreleased]") > 0); if (index($0, "[" version "]") > 0) { found = 1; text = "" }; next }
  show { text = text $0 "\n" }
  END { printf "%s", text }' CHANGELOG.md > "$release/notes.md"
if [ -n "${TAG:-}" ] && ! grep -qF "## [$version]" CHANGELOG.md; then echo "error: CHANGELOG.md has no section [$version]" >&2; exit 1; fi

# The files of the GitHub release, which has no folders: the actions and those who download look for the name alone.
(cd "$release" && for file in programs/* vscode/* azure-pipelines/* sbom/*; do (cd "$(dirname "$file")" && sha256sum "$(basename "$file")"); done > SHA256SUMS)
node eng/check-release.mjs "$version" "${#runtimes[@]}"
echo "Everything is in artifacts/release"
