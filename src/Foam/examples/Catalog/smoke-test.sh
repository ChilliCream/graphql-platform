#!/bin/sh
set -eu

project_dir=$(CDPATH= cd -- "$(dirname -- "$0")" && pwd)
scratch=$(mktemp -d)
server_pid=

cleanup() {
    if [ -n "$server_pid" ]; then
        kill "$server_pid" 2>/dev/null || true
        wait "$server_pid" 2>/dev/null || true
    fi
    rm -rf "$scratch"
}
trap cleanup EXIT
trap 'exit 1' HUP INT TERM

DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production dotnet "$project_dir/bin/Release/net11.0/Catalog.dll" \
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
    sleep 0.1
done

request() {
    method=$1 route=$2 expected_status=$3 expected_body=$4
    shift 4
    status=$(curl -sS --max-time 5 -X "$method" -o "$scratch/body" -D "$scratch/headers" \
        -w '%{http_code}' "$@" "$base$route")
    body=$(cat "$scratch/body")
    if [ "$status" != "$expected_status" ] || [ "$body" != "$expected_body" ]; then
        printf '%s %s\nExpected HTTP %s %s\nReceived HTTP %s %s\n' \
            "$method" "$route" "$expected_status" "$expected_body" "$status" "$body" >&2
        exit 1
    fi
}

notebook='{"id":1,"name":"Notebook","categoryId":1,"isWritable":true}'
lamp='{"id":2,"name":"Desk Lamp","categoryId":2,"isWritable":false}'
missing_category='{"code":"category_not_found","categoryId":2}'
denied='{"code":"access_denied","productId":2}'
json='Content-Type: application/json'

request GET /products 200 "[$notebook,$lamp]"
request GET /products/1 200 "$notebook"
request GET /categories/1 200 '{"id":1,"name":"Stationery"}'
request GET /categories/2 404 "$missing_category"
request GET /products/1/details 200 '{"id":1,"name":"Notebook","categoryId":1,"categoryName":"Stationery","isWritable":true}'
request GET /products/999/details 404 '{"code":"product_not_found","productId":999}'
request GET /products/2/details 409 "$missing_category"

request PUT /products/2 403 "$denied" -H "$json" -d '{"name":"New Lamp","categoryId":1}'
request DELETE /products/2 403 "$denied"
request GET /products/2 200 "$lamp"

request POST /products 400 '{"code":"invalid_product","message":"Supply a name and a positive category ID."}' \
    -H "$json" -d '{"name":" ","categoryId":1}'
request POST /products 400 '' -H "$json" -d '{"id":14,"name":"Pencil","categoryId":1}'
request PUT /products/1 400 '' -H "$json" -d '{"isWritable":false,"name":"Notebook","categoryId":1}'
request POST /products 409 "$missing_category" -H "$json" -d '{"name":"Pencil","categoryId":2}'
request PUT /products/1 409 "$missing_category" -H "$json" -d '{"name":"Pencil","categoryId":2}'
request GET /products 200 "[$notebook,$lamp]"

pencil='{"id":3,"name":"Pencil","categoryId":1,"isWritable":true}'
blue_pencil='{"id":3,"name":"Blue Pencil","categoryId":1,"isWritable":true}'
missing_product='{"code":"product_not_found","productId":3}'
request POST /products 201 "$pencil" -H "$json" -d '{"name":"  Pencil  ","categoryId":1}'
location=$(tr -d '\r' <"$scratch/headers" | sed -n 's/^[Ll]ocation: //p')
if [ "$location" != '/products/3' ]; then
    printf 'Expected Location /products/3, received %s\n' "$location" >&2
    exit 1
fi
request PUT /products/3 200 "$blue_pencil" -H "$json" -d '{"name":"Blue Pencil","categoryId":1}'
request GET /products/3 200 "$blue_pencil"
request DELETE /products/3 204 ''
request GET /products/3 404 "$missing_product"
request PUT /products/3 404 "$missing_product" -H "$json" -d '{"name":"Pencil","categoryId":1}'
request DELETE /products/3 404 "$missing_product"

printf 'Catalog HTTP smoke test passed.\n'
