# BindUndeclaredDirectives_Should_DeclareNamespacedVocabulary_When_LinkHasNoImports

```text
Types:
- Query: MutableObjectTypeDefinition
- String: MutableScalarTypeDefinition (spec)
- rest__JSONSelection: MutableScalarTypeDefinition
- rest__HTTPHeaderMapping: MutableInputObjectTypeDefinition
- rest__ConnectorErrors: MutableInputObjectTypeDefinition
- rest__URLTemplate: MutableScalarTypeDefinition
- rest__ConnectBatch: MutableInputObjectTypeDefinition
- rest__ConnectHTTP: MutableInputObjectTypeDefinition
- rest__SourceHTTP: MutableInputObjectTypeDefinition
- Int: MutableScalarTypeDefinition (spec)
- Boolean: MutableScalarTypeDefinition (spec)
Directives:
- link: LinkMutableDirectiveDefinition
- rest: MutableDirectiveDefinition
- rest__source: MutableDirectiveDefinition
References:
- rest__HTTPHeaderMapping.name: String! -> MutableScalarTypeDefinition
- rest__HTTPHeaderMapping.from: String -> MutableScalarTypeDefinition
- rest__HTTPHeaderMapping.value: String -> MutableScalarTypeDefinition
- rest__ConnectorErrors.message: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__ConnectorErrors.extensions: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__ConnectBatch.maxSize: Int -> MutableScalarTypeDefinition
- rest__ConnectHTTP.GET: rest__URLTemplate -> MutableScalarTypeDefinition
- rest__ConnectHTTP.POST: rest__URLTemplate -> MutableScalarTypeDefinition
- rest__ConnectHTTP.PUT: rest__URLTemplate -> MutableScalarTypeDefinition
- rest__ConnectHTTP.PATCH: rest__URLTemplate -> MutableScalarTypeDefinition
- rest__ConnectHTTP.DELETE: rest__URLTemplate -> MutableScalarTypeDefinition
- rest__ConnectHTTP.body: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__ConnectHTTP.headers: [rest__HTTPHeaderMapping!] -> MutableInputObjectTypeDefinition
- rest__ConnectHTTP.path: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__ConnectHTTP.queryParams: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__SourceHTTP.baseURL: String! -> MutableScalarTypeDefinition
- rest__SourceHTTP.headers: [rest__HTTPHeaderMapping!] -> MutableInputObjectTypeDefinition
- rest__SourceHTTP.path: rest__JSONSelection -> MutableScalarTypeDefinition
- rest__SourceHTTP.queryParams: rest__JSONSelection -> MutableScalarTypeDefinition
- @link(url): String! -> MutableScalarTypeDefinition
- @link(as): String -> MutableScalarTypeDefinition
- @link(for): String -> MutableScalarTypeDefinition
- @link(import): [String] -> MutableScalarTypeDefinition
- @rest(source): String -> MutableScalarTypeDefinition
- @rest(id): String -> MutableScalarTypeDefinition
- @rest(http): rest__ConnectHTTP -> MutableInputObjectTypeDefinition
- @rest(batch): rest__ConnectBatch -> MutableInputObjectTypeDefinition
- @rest(errors): rest__ConnectorErrors -> MutableInputObjectTypeDefinition
- @rest(selection): rest__JSONSelection! -> MutableScalarTypeDefinition
- @rest(entity): Boolean -> MutableScalarTypeDefinition
- @rest(isSuccess): rest__JSONSelection -> MutableScalarTypeDefinition
- @rest__source(name): String! -> MutableScalarTypeDefinition
- @rest__source(http): rest__SourceHTTP! -> MutableInputObjectTypeDefinition
- @rest__source(errors): rest__ConnectorErrors -> MutableInputObjectTypeDefinition
- @rest__source(isSuccess): rest__JSONSelection -> MutableScalarTypeDefinition
Applications:
- schema @link: LinkMutableDirectiveDefinition
- schema @rest__source: MutableDirectiveDefinition
- Query.value @rest: MutableDirectiveDefinition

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
