# Shared package caches

The devcontainers use Docker named volumes shared across clones and the
`cloud`, `graphql-platform`, and `graphql-platform-commercial` repositories on
one Docker engine. No organization account is needed to create the volumes.

| Volume | Contents |
| --- | --- |
| `chillicream-nuget-cache` | NuGet packages, HTTP cache, and scratch/lock files |
| `chillicream-npm-cache` | npm's content-addressed download cache (`_cacache`) |

NuGet uses the same `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, and `NUGET_SCRATCH`
paths in each fullstack container. Concurrent restores share NuGet's lock files.
The npm cache excludes expanded `npx` installations and logs. Project build
outputs, `node_modules`, credentials, and database volumes remain separate.

Rebuild the devcontainer to enable the mounts. Existing container-local caches
are not migrated; the shared caches fill during subsequent restores and installs.
The volumes survive container rebuilds and can be reused by other checkouts.
Clearing either shared cache affects every container using it. Stop package
operations in all participating containers before clearing a shared cache.
