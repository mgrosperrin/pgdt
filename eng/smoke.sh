#!/bin/sh
# Checks that a build of pgdt works on this machine: it starts, and its native parser loads.
# Usage: eng/smoke.sh <path of pgdt> [<path of pgdt-language-server>]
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

if [ $# -gt 1 ]; then
  message() { printf 'Content-Length: %s\r\n\r\n%s' "${#1}" "$1"; }
  "$2" --version
  {
    message '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"locale":"fr"}}'
    message '{"jsonrpc":"2.0","method":"initialized","params":{}}'
    message '{"jsonrpc":"2.0","id":2,"method":"shutdown"}'
    # A client waits for the answers before it leaves.
    sleep 3
    message '{"jsonrpc":"2.0","method":"exit"}'
  } | "$2" > "$folder/answers"
  grep -q '"serverInfo"' "$folder/answers"
fi
