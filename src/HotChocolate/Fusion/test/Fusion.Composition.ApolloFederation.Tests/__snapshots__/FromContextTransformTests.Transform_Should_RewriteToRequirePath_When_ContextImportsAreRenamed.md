# Transform_Should_RewriteToRequirePath_When_ContextImportsAreRenamed

## Apollo Federation SDL

```graphql
schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.8"
    import: [
      "@key"
      { name: "@context", as: "@ctx" }
      { name: "@fromContext", as: "@fromCtx" }
      { name: "ContextFieldValue", as: "CtxValue" }
    ]
  ) {
  query: Query
}

type Query {
  user: User
  node: Node
  product: Product
}

type User @ctx(name: "userContext") {
  id: ID!
  userCurrency: Currency!
}

interface Node @ctx(name: "nodeContext") {
  id: ID!
}

union Entity @ctx(name: "entityContext") = User

type Currency {
  isoCode: String!
}

type Product {
  id: ID!
  price(currency: String @fromCtx(field: "$userContext { userCurrency { isoCode } }")): Float
}

scalar FieldSet
scalar CtxValue

directive @key(fields: FieldSet! resolvable: Boolean = true) repeatable on OBJECT | INTERFACE
directive @ctx(name: String!) repeatable on INTERFACE | OBJECT | UNION
directive @fromCtx(field: CtxValue) on ARGUMENT_DEFINITION
directive @link(url: String! import: [String!]) repeatable on SCHEMA
```

## Transformed SDL

```graphql
schema {
  query: Query
}

type Query {
  node: Node
  product: Product
  user: User
}

type Currency {
  isoCode: String!
}

type Product {
  id: ID!
  price(currency: String @require(field: "$userContext.userCurrency.isoCode")): Float
}

type User @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
}

interface Node @context(name: "nodeContext") {
  id: ID!
}

union Entity @context(name: "entityContext") = User
```
