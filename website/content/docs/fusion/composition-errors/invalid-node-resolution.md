---
title: "INVALID_NODE_RESOLUTION"
description: "Composition reports INVALID_NODE_RESOLUTION when the nodeResolution composition setting is not Gateway or SourceSchema, or when SourceSchema is selected without global object identification."
---

The `nodeResolution` setting in the `merger` section of the composition settings selects who resolves `Query.node`: `Gateway` or `SourceSchema`. Composition checks the setting before it parses the source schemas, also when `GraphQLCompositionSettings` passes it in with Aspire, and reports the first problem it finds.

# Example

The composition settings of the Fusion archive select `SourceSchema` and do not enable global object identification.

```json
{
  "merger": {
    "nodeResolution": "SourceSchema"
  }
}
```

Composition reports:

```text
Source-schema node resolution requires global object identification to be enabled.
```

# Fix

Enable global object identification together with source-schema node resolution. With `nitro fusion compose`, pass `--enable-global-object-identification` and `--node-resolution source-schema`. With `nitro fusion settings set`, set `global-object-identification` to `true` and `node-resolution` to `source-schema`. With `GraphQLCompositionSettings` in Aspire, set `EnableGlobalObjectIdentification` to `true` and `NodeResolution` to `NodeResolution.SourceSchema`. Setting `nodeResolution` to `Gateway` instead also composes the example without diagnostics.

```json
{
  "merger": {
    "enableGlobalObjectIdentification": true,
    "nodeResolution": "SourceSchema"
  }
}
```

# Undefined node resolution modes

A `nodeResolution` that is a number other than the value of `Gateway` or `SourceSchema` is reported with the value:

```text
The node resolution mode '2' is invalid.
```

Set the value to `Gateway` or `SourceSchema`. With `GraphQLCompositionSettings` in Aspire, use `NodeResolution.Gateway` or `NodeResolution.SourceSchema`.

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
