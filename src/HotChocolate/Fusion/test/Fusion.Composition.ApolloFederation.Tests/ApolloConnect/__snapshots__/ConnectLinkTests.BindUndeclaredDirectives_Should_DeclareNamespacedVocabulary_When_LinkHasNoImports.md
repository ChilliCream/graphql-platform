# BindUndeclaredDirectives_Should_DeclareNamespacedVocabulary_When_LinkHasNoImports

```text
Types:
- Query: Object
- String: Scalar (spec)
- rest__JSONSelection: Scalar
- rest__HTTPHeaderMapping: InputObject
- rest__ConnectorErrors: InputObject
- rest__URLTemplate: Scalar
- rest__ConnectBatch: InputObject
- rest__ConnectHTTP: InputObject
- rest__SourceHTTP: InputObject
- Int: Scalar (spec)
- Boolean: Scalar (spec)
Directives:
- link: declared
- rest: declared
- rest__source: declared
References:
- rest__HTTPHeaderMapping.name: String! -> Scalar
- rest__HTTPHeaderMapping.from: String -> Scalar
- rest__HTTPHeaderMapping.value: String -> Scalar
- rest__ConnectorErrors.message: rest__JSONSelection -> Scalar
- rest__ConnectorErrors.extensions: rest__JSONSelection -> Scalar
- rest__ConnectBatch.maxSize: Int -> Scalar
- rest__ConnectHTTP.GET: rest__URLTemplate -> Scalar
- rest__ConnectHTTP.POST: rest__URLTemplate -> Scalar
- rest__ConnectHTTP.PUT: rest__URLTemplate -> Scalar
- rest__ConnectHTTP.PATCH: rest__URLTemplate -> Scalar
- rest__ConnectHTTP.DELETE: rest__URLTemplate -> Scalar
- rest__ConnectHTTP.body: rest__JSONSelection -> Scalar
- rest__ConnectHTTP.headers: [rest__HTTPHeaderMapping!] -> InputObject
- rest__ConnectHTTP.path: rest__JSONSelection -> Scalar
- rest__ConnectHTTP.queryParams: rest__JSONSelection -> Scalar
- rest__SourceHTTP.baseURL: String! -> Scalar
- rest__SourceHTTP.headers: [rest__HTTPHeaderMapping!] -> InputObject
- rest__SourceHTTP.path: rest__JSONSelection -> Scalar
- rest__SourceHTTP.queryParams: rest__JSONSelection -> Scalar
- @link(url): String! -> Scalar
- @link(as): String -> Scalar
- @link(for): String -> Scalar
- @link(import): [String] -> Scalar
- @rest(source): String -> Scalar
- @rest(id): String -> Scalar
- @rest(http): rest__ConnectHTTP -> InputObject
- @rest(batch): rest__ConnectBatch -> InputObject
- @rest(errors): rest__ConnectorErrors -> InputObject
- @rest(selection): rest__JSONSelection! -> Scalar
- @rest(entity): Boolean -> Scalar
- @rest(isSuccess): rest__JSONSelection -> Scalar
- @rest__source(name): String! -> Scalar
- @rest__source(http): rest__SourceHTTP! -> InputObject
- @rest__source(errors): rest__ConnectorErrors -> InputObject
- @rest__source(isSuccess): rest__JSONSelection -> Scalar
Applications:
- schema @link: declared
- schema @rest__source: declared
- Query.value @rest: declared

schema
  @link(url: "https://specs.apollo.dev/connect/v0.4", as: "rest")
  @rest__source(name: "api", http: { baseURL: "https://example.com" }) {
  query: Query
}

type Query {
  value: String @rest(source: "api", http: { GET: "/value" }, selection: "$")
}

input rest__ConnectBatch {
  maxSize: Int
}

input rest__ConnectHTTP {
  body: rest__JSONSelection
  DELETE: rest__URLTemplate
  GET: rest__URLTemplate
  headers: [rest__HTTPHeaderMapping!]
  PATCH: rest__URLTemplate
  path: rest__JSONSelection
  POST: rest__URLTemplate
  PUT: rest__URLTemplate
  queryParams: rest__JSONSelection
}

input rest__ConnectorErrors {
  extensions: rest__JSONSelection
  message: rest__JSONSelection
}

input rest__HTTPHeaderMapping {
  from: String
  name: String!
  value: String
}

input rest__SourceHTTP {
  baseURL: String!
  headers: [rest__HTTPHeaderMapping!]
  path: rest__JSONSelection
  queryParams: rest__JSONSelection
}

scalar rest__JSONSelection

scalar rest__URLTemplate

directive @link(as: String, for: String, import: [String], url: String!) repeatable on
  | SCHEMA

directive @rest(
  batch: rest__ConnectBatch
  entity: Boolean = false
  errors: rest__ConnectorErrors
  http: rest__ConnectHTTP
  id: String
  isSuccess: rest__JSONSelection
  selection: rest__JSONSelection!
  source: String
) repeatable on OBJECT | FIELD_DEFINITION

directive @rest__source(
  errors: rest__ConnectorErrors
  http: rest__SourceHTTP!
  isSuccess: rest__JSONSelection
  name: String!
) repeatable on SCHEMA
```
