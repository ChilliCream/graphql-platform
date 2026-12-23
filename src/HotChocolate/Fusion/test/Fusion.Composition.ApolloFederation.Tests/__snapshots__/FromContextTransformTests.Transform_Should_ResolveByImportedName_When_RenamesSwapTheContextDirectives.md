# Transform_Should_ResolveByImportedName_When_RenamesSwapTheContextDirectives

## Apollo Federation SDL

```graphql
schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.8"
    import: [
      { name: "@context", as: "@fromContext" }
      { name: "@fromContext", as: "@context" }
    ]
  ) {
  query: Query
}

type Query {
  user: User
  product: Product
}

type User @fromContext(name: "userContext") {
  id: ID!
  userCurrency: Currency!
}

type Currency {
  isoCode: String!
}

type Product {
  id: ID!
  price(currency: String @context(field: "$userContext { userCurrency { isoCode } }")): Float
}

scalar ContextFieldValue

directive @fromContext(name: String!) repeatable on INTERFACE | OBJECT | UNION
directive @context(field: ContextFieldValue) on ARGUMENT_DEFINITION
directive @link(url: String! import: [String!]) repeatable on SCHEMA
```

## Transformed SDL

```graphql
schema {
  query: Query
}

type Query {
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
```
