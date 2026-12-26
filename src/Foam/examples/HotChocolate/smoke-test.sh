#!/bin/sh
# Starts a fresh server, compares its schema with schema.graphql, then sends the requests of README.md
# and compares the answers with the ones in README.md.
set -eu

project_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
scratch=$(mktemp -d "${TMPDIR:-$project_dir/obj}/smoke-test.XXXXXX")
server_pid=

cleanup() {
    if [ -n "$server_pid" ]; then
        kill "$server_pid" 2>/dev/null || true
        wait "$server_pid" 2>/dev/null || true
    fi
    rm -rf "${scratch:?}"
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM

# Writes the request number 1 to 1.graphql and its answer to 1.expected.json.
awk -v dir="$scratch" '
    /^```graphql$/ { file = dir "/" ++count ".graphql"; next }
    /^```json$/ { file = dir "/" count ".expected.json"; next }
    /^```/ { file = ""; next }
    file { print > file }
' "$project_dir/README.md"

DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production \
    dotnet "$project_dir/bin/Release/net11.0/Projects.GraphQL.dll" \
    --urls http://127.0.0.1:0 >"$scratch/server.log" 2>&1 &
server_pid=$!

attempt=0
while :; do
    base=$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9][0-9]*\).*/\1/p' "$scratch/server.log")
    if [ -n "$base" ]; then
        break
    fi
    if ! kill -0 "$server_pid" 2>/dev/null || [ "$attempt" -ge 200 ]; then
        cat "$scratch/server.log" >&2
        exit 1
    fi
    attempt=$((attempt + 1))
    sleep 0.2
done

curl -sS --max-time 5 -o "$scratch/schema.graphql" "$base/graphql/schema.graphql"
if ! diff -u "$project_dir/schema.graphql" "$scratch/schema.graphql" >&2; then
    printf 'The schema of the server differs from schema.graphql.\n' >&2
    exit 1
fi

number=1
while [ -f "$scratch/$number.graphql" ]; do
    jq -Rs '{ query: . }' "$scratch/$number.graphql" >"$scratch/body.json"
    curl -sS --max-time 5 -H 'Content-Type: application/json' --data-binary "@$scratch/body.json" \
        "$base/graphql" | jq . >"$scratch/$number.actual.json"
    jq . "$scratch/$number.expected.json" >"$scratch/$number.json"
    if ! diff -u "$scratch/$number.json" "$scratch/$number.actual.json" >&2; then
        printf 'Request %s of README.md has another answer:\n' "$number" >&2
        cat "$scratch/$number.graphql" >&2
        exit 1
    fi
    number=$((number + 1))
done
if [ "$number" -eq 1 ]; then
    printf 'README.md has no request.\n' >&2
    exit 1
fi

printf 'Hot Chocolate smoke test passed: the schema and %s requests.\n' "$((number - 1))"
