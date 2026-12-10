---
title: "INVALID_ENUM_VALUES_MERGE_BEHAVIOR"
description: "Composition reports INVALID_ENUM_VALUES_MERGE_BEHAVIOR when the enumValuesMergeBehavior composition setting is not one of Auto, Strict or Union."
---

The `enumValuesMergeBehavior` setting in the `merger` section of the composition settings selects how composition merges an enum type that several source schemas define. Composition checks that the value is `Auto`, `Strict` or `Union` before it parses the source schemas, also when `GraphQLCompositionSettings` passes the value in with Aspire.

# Example

The composition settings of the Fusion archive set `enumValuesMergeBehavior` to the number `3`, which is not one of the three values.

```json
{
  "merger": {
    "enumValuesMergeBehavior": 3
  }
}
```

Composition reports:

```text
The enum values merge behavior '3' is invalid.
```

# Fix

Set `enumValuesMergeBehavior` to `Union`. `Auto` and `Strict` are the other values that compose. The command `nitro fusion settings set enum-values-merge-behavior` changes the setting in an archive and takes `auto`, `strict` or `union`.

```json
{
  "merger": {
    "enumValuesMergeBehavior": "Union"
  }
}
```

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
