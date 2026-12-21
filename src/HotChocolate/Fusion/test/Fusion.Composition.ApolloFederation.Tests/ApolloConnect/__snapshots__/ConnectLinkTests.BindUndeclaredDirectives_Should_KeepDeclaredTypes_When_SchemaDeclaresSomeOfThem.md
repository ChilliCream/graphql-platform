# BindUndeclaredDirectives_Should_KeepDeclaredTypes_When_SchemaDeclaresSomeOfThem

```text
Types:
- Json: MutableScalarTypeDefinition
- connect__HTTPHeaderMapping: MutableInputObjectTypeDefinition
- Query: MutableObjectTypeDefinition
- String: MutableScalarTypeDefinition (spec)
- Int: MutableScalarTypeDefinition (spec)
- Boolean: MutableScalarTypeDefinition (spec)
- connect__ConnectorErrors: MutableInputObjectTypeDefinition
- connect__URLTemplate: MutableScalarTypeDefinition
- connect__ConnectBatch: MutableInputObjectTypeDefinition
- connect__ConnectHTTP: MutableInputObjectTypeDefinition
Directives:
- link: LinkMutableDirectiveDefinition
- get: MutableDirectiveDefinition
References:
- connect__HTTPHeaderMapping.name: String! -> MutableScalarTypeDefinition
- connect__HTTPHeaderMapping.value: String -> MutableScalarTypeDefinition
- connect__ConnectorErrors.message: Json -> MutableScalarTypeDefinition
- connect__ConnectorErrors.extensions: Json -> MutableScalarTypeDefinition
- connect__ConnectBatch.maxSize: Int -> MutableScalarTypeDefinition
- connect__ConnectHTTP.GET: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.POST: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.PUT: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.PATCH: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.DELETE: connect__URLTemplate -> MutableScalarTypeDefinition
- connect__ConnectHTTP.body: Json -> MutableScalarTypeDefinition
- connect__ConnectHTTP.headers: [connect__HTTPHeaderMapping!] -> MutableInputObjectTypeDefinition
- connect__ConnectHTTP.path: Json -> MutableScalarTypeDefinition
- connect__ConnectHTTP.queryParams: Json -> MutableScalarTypeDefinition
- @link(url): String! -> MutableScalarTypeDefinition
- @link(as): String -> MutableScalarTypeDefinition
- @link(for): String -> MutableScalarTypeDefinition
- @link(import): [String] -> MutableScalarTypeDefinition
- @get(source): String -> MutableScalarTypeDefinition
- @get(id): String -> MutableScalarTypeDefinition
- @get(http): connect__ConnectHTTP -> MutableInputObjectTypeDefinition
- @get(batch): connect__ConnectBatch -> MutableInputObjectTypeDefinition
- @get(errors): connect__ConnectorErrors -> MutableInputObjectTypeDefinition
- @get(selection): Json! -> MutableScalarTypeDefinition
- @get(entity): Boolean -> MutableScalarTypeDefinition
- @get(isSuccess): Json -> MutableScalarTypeDefinition
Applications:
- schema @link: LinkMutableDirectiveDefinition
- Query.value @get: MutableDirectiveDefinition

schema
  @link(
    url: "https://specs.apollo.dev/connect/v0.4"
    import: [
      { name: "@connect", as: "@get" }
      { name: "JSONSelection", as: "Json" }
    ]
  ) {
  query: Query
}

type Query {
  count: Int
  value: Boolean
    @get(http: { GET: "https://example.com/value" }, selection: "$")
}

input connect__ConnectBatch {
  maxSize: Int
}

input connect__ConnectHTTP {
  body: Json
  DELETE: connect__URLTemplate
  GET: connect__URLTemplate
  headers: [connect__HTTPHeaderMapping!]
  PATCH: connect__URLTemplate
  path: Json
  POST: connect__URLTemplate
  PUT: connect__URLTemplate
  queryParams: Json
}

input connect__ConnectorErrors {
  extensions: Json
  message: Json
}

input connect__HTTPHeaderMapping {
  name: String!
  value: String
}

scalar connect__URLTemplate

scalar Json

directive @get(
  batch: connect__ConnectBatch
  entity: Boolean = false
  errors: connect__ConnectorErrors
  http: connect__ConnectHTTP
  id: String
  isSuccess: Json
  selection: Json!
  source: String
) repeatable on OBJECT | FIELD_DEFINITION

directive @link(as: String, for: String, import: [String], url: String!) repeatable on
  | SCHEMA
```
