---
title: "UNSATISFIABLE_QUERY_PATH"
description: "Composition reports UNSATISFIABLE_QUERY_PATH when a field is reachable from a root field but no source schema can resolve it through the available lookups."
---

Composition checks that every field of the composite schema can be resolved on every path from the root types. It reports this error when a path reaches a field that no source schema can serve with the available `@lookup` and `@key` definitions. The message lists the reasons the options failed, and each nested line is the reason its parent option failed. Source-schema node resolution reports a warning instead for a composite `Node` type that the source dispatcher does not cover.

# Example

Clients reach `Order` through `Query.orders` of the Orders source schema and ask for `Order.shippingAddress`, which only the Shipping source schema defines. Shipping has no lookup for `Order`, so the gateway cannot move from Orders to Shipping.

```graphql
# Source schema: Orders
type Query {
  orders: [Order]
  orderById(id: ID!): Order @lookup @internal
}

type Order @key(fields: "id") {
  id: ID!
  number: String
}
```

```graphql
# Source schema: Shipping
type Query {
  shippedOrders: [Order]
}

type Order @key(fields: "id") {
  id: ID!
  shippingAddress: String
}
```

Composition reports:

```text
Unable to access the field 'Order.shippingAddress'.
  Unable to transition between schemas 'ORDERS' and 'SHIPPING' for access to field 'SHIPPING:Order.shippingAddress<String>'.
    No lookups found for type 'Order' in schema 'SHIPPING'.
```

# Fix

Add a lookup for `Order` to the Shipping source schema. With the lookup, the gateway fetches `Order.shippingAddress` by the key `id` of an order that it received from Orders. Marking the lookup with `@internal` keeps it out of the composite schema.

```graphql
# Source schema: Shipping
type Query {
  orderById(id: ID!): Order @lookup @internal
  shippedOrders: [Order]
}

type Order @key(fields: "id") {
  id: ID!
  shippingAddress: String
}
```

# Source-schema node resolution

With source-schema node resolution, composition reports a composite `Node` type that the `Node` dispatcher of a source schema does not cover as a warning with this code instead of an error. The source resolver then returns `null` or an error for that type at runtime. Confirm that this behavior is intended. See [Configure node resolution](../connectors/apollofederation.md#configure-node-resolution).

# Anatomy of the message

The top-level message names the unreachable field:

```text
Unable to access the field 'Order.shippingAddress'.
```

Underneath it, indented with two spaces per level, are the nested errors that the validator collected for each option it tried. Common nested messages and what they signal:

| Nested message shape                                                                                                                         | What it means                                                                                                                                                                                |
| -------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Unable to transition between schemas '<from>' and '<to>' for access to field '<coordinate>'.`                                               | The validator wanted to hop from one source schema to another to fetch the field, but transitioning failed. The reason for the failure appears as a further nested child under this message. |
| `No lookups found for type '<type>' in schema '<schema>'.`                                                                                   | A specific reason a transition failed: the target source schema has no `@lookup` for the entity at all.                                                                                      |
| `Unable to satisfy the requirement '<selection>' for lookup '<lookup>' in schema '<schema>'.`                                                | A `@lookup` on the target source schema needs key fields that the parent type does not expose along this path.                                                                               |
| `Unable to satisfy the requirement '<selection>' on field '<coordinate>'.`                                                                   | A field's `@require` argument depends on fields the parent type does not expose along this path.                                                                                             |
| `Type '<type>' implements the 'Node' interface, but no source schema provides a non-internal 'Query.node<Node>' lookup field for this type.` | A type implements `Node` but no source schema exposes a `#!sdl node(id: ID!)` lookup that returns it.                                                                                        |

Indentation is meaningful: a nested message is the reason its parent option failed. Start at the leaves and work up.

# Showing the path the validator took

By default, the top-level message names the failed field but not the path the validator walked to reach it. Enable `IncludeSatisfiabilityPaths` to extend the message with the path:

```text
Unable to access the field 'Order.shippingAddress' on path 'accounts:Query.viewer<User> -> accounts:User.orders<Order>'.
```

Each path segment has the shape `<schemaName>:<TypeName>.<fieldName><<FieldTypeName>>`, and segments are joined with `->`. The form is verbose, but unambiguous: it tells you which source schema served each hop and which field type the validator ended up holding.

Set the option via the CLI flag during composition:

```shell
nitro fusion compose --include-satisfiability-paths
```

Paths add noise to short outputs and pay off on any non-trivial graph. Turn them on whenever an `UNSATISFIABLE_QUERY_PATH` error is hard to triage.

# Common causes and fixes

- **Missing `@lookup` for an entity in the target source schema.** A field on schema A returns an entity that is also defined in schema B, but B has no lookup that takes the entity's key. Add a lookup on B (typically `<entity>(id: ID!): <Entity>`) annotated with `@lookup`. See [Entities and Lookups](../entities-and-lookups.md).
- **Mismatched `@key` selections across source schemas.** The shared entity has different `@key` selection sets in different source schemas, so the validator cannot find a key both sides recognize. Align the key selection sets, or add additional `@key` directives so every key the producer uses is also a key the consumer recognizes.
- **`@require` reaches for a field that is not on the path.** A `@require(field: "...")` references parent fields that the validator cannot resolve given the path it took. Either expose the required field on the parent type along that path, or rewrite the requirement.
- **`Node` interface without a node lookup.** A type implements `Node` but no source schema exposes a `#!sdl node(id: ID!): Node` lookup that returns it. Add one in any source schema that owns the entity.

When you fix the root cause, both the top-level `UNSATISFIABLE_QUERY_PATH` diagnostic and its nested children disappear together.

# Temporarily ignoring a non-accessible field

When a field is intentionally non-accessible at the moment, for example during an incremental rollout, you can ask the validator to skip it instead of failing composition. Add the qualified field name and the path to skip under the source schema's `satisfiability.ignoredNonAccessibleFields` in its `<schema>-settings.json` file:

```json
{
  "satisfiability": {
    "ignoredNonAccessibleFields": {
      "Order.shippingAddress": [
        "accounts:Query.viewer<User> -> accounts:User.orders<Order>"
      ]
    }
  }
}
```

The key is `<TypeName>.<fieldName>`. Each value is a list of paths (matching exactly what `IncludeSatisfiabilityPaths` would print for that field) where the validator should skip the check. The field name and at least one of its paths must match for the error to be silenced. A listed field coordinate also silences [`UNREACHABLE_SOURCE_FIELD`](./unreachable-source-field.md) for that field, whatever paths it lists.

This setting lives in the per-source-schema settings file (e.g. `accounts-settings.json`), not in the archive-level composition settings.

> [!WARNING]
> Use this sparingly. It silences a real diagnostic without fixing the underlying gap, so leaving entries in place lets unsatisfiable shapes ship.

# See also

- [Entities and Lookups](../entities-and-lookups.md)
- [Specification: Unsatisfiable Query Path](https://graphql.github.io/graphql-federation-spec/draft/#sec-Unsatisfiable-Query-Path)
