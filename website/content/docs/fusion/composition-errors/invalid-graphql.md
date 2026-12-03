---
title: "INVALID_GRAPHQL"
description: "Composition reports INVALID_GRAPHQL when a source schema or its source schema extensions are not valid GraphQL."
---

Composition parses each source schema before it validates it. It reports this error with the message of the parser when a source schema is not valid GraphQL, and with the same code when the source schema extensions are not valid GraphQL. Fix the SDL in the named source schema and export it again. See [Getting Started](../getting-started.md) for how to export a source schema.

# Example

The Reviews source schema has a colon in place of the closing parenthesis of the arguments of `Query.reviewById`.

```graphql
# Source schema: Reviews
type Query { reviewById(id: ID!: Review }
type Review { id: ID! }
```

Composition reports:

```text
Invalid GraphQL in source schema. Exception message: Expected a `Name`-token, but found a `Colon`-token..
```

# Fix

Close the arguments of `Query.reviewById` with a parenthesis before the colon of the return type.

```graphql
# Source schema: Reviews
type Query {
  reviewById(id: ID!): Review
}
type Review {
  id: ID!
}
```

# Invalid directive definitions

Composition also reports this code for a locally declared directive definition that is invalid. A local `@cost` definition without a `weight` argument of type `String` is reported with the message `The @cost directive must have a 'weight' argument of type String.`, the source schema name and the usage coordinate.

# See also

- [Composition](../composition.md)
- [Specification: Invalid GraphQL](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-GraphQL)
