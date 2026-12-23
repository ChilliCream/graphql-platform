---
title: "IS_FIELDS_HAS_CONTEXT_PATH"
description: "Composition reports IS_FIELDS_HAS_CONTEXT_PATH when the field argument of an @is directive contains a context path."
---

The `@is` directive maps an argument of a lookup to a field selection of the entity that the lookup returns. That selection reads fields of the entity, so it cannot start at a context. Composition reports this error when the `field` argument contains a context path such as `$tenantContext.id`.

# Example

The Tenants source schema maps the argument `tenant` of `Query.tenantById` with a selection that starts at the context `tenantContext`.

```graphql
# Source schema: Tenants
type Query {
  tenantById(tenant: ID! @is(field: "$tenantContext.id")): Tenant @lookup
}

type Tenant @context(name: "tenantContext") {
  id: ID!
}
```

Composition reports:

```text
The @is directive on argument 'Query.tenantById(tenant:)' in schema 'Tenants' contains a context path. A context path is only allowed in the 'field' argument of the @require directive.
```

# Fix

Remove the context path and select the field of the entity, here `id`. To read a value from a context, use `@require` on a field instead of `@is` on a lookup argument.

```graphql
# Source schema: Tenants
type Query {
  tenantById(tenant: ID! @is(field: "id")): Tenant @lookup
}

type Tenant @context(name: "tenantContext") {
  id: ID!
}
```

# See also

- [Entities and Lookups](../entities-and-lookups.md)
