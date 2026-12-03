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

# Other reports with this code

Composition also reports this code in two cases where the source schema parses:

- The source schema defines `@cost` without an argument named `weight`. Each member that applies `@cost` is reported with the message `The @cost directive must have a 'weight' argument of type String.`
- An argument of an applied `@listSize` directive has a value of the wrong kind, or `assumedSize` or `slicingArgumentDefaultValue` is negative. The messages are `The argument '<argument>' of the @listSize directive on field '<field>' in schema '<schema>' has an invalid value (<value>).` and `The argument '<argument>' of the @listSize directive on field '<field>' in schema '<schema>' must not be negative (<value>).`

# See also

- [Composition](../composition.md)
- [Specification: Invalid GraphQL](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-GraphQL)
