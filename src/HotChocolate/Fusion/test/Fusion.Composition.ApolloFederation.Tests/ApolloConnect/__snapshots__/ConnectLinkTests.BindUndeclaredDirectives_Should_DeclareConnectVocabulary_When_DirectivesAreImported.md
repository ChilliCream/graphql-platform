# BindUndeclaredDirectives_Should_DeclareConnectVocabulary_When_DirectivesAreImported

```text
Types:
- Query: Object
- ID: Scalar (spec)
- connect__JSONSelection: Scalar
- connect__HTTPHeaderMapping: InputObject
- connect__ConnectorErrors: InputObject
- connect__URLTemplate: Scalar
- connect__ConnectBatch: InputObject
- connect__ConnectHTTP: InputObject
- connect__SourceHTTP: InputObject
- String: Scalar (spec)
- Int: Scalar (spec)
- Boolean: Scalar (spec)
Directives:
- link: declared
- connect: declared
- source: declared
References:
- connect__HTTPHeaderMapping.name: String! -> Scalar
- connect__HTTPHeaderMapping.from: String -> Scalar
- connect__HTTPHeaderMapping.value: String -> Scalar
- connect__ConnectorErrors.message: connect__JSONSelection -> Scalar
- connect__ConnectorErrors.extensions: connect__JSONSelection -> Scalar
- connect__ConnectBatch.maxSize: Int -> Scalar
- connect__ConnectHTTP.GET: connect__URLTemplate -> Scalar
- connect__ConnectHTTP.POST: connect__URLTemplate -> Scalar
- connect__ConnectHTTP.PUT: connect__URLTemplate -> Scalar
- connect__ConnectHTTP.PATCH: connect__URLTemplate -> Scalar
- connect__ConnectHTTP.DELETE: connect__URLTemplate -> Scalar
- connect__ConnectHTTP.body: connect__JSONSelection -> Scalar
- connect__ConnectHTTP.headers: [connect__HTTPHeaderMapping!] -> InputObject
- connect__ConnectHTTP.path: connect__JSONSelection -> Scalar
- connect__ConnectHTTP.queryParams: connect__JSONSelection -> Scalar
- connect__SourceHTTP.baseURL: String! -> Scalar
- connect__SourceHTTP.headers: [connect__HTTPHeaderMapping!] -> InputObject
- connect__SourceHTTP.path: connect__JSONSelection -> Scalar
- connect__SourceHTTP.queryParams: connect__JSONSelection -> Scalar
- @link(url): String! -> Scalar (detached)
- @link(as): String -> Scalar (detached)
- @link(for): String -> Scalar (detached)
- @link(import): [String] -> Scalar (detached)
- @connect(source): String -> Scalar
- @connect(id): String -> Scalar
- @connect(http): connect__ConnectHTTP -> InputObject
- @connect(batch): connect__ConnectBatch -> InputObject
- @connect(errors): connect__ConnectorErrors -> InputObject
- @connect(selection): connect__JSONSelection! -> Scalar
- @connect(entity): Boolean -> Scalar
- @connect(isSuccess): connect__JSONSelection -> Scalar
- @source(name): String! -> Scalar
- @source(http): connect__SourceHTTP! -> InputObject
- @source(errors): connect__ConnectorErrors -> InputObject
- @source(isSuccess): connect__JSONSelection -> Scalar
Applications:
- schema @link: declared
- schema @source: declared
- Query.value @connect: declared

schema
  @link(
    url: "https://specs.apollo.dev/connect/v0.4"
    import: ["@connect", "@source"]
  )
  @source(name: "api", http: { baseURL: "https://example.com" }) {
  query: Query
}

type Query {
  value: ID @connect(source: "api", http: { GET: "/value" }, selection: "$")
}

input connect__ConnectBatch {
  maxSize: Int
}

input connect__ConnectHTTP {
  body: connect__JSONSelection
  DELETE: connect__URLTemplate
  GET: connect__URLTemplate
  headers: [connect__HTTPHeaderMapping!]
  PATCH: connect__URLTemplate
  path: connect__JSONSelection
  POST: connect__URLTemplate
  PUT: connect__URLTemplate
  queryParams: connect__JSONSelection
}

input connect__ConnectorErrors {
  extensions: connect__JSONSelection
  message: connect__JSONSelection
}

input connect__HTTPHeaderMapping {
  from: String
  name: String!
  value: String
}

input connect__SourceHTTP {
  baseURL: String!
  headers: [connect__HTTPHeaderMapping!]
  path: connect__JSONSelection
  queryParams: connect__JSONSelection
}

scalar connect__JSONSelection

scalar connect__URLTemplate

directive @connect(
  batch: connect__ConnectBatch
  entity: Boolean = false
  errors: connect__ConnectorErrors
  http: connect__ConnectHTTP
  id: String
  isSuccess: connect__JSONSelection
  selection: connect__JSONSelection!
  source: String
) repeatable on OBJECT | FIELD_DEFINITION

directive @link(as: String, for: String, import: [String], url: String!) repeatable on
  | SCHEMA

directive @source(
  errors: connect__ConnectorErrors
  http: connect__SourceHTTP!
  isSuccess: connect__JSONSelection
  name: String!
) repeatable on SCHEMA
```
