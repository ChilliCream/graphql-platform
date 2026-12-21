# BindUndeclaredDirectives_Should_DeclareConnectVocabulary_When_DirectivesAreImported

```text
Types:
- Query: MutableObjectTypeDefinition
- ID: MutableScalarTypeDefinition (spec)
- connect__JSONSelection: MutableScalarTypeDefinition
- connect__HTTPHeaderMapping: MutableInputObjectTypeDefinition
- connect__ConnectorErrors: MutableInputObjectTypeDefinition
- connect__URLTemplate: MutableScalarTypeDefinition
- connect__ConnectBatch: MutableInputObjectTypeDefinition
- connect__ConnectHTTP: MutableInputObjectTypeDefinition
- connect__SourceHTTP: MutableInputObjectTypeDefinition
- String: MutableScalarTypeDefinition (spec)
- Int: MutableScalarTypeDefinition (spec)
- Boolean: MutableScalarTypeDefinition (spec)
Directives:
- link: LinkMutableDirectiveDefinition
- connect: MutableDirectiveDefinition
- source: MutableDirectiveDefinition
References:
- connect__HTTPHeaderMapping.name: String! -> MutableScalarTypeDefinition
- connect__HTTPHeaderMapping.from: String -> MutableScalarTypeDefinition
- connect__HTTPHeaderMapping.value: String -> MutableScalarTypeDefinition
- connect__ConnectorErrors.message: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__ConnectorErrors.extensions: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__ConnectBatch.maxSize: Int -> MutableScalarTypeDefinition
- connect__ConnectHTTP.GET: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.POST: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.PUT: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.PATCH: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.DELETE: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.body: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__ConnectHTTP.headers: [connect__HTTPHeaderMapping!] -> MutableInputObjectTypeDefinition
- connect__ConnectHTTP.path: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__ConnectHTTP.queryParams: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__SourceHTTP.baseURL: String! -> MutableScalarTypeDefinition
- connect__SourceHTTP.headers: [connect__HTTPHeaderMapping!] -> MutableInputObjectTypeDefinition
- connect__SourceHTTP.path: connect__JSONSelection -> MutableScalarTypeDefinition
- connect__SourceHTTP.queryParams: connect__JSONSelection -> MutableScalarTypeDefinition
- @link(url): String! -> MutableScalarTypeDefinition (detached)
- @link(as): String -> MutableScalarTypeDefinition (detached)
- @link(for): String -> MutableScalarTypeDefinition (detached)
- @link(import): [String] -> MutableScalarTypeDefinition (detached)
- @connect(source): String -> MutableScalarTypeDefinition
- @connect(id): String -> MutableScalarTypeDefinition
- @connect(http): connect__ConnectHTTP -> MutableInputObjectTypeDefinition
- @connect(batch): connect__ConnectBatch -> MutableInputObjectTypeDefinition
- @connect(errors): connect__ConnectorErrors -> MutableInputObjectTypeDefinition
- @connect(selection): connect__JSONSelection! -> MutableScalarTypeDefinition
- @connect(entity): Boolean -> MutableScalarTypeDefinition
- @connect(isSuccess): connect__JSONSelection -> MutableScalarTypeDefinition
- @source(name): String! -> MutableScalarTypeDefinition
- @source(http): connect__SourceHTTP! -> MutableInputObjectTypeDefinition
- @source(errors): connect__ConnectorErrors -> MutableInputObjectTypeDefinition
- @source(isSuccess): connect__JSONSelection -> MutableScalarTypeDefinition
Applications:
- schema @link: LinkMutableDirectiveDefinition
- schema @source: MutableDirectiveDefinition
- Query.value @connect: MutableDirectiveDefinition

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
