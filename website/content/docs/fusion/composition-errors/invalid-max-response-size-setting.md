---
title: "INVALID_MAX_RESPONSE_SIZE_SETTING"
description: "Composition reports INVALID_MAX_RESPONSE_SIZE_SETTING when the maxResponseSize composition setting is not a non-negative finite number."
---

The `maxResponseSize` setting in the `merger` section of the composition settings is the maximum estimated number of fields in a response. It must be a finite JSON number of zero or more. Composition checks the settings before it merges the source schemas, also when `GraphQLCompositionSettings` passes them in with Aspire, and reports the first invalid setting only.

# Example

The composition settings of the Fusion archive set `maxResponseSize` to the string `"10000"` in place of a number.

```json
{
  "merger": {
    "maxResponseSize": "10000"
  }
}
```

Composition reports:

```text
The 'maxResponseSize' composition setting must be a non-negative finite number ("10000").
```

# Fix

Write `maxResponseSize` as a number of zero or more. Remove the setting to leave it unspecified.

```json
{
  "merger": {
    "maxResponseSize": 10000
  }
}
```

# See also

- [Cost Analysis](../cost-analysis.md)
