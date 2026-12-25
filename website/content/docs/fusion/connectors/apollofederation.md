---
title: "Apollo Federation Connector"
metaTitle: "Use Apollo Federation Subgraphs with Hot Chocolate Fusion"
description: "Put a Fusion gateway in front of your existing Apollo Federation subgraphs. Composition auto-detects Apollo Federation SDL and translates @key, @requires, and _entities into the GraphQL Federation model, with no changes to your subgraphs."
---

Fusion supports two subgraph protocols: GraphQL Federation and Apollo Federation. GraphQL Federation is the open specification (formerly the GraphQL Composite Schemas specification) that a Fusion gateway speaks directly. Apollo Federation is Apollo's model for distributed GraphQL. This page explains the Apollo Federation connector, which lets a Fusion gateway run Apollo Federation subgraphs.

The connector lets you put a Fusion gateway in front of existing Apollo Federation subgraphs without changing them. During composition, Fusion reads each subgraph's Apollo Federation SDL, detects Apollo Federation schemas, and translates them into the GraphQL Federation model. At runtime, the gateway speaks Apollo's wire protocol (the `_entities` field with typed representations) to Apollo Federation subgraphs. It speaks the GraphQL Federation protocol through lookup fields to GraphQL Federation subgraphs in the same graph. Your subgraphs keep their existing SDL, `__resolveReference` and reference resolvers, and deployment model.

