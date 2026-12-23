---
title: "INVALID_MAX_TYPE_COST_SETTING"
description: "Composition reports INVALID_MAX_TYPE_COST_SETTING when the maxTypeCost composition setting is not a non-negative finite number."
---

The `maxTypeCost` setting in the `merger` section of the composition settings is the maximum allowed type cost of an operation. It must be a finite JSON number of zero or more. Composition checks the settings before it merges the source schemas, also when `GraphQLCompositionSettings` passes them in with Aspire, and reports the first invalid setting only.

# Example

The composition settings of the Fusion archive set `maxTypeCost` to a negative number.

```json
{
  "merger": {
    "maxTypeCost": -1
  }
}
```

Composition reports:

```text
The 'maxTypeCost' composition setting must be a non-negative finite number (-1).
```

# Fix

Set `maxTypeCost` to a number of zero or more. Remove the setting to leave it unspecified.

```json
{
  "merger": {
    "maxTypeCost": 5000
  }
}
```

# See also

- [Cost Analysis](../cost-analysis.md)
