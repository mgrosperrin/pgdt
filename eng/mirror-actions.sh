#!/usr/bin/env bash
# Copies the actions to a checkout of a repository that only has them, which the GitHub Marketplace requires.
# usage: eng/mirror-actions.sh <folder of the other checkout>
# It commits and pushes nothing. setup-pgdt is at the root of the other repository, and each action in its folder.
set -euo pipefail

target="${1:?Give the folder of the other checkout}"
[ -d "$target/.git" ] || { echo "$target is not the root of a Git checkout" >&2; exit 2; }
source="$(cd "$(dirname "$0")/../actions" && pwd)"

for action in setup-pgdt build report script publish; do
  mkdir -p "$target/$action"
  cp "$source/$action/action.yml" "$source/$action/main.js" "$target/$action/"
done
mkdir -p "$target/dist"
cp "$source"/dist/* "$target/dist/"
cp "$source/README.md" "$source/../LICENSE" "$target/"
printf '{\n  "private": true,\n  "type": "module"\n}\n' > "$target/package.json"
sed 's:main\: main.js:main\: setup-pgdt/main.js:' "$source/setup-pgdt/action.yml" > "$target/action.yml"
echo "Copied to $target. Look at the changes, then commit them and move the tags."
