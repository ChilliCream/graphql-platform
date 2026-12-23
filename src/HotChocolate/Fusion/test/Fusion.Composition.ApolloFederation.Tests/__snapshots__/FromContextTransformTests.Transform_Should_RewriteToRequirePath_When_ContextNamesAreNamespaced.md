# Transform_Should_RewriteToRequirePath_When_ContextNamesAreNamespaced

## Apollo Federation SDL

```graphql
schema
  @link(url: "https://specs.apollo.dev/federation/v2.8", as: "fed") {
  query: Query
}

type Query {
  user: User
  product: Product
}

type User @fed__context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
}

type Currency {
  isoCode: String!
}

type Product {
  id: ID!
  price(currency: String @fed__fromContext(field: "$userContext { userCurrency { isoCode } }")): Float
}

scalar fed__ContextFieldValue

directive @fed__context(name: String!) repeatable on INTERFACE | OBJECT | UNION
directive @fed__fromContext(field: fed__ContextFieldValue) on ARGUMENT_DEFINITION
directive @link(url: String! import: [String!] as: String) repeatable on SCHEMA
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
