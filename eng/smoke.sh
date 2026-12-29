#!/bin/sh
# Checks that a build of pgdt works on this machine: it starts, and its native parser loads.
# Usage: eng/smoke.sh <path of pgdt>
set -eu
pgdt="$1"
folder="$(mktemp -d)"
trap 'rm -rf "$folder"' EXIT
echo 'CREATE TABLE smoke (id int PRIMARY KEY);' > "$folder/smoke.sql"
echo '{ "schemaVersion": 1, "output": "smoke.pgpac", "items": [ { "kind": "build", "path": "smoke.sql" } ] }' > "$folder/smoke.json"
"$pgdt" version --output json
"$pgdt" version --locale fr
"$pgdt" compile --manifest "$folder/smoke.json"
"$pgdt" compare --source "$folder/smoke.pgpac" --target "$folder/smoke.pgpac" --fail-on-diff