Apollo Federation v2 has no separate mode to enable. Detection happens per source schema, so one graph can mix Apollo Federation subgraphs (in any language: Apollo Server, HotChocolate.ApolloFederation, graphql-java, and others) with GraphQL Federation subgraphs and compose them into the composed schema. Apollo Federation v1 requires an explicit source setting, as described in [Choose the Schema Acquisition Protocol](#choose-the-schema-acquisition-protocol).

Use this page when you want to run Apollo Federation subgraphs as they are. To move a subgraph to the GraphQL Federation protocol instead, see [Coming from Apollo Federation](../migration/coming-from-apollo-federation.md). The two protocols interoperate, so you can move one subgraph at a time.

# How the Connector Works

The connector does two things: it translates Apollo Federation schemas at composition time, and it uses Apollo's entity protocol at runtime.

```mermaid
flowchart LR
    Client --> Gateway["Fusion Gateway"]
    Gateway -->|"_entities protocol"| Apollo["Apollo Federation subgraph"]
    Gateway -->|"lookup fields"| GraphQLFed["GraphQL Federation subgraph"]
```

**At composition time**, Fusion inspects each source schema. When a v2 schema carries the Apollo Federation `@link` to `https://specs.apollo.dev/federation`, the composer recognizes it as an Apollo Federation subgraph and runs a translation pass over it. For a v1 schema, the source settings must opt into the legacy parser with the exact `"1.0"` marker shown below.

That pass maps Apollo Federation directives onto the GraphQL Federation model: `@key` becomes lookup fields, `@requires` and `@fromContext` become `@require`, authorization directives (`@authenticated`, `@requiresScopes`, and `@policy`) translate to Fusion's authorization model, `@external` fields are resolved into the model, and the Relay `node` field becomes a lookup. Fusion removes the Apollo Federation infrastructure types (`_service`, `_entities`, `_Entity`, `_Any`). The result is the composed schema. Clients do not see Apollo Federation directives or infrastructure types.

**At runtime**, when the gateway needs to resolve entity fields from an Apollo Federation subgraph, it calls that subgraph as an Apollo router would. It sends the `#!graphql _entities(representations: [...])` query with typed representations (`{ __typename, <key fields> }`) and reads the entities back. The gateway enters GraphQL Federation subgraphs through their lookup fields instead. Both paths run inside the same query plan.

Because Federation v2 detection happens per source schema, mixed graphs with v2 Apollo Federation sources need no graph-wide connector configuration. Federation v1 sources still require the exact per-source `"1.0"` marker. An Apollo Federation subgraph and a GraphQL Federation subgraph that both contribute fields to `Product` merge into one `Product` type in the composed schema.

# Getting the Subgraph Schema

Composition consumes Apollo Federation SDL in the form that the subgraph exposes through Apollo's `_service` field. For v2, this is the `@link`-carrying document that still contains `@key`, `@requires`, `@external`, and the other Federation directives.

You can let Nitro download live schemas during composition, or save each schema to a file first.

## Download Live Schemas with Nitro

For each remote source, repeat both `--source-schema-url` and `--source-schema-settings-file`. Nitro pairs the first URL with the first settings file, the second URL with the second settings file, and so on. Keep each pair adjacent so the relationship is visible in scripts.

Local schema files remain independent. They continue to use the companion settings file next to the schema, not `--source-schema-settings-file`.

This example composes two live Apollo subgraphs and one saved GraphQL Federation schema:

```shell
nitro fusion compose \
  --source-schema-url https://products.example.com/graphql \
  --source-schema-settings-file ./products/schema-settings.json \
  --source-schema-url https://reviews.example.com/graphql \
  --source-schema-settings-file ./reviews/schema-settings.json \
  --source-schema-file ./inventory/schema.graphqls \
  --archive gateway.far
```

After a successful composition, Nitro prints:

```text
✅ Composite schema written to '/absolute/path/to/gateway.far'.
```

The URL option controls where Nitro acquires the schema during composition. The paired settings file still controls how the gateway reaches the source at runtime. These URLs can differ.

For an Apollo Federation v2 endpoint, use a settings file such as:

```json
{
  "name": "Products",
  "transports": {
    "http": {
      "url": "https://products.internal/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "2.0"
      }
    }
  }
}
```

## Choose the Schema Acquisition Protocol

The `apolloFederationSupport` marker selects how Nitro uses the paired URL:

| Marker        | HTTP request                                      | Composition behavior                                                           |
| ------------- | ------------------------------------------------- | ------------------------------------------------------------------------------ |
| Absent        | GET the exact supplied URL                        | Treat the response body as plain SDL. A returned v2 `@link` is still detected. |
| Exact `"1.0"` | POST an Apollo `#!graphql _service { sdl }` query | Enable Federation v1 composition for the returned SDL.                         |
| Exact `"2.0"` | POST an Apollo `#!graphql _service { sdl }` query | Use normal v2 `@link` detection for the returned SDL.                          |

The support object must contain only the `version` property. Only exact `"1.0"` and `"2.0"` values are accepted. Other values, whitespace variants, and extra properties fail validation before Nitro sends a schema request.

For a Federation v1 source, use the same settings shape with the v1 marker:

```json
{
  "name": "Products",
  "transports": {
    "http": {
      "url": "https://products.internal/graphql"
    }
  },
  "extensions": {
    "chillicream": {
      "apolloFederationSupport": {
        "version": "1.0"
      }
    }
  }
}
```

Raw Federation v1 SDL without the `"1.0"` marker remains unsupported. The marker is preserved in the archived source settings so future composition keeps the same acquisition contract, but it is removed from runtime gateway settings.

## Save the SDL to a File

To export a schema yourself, query the subgraph:

```graphql
query {
  _service {
    sdl
  }
}
```

Save the `#!graphql _service { sdl }` value unchanged to a `.graphqls` file. A schema stripped of its Federation directives cannot be detected and translated. Give each file a companion settings file based on the schema file name. For example, `products.graphqls` uses `products-settings.json`. See the [Schema Settings File Reference](../cli.md#schema-settings-file-reference) for the settings file format.

# Composing an Apollo Federation Subgraph

Compose Apollo Federation subgraphs the same way you compose GraphQL Federation subgraphs. Federation v2 has no compose flag to set. Point `nitro fusion compose` at the source schema files, and the composer detects and translates v2 subgraphs automatically. Federation v1 sources still need the exact per-source `"1.0"` marker:

```shell
nitro fusion compose \
  --source-schema-file ./accounts/schema.graphqls \
  --source-schema-file ./reviews/schema.graphqls \
  --archive gateway.far
```

After a successful composition, Nitro prints:

```text
✅ Composite schema written to '/absolute/path/to/gateway.far'.
```

You can list Apollo Federation and GraphQL Federation source schema files in the same command. Composition produces a single `.far` archive that contains the composed schema. If a subgraph uses an Apollo Federation feature that Fusion does not support, composition fails with a specific error code (see [Current Limitations](#current-limitations)).

For the full command reference, see [nitro fusion compose](../cli.md#nitro-fusion-compose). For the composition rules and the complete log-code list, see [Composition](../composition.md).

# What Translates to What

Composition resolves Apollo Federation constructs before clients see the schema. The composed schema follows the GraphQL Federation model, so clients and downstream tools do not see Apollo Federation directives.

| Apollo Federation                          | Handled during composition as                                                                                                                                                                                                                          |
| ------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `@key(fields: "...")`                      | Generated lookup fields, one per key. Single, composite, and nested keys are supported.                                                                                                                                                                |
| `_entities` / `__resolveReference`         | Kept as the runtime contract. The gateway calls them over the `_entities` protocol like a router.                                                                                                                                                      |
| `@requires(fields: "...")`                 | Translated to `@require`, including nested object requirements and requirement chains. A selection can pass through fields that the subgraph resolves itself, as long as each path in it contains at least one field that comes from another subgraph. |
| `@context(name: "...")`                    | Kept as the composite `@context`.                                                                                                                                                                                                                      |
| `@fromContext(field: "...")`               | Translated to a context path in `@require`. See [Context Arguments](#context-arguments).                                                                                                                                                               |
| `@authenticated`                           | Translated to Fusion's `@authenticated` directive on objects, interfaces, fields, enums, and scalars. See [Authorization Directives](#authorization-directives).                                                                                       |
| `@requiresScopes(scopes: ...)`             | Translated to Fusion's `@requiresScopes` directive with AND/OR `[[String!]!]` scope groups. See [Authorization Directives](#authorization-directives).                                                                                                 |
| `@policy(policies: ...)`                   | Translated to Fusion's `@policy` directive with AND/OR `[[String!]!]` policy groups. See [Authorization Directives](#authorization-directives).                                                                                                        |
| `@provides(fields: "...")`                 | Honored. The `@external` fields it references are kept resolvable from the providing subgraph.                                                                                                                                                         |
| `@external`                                | External fields are resolved into the model.                                                                                                                                                                                                           |
| `@shareable`                               | Preserved. Key fields are marked shareable automatically.                                                                                                                                                                                              |
| `@override(from: "...")`                   | Preserved as override semantics.                                                                                                                                                                                                                       |
| `@inaccessible`                            | Preserved.                                                                                                                                                                                                                                             |
| `@tag`                                     | Preserved.                                                                                                                                                                                                                                             |
| `@interfaceObject`                         | Projects fields onto the same-named interface and compatible implementations.                                                                                                                                                                          |
| Union members contributed across subgraphs | Merged into a single union in the composed schema.                                                                                                                                                                                                     |

# Context Arguments

Apollo Federation v2.8 adds `@context` and `@fromContext`. `@context` names a context on a type. `@fromContext` fills an argument of a field below that type with a value from the context. Composition keeps `@context` and translates each `@fromContext` argument into a `@require` argument with a context path:

- `@fromContext(field: "$userContext { userCurrency { isoCode } }")` becomes `@require(field: "$userContext.userCurrency.isoCode")`.
- The typed form `@fromContext(field: "$context1 ... on A { someField } ... on B { someField }")` becomes `@require(field: "$context1<A>.someField | $context1<B>.someField")`.

The `field` value is a `$` and the context name, followed by one chain of fields, or by inline fragments with a type condition that each hold one chain of fields. The argument keeps its name and type.

A typed `@fromContext` selection does not need a branch for every type that provides the context. A nullable argument receives `null` when no branch matches. A non-null argument fails composition with `UNSATISFIABLE_QUERY_PATH`.

A field in the chain can have arguments, and a field can be followed by inline fragments with a type condition. Aliases, directives, fragment spreads and a selection set with more than one field are not supported. Composition reports them with `FEDERATION_FROM_CONTEXT_INVALID`.

This example reads the currency of the current user in the `Transaction.amountInUserCurrency` argument:

```sdl
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.8"
    import: ["@key", "@context", "@fromContext"]
  )

type Query {
  me: User
}

type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  transactions: [Transaction!]!
}

type Currency {
  isoCode: String!
}

type Transaction @key(fields: "id") {
  id: ID!
  amountInUserCurrency(
    currencyCode: String
      @fromContext(field: "$userContext { userCurrency { isoCode } }")
  ): Float!
}
```

The composed schema has no `currencyCode` argument. At runtime, the gateway resolves the value from the `User` above the `Transaction` and passes it as the `currencyCode` field argument in the `_entities` request. It sends one `_entities` request per distinct context value, with the representations of the entities that share that value.

The rules of [`@context`](../directives-reference.md#context) apply to the translated schema. Every query path to a field that reads from a context must pass through a type that provides the context, unless another source schema can resolve the field without it.

Apollo Federation requires a resolvable `@key` on a type that uses `@fromContext` (`CONTEXT_NO_RESOLVABLE_KEY`). Fusion reports a missing key as `UNSATISFIABLE_QUERY_PATH`.

# Authorization Directives

Fusion translates Apollo Federation's `@authenticated`, `@requiresScopes`, and `@policy` directives into Fusion's authorization directives during composition and enforces them centrally at the gateway.

Supported schema locations are `OBJECT`, `INTERFACE`, `FIELD_DEFINITION`, `ENUM`, and `SCALAR`. Applying any of the three directives to an `@interfaceObject` type is rejected (`POLICY_ON_INTERFACE_OBJECT`). Annotate its fields instead, where the directive expands onto the matching fields of every implementing type.

For `@requiresScopes` and `@policy`, inner lists combine requirements with AND semantics, and outer lists combine groups with OR semantics (`[[String!]!]!`). Single-string and flat-list GraphQL coercion forms are normalized into nested groups.

Renamed and namespaced `@link` imports (such as `@federation__policy` or `import: [{ name: "@requiresScopes", as: "@scopes" }]`) are resolved and translated automatically. When an `@authenticated`, `@requiresScopes`, or `@policy` directive is used without being imported through `@link`, it is still treated as the authorization directive if its local definition is compatible or absent; an incompatible local definition fails composition. Unreferenced Apollo `federation__Scope` and `federation__Policy` scalar definitions are removed during composition.

```sdl
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.6"
    import: ["@key", "@authenticated", "@requiresScopes", "@policy"]
  )

type Query {
  me: User @authenticated
}

type User @key(fields: "id") {
  id: ID!
  email: String @requiresScopes(scopes: [["user:read:email"], ["admin"]])
}

type Employee @key(fields: "id") {
  id: ID!
  salary: Float
    @policy(policies: [["IsHR", "CanViewSalary"], ["IsAdministrator"]])
}
```

Composition enforces interface policy inheritance (`POLICY_INHERITED`), requires fields that read other fields through `@requires`, `@fromContext`, or lookup keys to cover the policy requirements of those dependencies (`POLICY_TRANSITIVE_REQUIREMENTS_MISSING`), and validates directive arguments and merged policy groups (`AUTHENTICATED_MISMATCH`, `INVALID_POLICY_DIRECTIVE_ARGUMENT`, and `POLICY_GROUP_COUNT_EXCEEDED` in [Composition](../composition.md#log-codes-reference)).

Apollo Federation and GraphQL Federation subgraphs share the same gateway authorization and auditing model. When an audit provider is configured on the gateway, Fusion commits the authorization audit record before fetching protected data from an Apollo Federation subgraph. See [Building Trust into Fusion](../../../blog/2026-12-09-building-trust-into-fusion.md) for an overview of authorization and auditing in Fusion 16.8.

# Shareable Abstract Field Routing

Apollo Federation subgraphs can define the same shareable field while declaring different members for its interface or union result type. Fusion offers two policies for routing selections under inline fragments and other type conditions:

| C# setting value     | CLI value              | Execution-schema value | Behavior                                                                                                                                                                  |
| -------------------- | ---------------------- | ---------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `SourceLocal`        | `source-local`         | `SOURCE_LOCAL`         | Routes type-conditioned selections according to the source schema that resolves the shareable field. This is the default, including for archives that predate the policy. |
| `CommonRuntimeTypes` | `common-runtime-types` | `COMMON_RUNTIME_TYPES` | Routes only runtime types shared by viable Apollo providers: those in current scope, directly reachable through one entity lookup, or non-external at an operation root.  |

`CommonRuntimeTypes` does not filter objects returned by a source or change `__typename`. A source-specific object can still appear in the response, while fields requested only through a type condition that was not routed can be `null`.

Use `CommonRuntimeTypes` to reproduce the conservative routing exercised by the legacy `PartialUnion` and `PartialUnionComplex` federation gateway-audit cases, or whenever viable providers expose different members of the same interface or union. Select it while composing:

```shell
nitro fusion compose \
  --source-schema-file ./products/schema.graphqls \
  --source-schema-file ./reviews/schema.graphqls \
  --shareable-field-runtime-type-routing common-runtime-types \
  --archive gateway.far
```

After a successful composition, Nitro prints the archive path:

```text
✅ Composite schema written to '/absolute/path/to/gateway.far'.
```

To change the policy in an existing archive, run:

```shell
nitro fusion settings set shareable-field-runtime-type-routing common-runtime-types \
  --archive gateway.far
```

Nitro reports `Composed new configuration.` after it recomposes the archive. With Aspire, set `GraphQLCompositionSettings.ShareableFieldRuntimeTypeRouting` to `ShareableFieldRuntimeTypeRouting.CommonRuntimeTypes`. See [Composition Settings](../local-development.md#composition-settings).

Composition records the policy in the execution schema. For example, `common-runtime-types` produces:

```sdl
schema
  @fusion__execution(
    nodeResolution: GATEWAY
    shareableFieldRuntimeTypeRouting: COMMON_RUNTIME_TYPES
  ) {
  query: Query
}
```

The default is recorded as `shareableFieldRuntimeTypeRouting: SOURCE_LOCAL`.

# Interface Objects

Apollo Federation v2 interface objects compose with native GraphQL Federation interfaces. Keep the Apollo declaration and its Federation v2 import in the subgraph SDL:

```sdl
extend schema
  @link(
    url: "https://specs.apollo.dev/federation/v2.6"
    import: ["@key", "@interfaceObject"]
  )

type Media @key(fields: "id") @interfaceObject {
  id: ID!
  views: Int!
}
```

Fusion projects this stand-in's fields onto the interface and compatible implementations. Values produced by the stand-in remain opaque until Fusion recovers their concrete type through a source that knows the implementations.

Apollo Federation does not define Fusion's native `@implement` directive. When an Apollo implementing type redeclares a projected field, mark the compatible declarations with Apollo `@shareable`. Fusion uses that declaration as the explicit replacement contract. A redeclaration that is not shareable fails composition.

At runtime, Fusion enters the Apollo stand-in through `_entities`. Native GraphQL Federation interface objects use `@lookup` fields instead. Both source kinds can participate in the same interface.

See [Interface Objects](../interface-objects.md) for field projection, opaque identity, covering lookups, and native source-schema examples.

## Allow Non-Resolvable Interface Objects

By default, composition rejects an Apollo interface object whose key uses `resolvable: false` when Fusion cannot build the required route. This strict default catches projected fields that the gateway could not fetch.

For compatibility with an existing Apollo graph, opt in while composing the archive:

```shell
nitro fusion compose \
  --source-schema-file ./products/schema.graphqls \
  --source-schema-file ./reviews/schema.graphqls \
  --allow-non-resolvable-interface-objects \
  --archive gateway.far
```

After a successful composition, Nitro prints:

```text
✅ Composite schema written to '/absolute/path/to/gateway.far'.
```

To enable the option in an existing archive, run:

```shell
nitro fusion settings set allow-non-resolvable-interface-objects true \
  --archive gateway.far
```

Nitro reports `Composed new configuration.` after it recomposes the archive.

With Aspire composition, set the equivalent property:

```csharp
builder
    .AddProject<Projects.Gateway>("gateway-api")
    .WithNitroComposition(
        settings: new GraphQLCompositionSettings
        {
            AllowNonResolvableInterfaceObjects = true
        });
```

> This option applies only to source schemas detected as Apollo Federation schemas. It does not relax native interface-object satisfiability. Enabling it does not create a lookup route, so an unresolved selection produces a field error at runtime.

# Global Object Identification

If your Apollo Federation subgraphs implement the Relay `node` field (a `#!sdl Query.node(id: ID!): Node` field over a `Node` interface), the connector turns it into a lookup during composition. Keep the Apollo Federation SDL as exported. You do not need to add Fusion's `@lookup` directive to the field.

## Configure node resolution

Choose how the gateway resolves `node(id:)` when you compose the gateway archive. Fusion records the mode in the execution schema, so every compatible gateway that loads the archive uses the same behavior.

| CLI value       | Execution-schema value | Behavior                                                                                                                                                                                                                                                                                              |
| --------------- | ---------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `gateway`       | `GATEWAY`              | The gateway decodes the ID, determines the object type, and routes the lookup to the source schema that owns that type. This is the default.                                                                                                                                                          |
| `source-schema` | `SOURCE_SCHEMA`        | The gateway forwards the opaque ID to a source schema with a public root `#!sdl Query.node(id: ID!): Node` lookup. That source schema determines the object type and can resolve the concrete `Node` implementations that it declares. Use this mode when the gateway cannot decode your identifiers. |

To use source-schema resolution, enable Global Object Identification and select the mode in the compose command:

```shell
nitro fusion compose \
  --source-schema-file ./accounts/schema.graphqls \
  --source-schema-file ./reviews/schema.graphqls \
  --archive gateway.far \
  --enable-global-object-identification \
  --node-resolution source-schema
```

To update an existing archive, enable Global Object Identification before changing the node-resolution setting:

```shell
nitro fusion settings set global-object-identification true \
  --archive gateway.far

nitro fusion settings set node-resolution source-schema \
  --archive gateway.far
```

For the settings command reference, see [nitro fusion settings set](../cli.md#nitro-fusion-settings-set). If you compose through Aspire, set `EnableGlobalObjectIdentification` to `true` and `NodeResolution` to `NodeResolution.SourceSchema` in `GraphQLCompositionSettings`. See [Composition settings](../local-development.md#composition-settings).

## Verify node resolution

After a successful composition, Nitro prints the archive path:

```text
✅ Composite schema written to '/absolute/path/to/gateway.far'.
```

The generated execution schema should also contain:

```sdl
schema @fusion__execution(nodeResolution: SOURCE_SCHEMA) {
  query: Query
}
```

Deploy a `SOURCE_SCHEMA` archive only to compatible gateways that support the `@fusion__execution` metadata. An older gateway can fall back to gateway-side ID decoding.

## Troubleshoot source-schema resolution

If composition reports `Source-schema node resolution requires global object identification to be enabled.`, you selected `source-schema` without enabling Global Object Identification. Add both `--enable-global-object-identification` and `--node-resolution source-schema` to the compose command.

Source-schema resolution covers only concrete `Node` implementations declared by a source schema with a public root `#!sdl Query.node(id: ID!): Node` lookup. If a valid dispatcher covers some implementations but another composite `Node` type is uncovered, composition emits an `UNSATISFIABLE_QUERY_PATH` warning. A request for an uncovered type can return `node: null`, with an error if the source resolver reports one. Add the type as a `Node` implementation in a source schema with a public root node lookup. If no public root dispatcher covers any `Node` implementation, composition fails.

See [GraphQL Global Object Identification](../entities-and-lookups.md#graphql-global-object-identification) for the required schema shape and the [composition log-code reference](../composition.md#log-codes-reference) for diagnostic details.

# Runtime Behavior

The gateway uses Apollo's entity protocol when it routes to Apollo Federation subgraphs.

**Entity batching.** When the gateway needs several entities of the same type from one subgraph, it sends one `_entities` call with all representations in the `representations` array. Identical representations are de-duplicated.

**Requirement threading.** When a field on one subgraph depends on data owned by another (the `@requires` case), the gateway resolves the required fields first. It then threads them into the representation it sends to the subgraph that needs them.

**Error propagation.** Errors returned by a subgraph and transport failures that prevent the gateway from reaching it are attached to the affected result paths and surfaced in the gateway response.

**Authorization and auditing.** Translated `@authenticated`, `@requiresScopes`, and `@policy` directives are enforced at the gateway before protected fields are resolved. When an audit provider is configured, Fusion commits the authorization audit record before issuing the subgraph request.

## Batching

Because entity keys travel in the `representations` argument, a single `_entities` call already resolves many entities at once. What is left to batch is the case where one plan wave needs several _different_ operations from the same subgraph, for example two `_entities` calls with different sub-selections.

For an Apollo Federation subgraph the gateway defaults to **alias batching only**: it merges those operations into one plain GraphQL operation with alias-prefixed root fields, which any spec-compliant GraphQL server can answer. Neither protocol extension, variable batching nor request batching, is assumed on this connector. Subgraphs connected through the default GraphQL connector keep the protocol-extension defaults instead.

If your federation server does accept JSON-array request batching, declare it in that source schema's settings and the gateway prefers it over alias batching:

```json
{
  "name": "Products",
  "transports": {
    "http": {
      "url": "https://products.internal/graphql",
      "capabilities": {
        "batching": {
          "requestBatching": true
        }
      }
    }
  }
}
```

Each flag you declare wins over the default on its own; the flags you leave out keep it. The snippet above therefore ends up with request batching **and** alias batching. To turn batching off completely for a federation subgraph, declare `"aliasBatching": false` as well.

See [Batching](../batching.md) for the three capabilities, how the gateway picks between them, and how errors are attributed to items of a merged operation.

# Current Limitations

Composition rejects unsupported Apollo Federation constructs with a specific error code, so the gateway does not produce a schema that would misbehave at runtime.

- **Apollo Federation v1 requires explicit source settings.** Set `extensions.chillicream.apolloFederationSupport.version` to exact `"1.0"` for that source. Raw v1 SDL without the marker is rejected with `FEDERATION_V1_NOT_SUPPORTED`. Federation v2 schemas continue to use their `@link`; for a remote source, the optional exact `"2.0"` marker selects `_service.sdl` acquisition without enabling the v1 parser.
- **`@composeDirective` is not supported.** Composition rejects `@composeDirective` with `FEDERATION_DIRECTIVE_NOT_SUPPORTED`. Remove the directive from the source schema.
- **Enums used in input positions must define identical value sets across subgraphs.** When an Apollo Federation subgraph is part of the composition, enum value merging resolves to union, so enums used only in output positions compose even when their values diverge. Enums used in any input position must still agree exactly and are otherwise rejected with `ENUM_VALUES_MISMATCH`; Apollo's input-only intersection merge is not performed. The `enumValuesMergeBehavior` merger setting can force strict merging.
- **A `@requires` path that reaches an `@external` field of an implementing type through a field of its interface is not supported when the subgraph resolves every other field of the path.** Composition reports `REQUIRE_INVALID_FIELDS`.

These error codes are listed in the [Composition log-code reference](../composition.md#log-codes-reference).

The connector achieves 100% compliance on the [GraphQL Hive federation-gateway-audit](https://github.com/graphql-hive/federation-gateway-audit) suite.

# Relationship to Migrating

The connector runs your Apollo Federation subgraphs as they are. It does not rewrite them. When you want to move a subgraph to the GraphQL Federation protocol (`[Lookup]` in place of `@key`, `[Require]` in place of `@requires`, and so on), see [Coming from Apollo Federation](../migration/coming-from-apollo-federation.md).

You do not have to choose one protocol for the whole graph. Apollo Federation and GraphQL Federation subgraphs compose together, so you can put the gateway in front of your existing Apollo Federation fleet first. Then you can move subgraphs to the GraphQL Federation protocol one at a time while the rest keep running unchanged.

# Next Steps

- Compose and run a gateway: [nitro fusion compose](../cli.md#nitro-fusion-compose) and [Getting Started](../getting-started.md).
- Understand entity resolution in the GraphQL Federation model: [Entities and Lookups](../entities-and-lookups.md).
- Extend interfaces across source schemas: [Interface Objects](../interface-objects.md).
- Move subgraphs to the GraphQL Federation protocol: [Coming from Apollo Federation](../migration/coming-from-apollo-federation.md).
