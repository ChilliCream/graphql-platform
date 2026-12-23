---
title: "INVALID_DEFAULT_LIST_SIZE_SETTING"
description: "Composition reports INVALID_DEFAULT_LIST_SIZE_SETTING when the defaultListSize composition setting is not an integer between 0 and 2147483647."
---

The `defaultListSize` setting in the `merger` section of the composition settings is the size that cost analysis assumes for a list field without `@listSize` information. It must be a JSON integer between 0 and 2147483647. Composition checks the settings before it merges the source schemas, also when `GraphQLCompositionSettings` passes them in with Aspire, and reports the first invalid setting only.

# Example

The composition settings of the Fusion archive set `defaultListSize` to a negative number.

```json
{
  "merger": {
    "defaultListSize": -1
  }
}
```

Composition reports:

```text
The 'defaultListSize' composition setting must be a non-negative integer no larger than 2147483647 (-1).
```

# Fix

Set `defaultListSize` to an integer of zero or more. Remove the setting to leave it unspecified. The command `nitro fusion settings set default-list-size` changes the setting in an archive.

```json
{
  "merger": {
    "defaultListSize": 100
  }
}
```

# Values that are not integers

A value that is a JSON string, a boolean, an object, an array, or a number with a decimal point is reported with its text from the settings file, for example `"abc"`, `1.5` or `1.0`:

```text
The 'defaultListSize' composition setting must be an integer (1.5).
```

A number written without a decimal point that is negative, larger than 2147483647 or written in exponent notation, for example `-1`, `9999999999` or `1e1`, is reported with the message of the example.

# See also

- [Cost Analysis](../cost-analysis.md)
