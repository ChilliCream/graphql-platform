# Shared devcontainer volumes

The devcontainers use Docker named volumes shared across clones and the
`cloud`, `graphql-platform`, and `graphql-platform-commercial` repositories on
one Docker engine. No organization account is needed to create the volumes.

| Volume | Contents |
| --- | --- |
| `chillicream-nuget-cache` | NuGet packages, HTTP cache, and scratch/lock files |
| `chillicream-npm-cache` | npm's content-addressed download cache (`_cacache`) |
| `chillicream-gh-config` | GitHub CLI configuration and file-based authentication |

NuGet uses the same `NUGET_PACKAGES`, `NUGET_HTTP_CACHE_PATH`, and `NUGET_SCRATCH`
paths in each fullstack container. Concurrent restores share NuGet's lock files.
The npm cache excludes expanded `npx` installations and logs. Project build
outputs, `node_modules`, agent configuration, and database volumes remain separate.

Rebuild the devcontainer to enable the mounts. Existing container-local caches
are not migrated; the shared caches fill during subsequent restores and installs.
The volumes survive container rebuilds and can be reused by other checkouts.
Clearing either shared cache affects every container using it. Stop package
operations in all participating containers before clearing a shared cache.

GitHub CLI uses the shared `GH_CONFIG_DIR` volume in every container. Sign in once
with `gh auth login --insecure-storage` to persist authentication in that volume
instead of a container-local keyring. Account switching, logout, aliases, and
preferences apply to all participating containers. Copilot CLI can reuse this
login when no higher-priority Copilot credentials are configured and the token
is supported by Copilot.

Existing per-devcontainer GitHub CLI volumes are retained and are not migrated
into the shared volume. Deleting the shared volume removes its saved login.
