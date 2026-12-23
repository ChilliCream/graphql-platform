---
title: "INVALID_COST_PLAN_CACHE_SIZE_SETTING"
description: "Composition reports INVALID_COST_PLAN_CACHE_SIZE_SETTING when the costPlanCacheSize composition setting is not a positive integer."
---

The `costPlanCacheSize` setting in the `merger` section of the composition settings is the maximum number of compiled cost plans that the gateway caches per schema. It must be a JSON integer between 1 and 2147483647. Composition checks the settings before it merges the source schemas, also when `GraphQLCompositionSettings` passes them in with Aspire, and reports the first invalid setting only.

# Example

The composition settings of the Fusion archive set `costPlanCacheSize` to zero.

```json
{
  "merger": {
    "costPlanCacheSize": 0
  }
}
```

Composition reports:

```text
The 'costPlanCacheSize' composition setting must be a positive integer (0).
```

# Fix

Set `costPlanCacheSize` to an integer of one or more. Remove the setting to leave it unspecified.

```json
{
  "merger": {
    "costPlanCacheSize": 256
  }
}
```

# See also

- [Cost Analysis](../cost-analysis.md)
