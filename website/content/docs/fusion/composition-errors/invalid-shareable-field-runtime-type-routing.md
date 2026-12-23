---
title: "INVALID_SHAREABLE_FIELD_RUNTIME_TYPE_ROUTING"
description: "Composition reports INVALID_SHAREABLE_FIELD_RUNTIME_TYPE_ROUTING when the shareableFieldRuntimeTypeRouting composition setting is not SourceLocal or CommonRuntimeTypes."
---

The `shareableFieldRuntimeTypeRouting` setting in the `apolloFederationCompatibility` section of the composition settings selects how the gateway routes type-conditioned selections on a shareable field with an abstract result type. Composition checks that the value is `SourceLocal` or `CommonRuntimeTypes` before it parses the source schemas, also when `GraphQLCompositionSettings` passes the value in with Aspire.

# Example

The composition settings of the Fusion archive set `shareableFieldRuntimeTypeRouting` to the number `2`, which is not one of the two values.

```json
{
  "apolloFederationCompatibility": {
    "shareableFieldRuntimeTypeRouting": 2
  }
}
```

Composition reports:

```text
The shareable field runtime type routing mode '2' is invalid.
```

# Fix

Set `shareableFieldRuntimeTypeRouting` to `CommonRuntimeTypes`. `SourceLocal` is the other value that composes. With `GraphQLCompositionSettings` in Aspire, set `ShareableFieldRuntimeTypeRouting` to `ShareableFieldRuntimeTypeRouting.SourceLocal` or `ShareableFieldRuntimeTypeRouting.CommonRuntimeTypes`. The command `nitro fusion settings set shareable-field-runtime-type-routing` changes the setting in an archive and takes `source-local` or `common-runtime-types`.

```json
{
  "apolloFederationCompatibility": {
    "shareableFieldRuntimeTypeRouting": "CommonRuntimeTypes"
  }
}
```

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
