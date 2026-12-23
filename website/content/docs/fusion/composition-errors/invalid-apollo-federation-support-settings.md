---
title: "INVALID_APOLLO_FEDERATION_SUPPORT_SETTINGS"
description: "Composition reports INVALID_APOLLO_FEDERATION_SUPPORT_SETTINGS when the apolloFederationSupport setting of a source schema is not an object with a version of exactly 1.0 or 2.0."
---

The `apolloFederationSupport` setting in `extensions.chillicream` of the source schema settings must be an object that contains only the property `version`, and `version` must be the string `"1.0"` or `"2.0"`. Composition also requires `extensions` and `extensions.chillicream` to be objects when they are present, and the settings document itself to be an object. It checks the settings of each source schema before it parses the SDL and reports the first problem it finds.

# Example

The settings of the Reviews source schema set `version` to `"2"`.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "2"
      }
    }
  }
}
```

Composition reports:

```text
The source schema setting '$.extensions.chillicream.apolloFederationSupport.version' for source schema 'Reviews' has unsupported version '2'. The supported versions are '1.0' and '2.0'.
```

# Fix

Set `version` to `"2.0"`. The value must match exactly: `" 2.0"` and `"2"` are reported.

```json
{
  "name": "Reviews",
  "transports": {
    "http": {
      "url": "https://reviews.example.com/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "2.0"
      }
    }
  }
}
```

# Other messages

The message names the path of the invalid setting. A setting that has the wrong JSON type is reported with the type that composition found:

```text
The source schema setting '$.extensions.chillicream.apolloFederationSupport.version' for source schema 'Reviews' must be a string, but found 'Number'.
The source schema setting '$.extensions.chillicream.apolloFederationSupport' for source schema 'Reviews' must be an object, but found 'String'.
```

The same message with the path `$`, `$.extensions` or `$.extensions.chillicream` reports a setting at that path that is not an object. An `apolloFederationSupport` object that is empty or has a property other than `version` is reported with:

```text
The source schema setting '$.extensions.chillicream.apolloFederationSupport' for source schema 'Reviews' must be an object containing only the 'version' property.
```

# See also

- [Apollo Federation Connector](../connectors/apollofederation.md)
