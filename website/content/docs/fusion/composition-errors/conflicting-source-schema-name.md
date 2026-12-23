---
title: "CONFLICTING_SOURCE_SCHEMA_NAME"
description: "Composition reports CONFLICTING_SOURCE_SCHEMA_NAME when the name of a source schema that is composed into an archive converts to the same constant-case name as a differently written name in the archive."
---

Composition converts the name of each source schema to constant case, so that `product-catalog` and `ProductCatalog` both become `PRODUCT_CATALOG`. It rejects a source schema that is composed into an existing archive when its converted name equals that of a source schema in the archive that is written differently, and it stops at the first such conflict.

# Example

The archive of the gateway contains the source schema `product-catalog`.

```json
{
  "name": "product-catalog",
  "transports": {
    "http": {
      "url": "https://product-catalog.example.com/graphql"
    }
  }
}
```

A source schema with these settings is composed into the archive. Its name is written differently.

```json
{
  "name": "ProductCatalog",
  "transports": {
    "http": {
      "url": "https://product-catalog.example.com/graphql"
    }
  }
}
```

Composition reports:

```text
'ProductCatalog' conflicts with the existing source schema name 'product-catalog'. Either rename 'ProductCatalog' to 'product-catalog' if they are the same, or rename 'ProductCatalog' to something else if they are different.
```

# Fix

If both settings describe the same source schema, use the name that the archive already has. A source schema with exactly the same name as one in the archive replaces it.

```json
{
  "name": "product-catalog",
  "transports": {
    "http": {
      "url": "https://product-catalog.example.com/graphql"
    }
  }
}
```

If they are two different source schemas, rename the new one to a name that does not convert to the same constant-case name, for example `catalog-search`.

# See also

- [nitro fusion compose](../cli.md#nitro-fusion-compose)
