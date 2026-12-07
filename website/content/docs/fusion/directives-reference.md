---
title: "Directive Reference"
description: "Reference for Fusion composition directives like @key, @lookup, @require, and @shareable, with SDL definitions, arguments, and composed output examples."
---

Fusion implements the [GraphQL Federation specification](https://graphql.github.io/graphql-federation-spec/draft/) (formerly the GraphQL Composite Schemas specification). The directives defined in this specification are applied to source schemas (subgraph schemas) to control how they compose into a unified composite schema. Each directive entry below shows its SDL definition, what it does, and a practical example with the resulting composed output.

In Hot Chocolate, many of these directives are expressed using C# attributes. See the individual guide pages for supported C# usage and tutorials.

# Quick Reference

| Directive                              | Locations                                 | Repeatable | Purpose                                           |
| -------------------------------------- | ----------------------------------------- | :--------: | ------------------------------------------------- |
| [`@key`](#key)                         | `OBJECT`, `INTERFACE`                     |    Yes     | Define entity identity                            |
| [`@lookup`](#lookup)                   | `FIELD_DEFINITION`                        |     No     | Mark entity lookup resolvers                      |
| [`@is`](#is)                           | `ARGUMENT_DEFINITION`                     |     No     | Map lookup arguments to entity fields             |
| [`@interfaceObject`](#interfaceobject) | `OBJECT`                                  |     No     | Contribute fields to an interface                 |
| [`@implement`](#implement)             | `FIELD_DEFINITION`                        |     No     | Replace a projected interface-object default      |
| [`@require`](#require)                 | `ARGUMENT_DEFINITION`                     |     No     | Declare cross-subgraph data dependencies          |
| [`@context`](#context)                 | `OBJECT`, `INTERFACE`, `UNION`            |    Yes     | Provide a named value to `@require` context paths |
| [`@shareable`](#shareable)             | `OBJECT`, `FIELD_DEFINITION`              |    Yes     | Allow multiple subgraphs to define the same field |
| [`@provides`](#provides)               | `FIELD_DEFINITION`                        |     No     | Declare locally-resolvable subfields              |
| [`@external`](#external)               | `FIELD_DEFINITION`                        |     No     | Mark field as owned by another subgraph           |
| [`@override`](#override)               | `FIELD_DEFINITION`                        |     No     | Migrate field ownership between subgraphs         |
| [`@internal`](#internal)               | `OBJECT`, `FIELD_DEFINITION`              |     No     | Hide from composite schema and merge process      |
| [`@inaccessible`](#inaccessible)       | 10 locations                              |     No     | Hide from client-facing composite schema          |
| [`@eventStream`](#eventstream)         | `FIELD_DEFINITION`                        |     No     | Back a subscription field with a message broker   |
| [`@eventCursor`](#eventcursor)         | `ARGUMENT_DEFINITION`, `FIELD_DEFINITION` |     No     | Mark the resume cursor for resumable streams      |

---

# Entity Identity and Resolution

## `@key`

Designates an entity's unique key, which identifies how to uniquely reference an instance of an entity across different source schemas.

```graphql
directive @key(fields: FieldSelectionSet!) repeatable on OBJECT | INTERFACE
```

| Argument | Type                 | Description                                                                      |
| -------- | -------------------- | -------------------------------------------------------------------------------- |
| `fields` | `FieldSelectionSet!` | A field selection set that forms the unique key (e.g. `"id"` or `"tenantId id"`) |

Each `@key` directive on a type specifies one distinct unique key for that entity. Apply multiple `@key` directives to define alternative keys that the gateway can use to resolve the entity. Fields referenced in a key are implicitly shareable across subgraphs -- you do not need to add `@shareable` to key fields.

Key fields may supply constant arguments to select a specific variant of a field (for example, `#!sdl @key(fields: "id(scope: LOCAL)")`). Argument values must be constant literals (no variables), must match the field's declared argument definitions, and all required arguments must be supplied. Composition reports unknown, incompatible, or missing-required arguments as `KEY_INVALID_ARGUMENTS`.

**Example -- single key:**

```graphql
# Source schema
type Product @key(fields: "id") {
  id: ID!
  name: String!
  price: Float!
}
```

```graphql
# Composed schema
type Product {
  id: ID!
  name: String!
  price: Float!
}
```

**Example -- multiple keys:**

```graphql
# Source schema
type Product @key(fields: "id") @key(fields: "sku") {
  id: ID!
  sku: String!
  name: String!
}
```

**Example -- composite key:**

```graphql
# Source schema (both fields required together)
type Product @key(fields: "id sku") {
  id: ID!
  sku: String!
  name: String!
}
```

> **In C#:** `#!csharp [EntityKey("id")]` attribute. See [Entities and Lookups](./entities-and-lookups.md).

---

## `@lookup`

Marks a field as an entity lookup resolver that the gateway uses to resolve an entity by a stable key.

```graphql
directive @lookup on FIELD_DEFINITION
```

Lookup fields provide the gateway with entry points into a subgraph for entity resolution. A source schema can define multiple lookup fields for the same entity to support resolution by different keys. Lookup fields must return a nullable type and must not return a list.

**Example:**

```graphql
# Source schema
type Query {
  productById(id: ID!): Product @lookup
  productByName(name: String!): Product @lookup
}

type Product @key(fields: "id") @key(fields: "name") {
  id: ID!
  name: String!
}
```

```graphql
# Composed schema
type Query {
  productById(id: ID!): Product
  productByName(name: String!): Product
}

type Product {
  id: ID!
  name: String!
}
```

> **In C#:** `[Lookup]` attribute. See [Entities and Lookups](./entities-and-lookups.md).

---

## `@is`

Maps a lookup argument to a field on the entity type when the argument name does not match the field name.

```graphql
directive @is(field: FieldSelectionMap!) on ARGUMENT_DEFINITION
```

| Argument | Type                 | Description                                                                   |
| -------- | -------------------- | ----------------------------------------------------------------------------- |
| `field`  | `FieldSelectionMap!` | A selection map that describes the mapping from entity fields to the argument |

When a lookup argument name matches the corresponding field on the return type, you can omit `@is`. Use `@is` when the names differ or when the mapping involves nested fields. Fields in the selection map may carry constant arguments (for example, `#!sdl @is(field: "id(scope: LOCAL)")`); argument values must be constant literals (no variables), must match the field's argument definitions, and all required arguments must be supplied. Argument errors surface as `IS_INVALID_FIELDS`.

**Example -- argument name differs from field name:**

```graphql
# Source schema
type Query {
  personById(personId: ID! @is(field: "id")): Person @lookup
}

type Person @key(fields: "id") {
  id: ID!
  name: String!
}
```

```graphql
# Composed schema
type Query {
  personById(personId: ID!): Person
}

type Person {
  id: ID!
  name: String!
}
```

**Example -- nested field reference:**

```graphql
# Source schema
type Query {
  personByAddressId(id: ID! @is(field: "address.id")): Person @lookup
}
```

> **In C#:** The `@is` mapping is inferred automatically from the argument name. When it does not match, use the field parameter convention described in [Entities and Lookups](./entities-and-lookups.md).

---

# Interface Objects

## `@interfaceObject`

Declares an object type as a stand-in for an interface with the same name in another source schema. The stand-in can contribute fields to the interface without declaring its concrete implementations.

```graphql
directive @interfaceObject on OBJECT
```

The stand-in must declare at least one `@key`, and each key must match a key on the interface entity. A source that contributes non-key fields through the stand-in must also provide a lookup returning the stand-in.

**Example:**

```graphql
# Catalog source schema
interface Media @key(fields: "id") {
  id: ID!
  title: String!
}

type Book implements Media @key(fields: "id") {
  id: ID!
  title: String!
}
```

```graphql
# Analytics source schema
type Query {
  mediaByKey(id: ID!): Media @lookup @internal
}

type Media @interfaceObject @key(fields: "id") {
  id: ID!
  views: Int!
}
```

```graphql
# Composed schema
interface Media {
  id: ID!
  title: String!
  views: Int!
}

type Book implements Media {
  id: ID!
  title: String!
  views: Int!
}
```

See [Interface Objects](./interface-objects.md) for lookup requirements, projected fields, and concrete type recovery.

---

## `@implement`

Marks a field as an explicit implementation that replaces a default projected from an interface object.

```graphql
directive @implement on FIELD_DEFINITION
```

Use `@implement` only when a concrete object or a more-specific interface stand-in declares a field that would otherwise adopt a projected default. Composition rejects an unmarked replacement and rejects `@implement` when there is no applicable default.

**Example:**

```graphql
# Catalog source schema
type Book implements Media @key(fields: "id") {
  id: ID!
  title: String!
  views: Int! @implement
}
```

```graphql
# Analytics source schema
type Media @interfaceObject @key(fields: "id") {
  id: ID!
  views: Int!
}
```

In the composed schema, Catalog owns `Book.views`. Other `Media` implementations continue to use the Analytics default.

See [Replace a Projected Default](./interface-objects.md#replace-a-projected-default) for the complete pattern.

---

# Data Requirements

## `@require`

Declares that a resolver argument needs data from fields owned by other subgraphs. The gateway resolves the required data first, then passes it to the resolver. Arguments annotated with `@require` are removed from the composed client-facing schema.

```graphql
directive @require(field: FieldSelectionMap!) on ARGUMENT_DEFINITION
```

| Argument | Type                 | Description                                                             |
| -------- | -------------------- | ----------------------------------------------------------------------- |
| `field`  | `FieldSelectionMap!` | A selection map describing which fields from the entity type are needed |

Use `@require` when a resolver in one subgraph needs data that another subgraph owns. The gateway handles the data fetching automatically. This shifts cross-service data dependencies from hidden runtime failures to validated build-time contracts. Fields in the selection map may carry constant arguments to select a specific variant (for example, `#!sdl @require(field: "dimension(unit: METRIC)")`); argument values must be constant literals (no variables), must match the field's argument definitions, and all required arguments must be supplied. Argument errors surface as `REQUIRE_INVALID_FIELDS`.

**Example -- scalar requirement:**

```graphql
# Source schema (Shipping subgraph)
type Product {
  shippingEstimate(zip: String!, weight: Float! @require(field: "weight")): Int!
}
```

```graphql
# Composed schema (weight argument removed)
type Product {
  shippingEstimate(zip: String!): Int!
}
```

**Example -- structured requirement with input type:**

```graphql
# Source schema
type Product {
  delivery(
    zip: String!
    dimension: ProductDimensionInput!
      @require(field: "{ size: dimension.size, weight: dimension.weight }")
  ): DeliveryEstimates
}
```

> **In C#:** `[Require]` attribute on method parameters. See [Data Requirements](./data-requirements-and-mapping.md).

## `@context`

Declares that every value of the annotated type provides a named context. A `@require` field selection map in the same source schema reads from the context with a context path such as `$userContext.userCurrency.isoCode`. Arguments that read from a context are removed from the composed client-facing schema like any other `@require` argument.

```graphql
directive @context(name: String!) repeatable on OBJECT | INTERFACE | UNION
```

| Argument | Type      | Description                                                                                        |
| -------- | --------- | -------------------------------------------------------------------------------------------------- |
| `name`   | `String!` | The name of the context. It starts with an ASCII letter and contains only ASCII letters and digits |

**Example -- currency of the current user:**

```graphql
# Source schema
type Query {
  me: User
  transactionById(id: ID!): Transaction @lookup @internal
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
  amount(
    currency: String! @require(field: "$userContext.userCurrency.isoCode")
  ): Int!
}
```

When a query selects `Transaction.amount` below a `User`, the gateway passes the `isoCode` of that user's `userCurrency` as the `currency` argument. Clients do not see the `currency` argument.

```csharp
[Context("userContext")]
public sealed class User
{
    public required string Id { get; init; }

    public required Currency UserCurrency { get; init; }

    public required List<Transaction> Transactions { get; init; }
}

[QueryType]
public static partial class TransactionQueries
{
    [Lookup, Internal]
    public static async Task<Transaction?> GetTransactionByIdAsync(
        [ID<Transaction>] int id,
        ITransactionByIdDataLoader transactionById,
        CancellationToken cancellationToken)
        => await transactionById.LoadAsync(id, cancellationToken);
}

[ObjectType<Transaction>]
public static partial class TransactionNode
{
    public static int GetAmount(
        [Parent] Transaction transaction,
        [Require("$userContext.userCurrency.isoCode")] string currency)
        => CurrencyConverter.Convert(transaction.Amount, currency);
}
```

**Rules:**

- The gateway uses the nearest value above the field that provides the context. If several types on the path provide the same context, the one closest to the field wins.
- The value the field is selected on does not provide the context for that field. A field reads only from values above it.
- Every query path that reaches the field must pass through a value that provides the context, unless another source schema can resolve the field without it. Otherwise composition raises `UNSATISFIABLE_QUERY_PATH`.
- A context name starts with an ASCII letter and contains only ASCII letters and digits. Violations raise `CONTEXT_NAME_INVALID`.
- The context must be provided by a type in the same source schema as the field that reads it. Otherwise composition raises `REQUIRE_CONTEXT_NOT_SET`. The fields that the path selects can be served by any source schema.
- The source schema that declares the field needs a lookup for the field's parent type. Without one, composition raises `UNSATISFIABLE_QUERY_PATH`.
- That lookup must be `@internal`. A public lookup lets a client reach the field without a value that provides the context, and composition raises `UNSATISFIABLE_QUERY_PATH`.
- A context path can appear inside the object or list selection of another path, for example `items[{ weight: weight, currency: $tenant.currency }]`.
- A context path is not allowed on interface fields or on fields that implement an interface field (`REQUIRE_CONTEXT_ON_INTERFACE`).
- An argument that reads from a context cannot have a default value (`REQUIRE_CONTEXT_DEFAULT_VALUE`).
- `@context` is not allowed on types that are annotated with `@interfaceObject` (`CONTEXT_ON_INTERFACE_OBJECT`).
- A context path is only allowed in `@require`. In `@is` it raises `IS_FIELDS_HAS_CONTEXT_PATH`.

> **In C#:** `[Context]` attribute on classes, structs and interfaces. See [Data Requirements](./data-requirements-and-mapping.md) for the syntax of context paths.

---

# Field Ownership and Sharing

## `@shareable`

Allows multiple subgraphs to define the same field. Without `@shareable`, defining the same non-key field in two subgraphs causes a composition error.

```graphql
directive @shareable repeatable on OBJECT | FIELD_DEFINITION
```

When multiple subgraphs mark the same field as `@shareable`, they declare that the field is semantically equivalent across all definitions. The gateway is free to resolve the field from any subgraph that defines it. Apply `@shareable` to an object type to make all its fields shareable.

**Example:**

```graphql
# Source schema A (Products subgraph)
type Product @key(fields: "id") {
  id: ID!
  name: String! @shareable
  description: String!
}
```

```graphql
# Source schema B (Inventory subgraph)
type Product @key(fields: "id") {
  id: ID!
  name: String! @shareable
  inStock: Boolean!
}
```

```graphql
# Composed schema
type Product {
  id: ID!
  name: String!
  description: String!
  inStock: Boolean!
}
```

> **In C#:** `[Shareable]` attribute. See [Field Ownership](./field-ownership-and-sharing.md).

---

## `@provides`

Declares that a field returning an entity can resolve specific subfields of that entity locally, without requiring an additional call to another subgraph.

```graphql
directive @provides(fields: FieldSelectionSet!) on FIELD_DEFINITION
```

| Argument | Type                 | Description                                                                                        |
| -------- | -------------------- | -------------------------------------------------------------------------------------------------- |
| `fields` | `FieldSelectionSet!` | A field selection set describing the subfields of the returned type that this subgraph can resolve |

This is a query-planning optimization. When a client requests provided subfields through this particular field path, the gateway resolves them from the current subgraph instead of making a separate call. Fields referenced in `@provides` must be marked `@external` on the return type. Fields in a `@provides` selection must not have arguments; composition reports any argument usage as `PROVIDES_FIELDS_HAS_ARGUMENTS`.

**Example:**

```graphql
# Source schema (Reviews subgraph)
type Review {
  id: ID!
  body: String!
  author: User @provides(fields: "email")
}

type User @key(fields: "id") {
  id: ID!
  email: String! @external
}
```

```graphql
# Composed schema
type Review {
  id: ID!
  body: String!
  author: User
}

type User {
  id: ID!
  email: String!
}
```

> **In C#:** `#!csharp [Provides("email")]` attribute. See [Field Ownership](./field-ownership-and-sharing.md).

---

## `@external`

Marks a field as owned by another subgraph. The current subgraph references the field for entity identification (via `@key`) or to provide it locally through `@provides`.

```graphql
directive @external on FIELD_DEFINITION
```

Every `@external` field must be referenced by at least one `@provides` directive or used in a `@key`. An unused `@external` field causes a composition error. External fields cannot be combined with `@override` or `@provides` on the same field.

**Example -- external field used with `@provides`:**

```graphql
# Source schema (Reviews subgraph)
type Review {
  id: ID!
  author: User @provides(fields: "email")
}

type User @key(fields: "id") {
  id: ID!
  email: String! @external
}
```

**Example -- external field used as entity key:**

```graphql
# Source schema (Payments subgraph)
type Product @key(fields: "sku") {
  sku: String! @external
  price: Float!
}

type Query {
  productBySku(sku: String!): Product @lookup
}
```

> **In C#:** `[External]` attribute (from `HotChocolate.ApolloFederation.Types`). See [Field Ownership](./field-ownership-and-sharing.md).

---

## `@override`

Migrates field ownership from one subgraph to another. The current subgraph takes responsibility for resolving the field, and the original subgraph stops serving it. The original subgraph does not need to be modified.

```graphql
directive @override(from: String!) on FIELD_DEFINITION
```

| Argument | Type      | Description                                                       |
| -------- | --------- | ----------------------------------------------------------------- |
| `from`   | `String!` | The name of the source schema that originally provided this field |

Use `@override` to move a field to a new subgraph during schema evolution. The overriding subgraph typically marks the entity's key fields as `@external`. Cyclic overrides cause a composition error.

**Example:**

```graphql
# Source schema: original Catalog subgraph (unchanged)
type Product @key(fields: "id") {
  id: ID!
  name: String!
  price: Float!
}
```

```graphql
# Source schema: new Payments subgraph (takes over price)
type Product @key(fields: "id") {
  id: ID! @external
  price: Float! @override(from: "Catalog")
  tax: Float!
}
```

```graphql
# Composed schema
type Product {
  id: ID!
  name: String!
  price: Float!
  tax: Float!
}
```

> **In C#:** `#!csharp [Override("Catalog")]` attribute (from `HotChocolate.ApolloFederation.Types`). See [Schema Exposure and Evolution](./schema-exposure-and-evolution.md).

---

# Visibility

## `@internal`

Hides a type or field from the composite schema and excludes it from the standard schema-merging process. The gateway can still use internal fields as lookup entry points for entity resolution.

```graphql
directive @internal on OBJECT | FIELD_DEFINITION
```

Internal types and fields do not collide with similarly named fields or types on other source schemas, because they bypass merge rules entirely. Use `@internal` to create resolution-only entry points that clients cannot query directly.

**Example:**

```graphql
# Source schema A
type Query {
  productById(id: ID!): Product @lookup
  productBySku(sku: ID!): Product @lookup @internal
}

type Product @key(fields: "id") @key(fields: "sku") {
  id: ID!
  sku: ID!
  name: String!
}
```

```graphql
# Composed schema (internal lookup removed)
type Query {
  productById(id: ID!): Product
}

type Product {
  id: ID!
  sku: ID!
  name: String!
}
```

> **In C#:** `[Internal]` attribute. See [Schema Exposure and Evolution](./schema-exposure-and-evolution.md).

---

## `@inaccessible`

Prevents a type system member from appearing in the client-facing composite schema, even if it is accessible in the underlying source schemas.

```graphql
directive @inaccessible on FIELD_DEFINITION | OBJECT | INTERFACE | UNION | ARGUMENT_DEFINITION | SCALAR | ENUM | ENUM_VALUE | INPUT_OBJECT | INPUT_FIELD_DEFINITION
```

Unlike `@internal`, inaccessible elements still participate in composition merging and can be referenced by `@require` dependencies in other subgraphs. If any source schema marks a type system member as `@inaccessible`, it is hidden from the composite schema -- even if other schemas expose the same member without `@inaccessible`.

**Example:**

```graphql
# Source schema A
type Product @key(fields: "id") @key(fields: "sku") {
  id: ID!
  sku: String! @inaccessible
  name: String!
}
```

```graphql
# Source schema B
type Product @key(fields: "sku") {
  sku: String!
  price: Float!
}
```

```graphql
# Composed schema (sku hidden by schema A's @inaccessible)
type Product {
  id: ID!
  name: String!
  price: Float!
}
```

> **In C#:** `[Inaccessible]` attribute. See [Schema Exposure and Evolution](./schema-exposure-and-evolution.md).

---

# `@internal` vs `@inaccessible`

These two directives both hide elements from the composite schema, but they behave differently during composition:

| Aspect         | `@internal`                      | `@inaccessible`                       |
| -------------- | -------------------------------- | ------------------------------------- |
| Scope          | Local to its source schema       | Global across all subgraphs           |
| Merge behavior | Bypasses merge rules entirely    | Participates in merge, then hidden    |
| Collision      | No collisions with other schemas | Hides even if other schemas expose it |
| Use case       | Internal lookup entry points     | Restrict client access to fields      |

Use `@internal` when a field or type exists solely for the gateway's entity resolution and should not interact with other schemas at all. Use `@inaccessible` when a field carries data that other subgraphs may depend on through `@require`, but clients should not query it directly.

---

# Federated Event Streams

## `@eventStream`

Backs a subscription root field with a message broker (NATS, Kafka, Azure Event Hubs, Amazon SQS, or Redis). The gateway subscribes to the configured topics and, for each event, resolves the field's selection set across the subgraphs from the event payload.

```graphql
directive @eventStream(
  message: FieldSelectionSet!
  topics: [String!]
  broker: String
) on FIELD_DEFINITION
```

| Argument  | Type                 | Description                                                                                                                             |
| --------- | -------------------- | --------------------------------------------------------------------------------------------------------------------------------------- |
| `message` | `FieldSelectionSet!` | The shape of the event payload, as a selection set over the field's return type (e.g. `"{ id }"`).                                      |
| `topics`  | `[String!]`          | The broker topic(s) to subscribe to. Supports `{$args.<name>}` templates. When omitted, inferred from the field name and its arguments. |
| `broker`  | `String`             | The name of the registered broker. Defaults to the unnamed broker.                                                                      |

**Example -- broker-backed subscription:**

```graphql
# Source schema (Products subgraph)
type Subscription {
  onProductPriceChanged(productId: ID!): Product @eventStream(message: "{ id }")
}
```

```graphql
# Composed schema
type Subscription {
  onProductPriceChanged(productId: ID!): Product
}
```

The directive is removed from the client-facing schema; the gateway records the broker binding on its internal subscribe metadata.

> **In C#:** `[EventStream("...")]` attribute or `.EventStream(...)`. See [Subscriptions](./subscriptions.md).

---

## `@eventCursor`

Enables resumable subscriptions. On a subscription field argument it marks the input that accepts a resume cursor; on an output field it marks the value that carries each event's cursor for the client to store and replay after a reconnect.

```graphql
directive @eventCursor on ARGUMENT_DEFINITION | FIELD_DEFINITION
```

The marked argument and field must both be of type `String`. A subscription field may declare at most one cursor argument and at most one cursor field.

**Example -- resumable subscription:**

```graphql
# Source schema (Products subgraph)
type Subscription {
  onProductPriceChanged(
    productId: ID!
    after: String @eventCursor
  ): ProductPriceChange @eventStream(message: "{ product { id } }")
}

type ProductPriceChange {
  product: Product!
  cursor: String @eventCursor
}
```

```graphql
# Composed schema
type Subscription {
  onProductPriceChanged(productId: ID!, after: String): ProductPriceChange
}

type ProductPriceChange {
  product: Product!
  cursor: String
}
```

During composition the two `@eventCursor` markers are recorded on the gateway's internal subscribe metadata (as `cursorField` and `cursorArgument`), so the gateway knows which field surfaces the cursor and which argument resumes the stream.

> **In C#:** `[EventCursor]` attribute or `.EventCursor()`. See [Client-resumable subscriptions](./subscriptions.md#client-resumable-subscriptions).

---

# See Also

- [Cost Analysis](./cost-analysis.md) -- How source `@cost` and `@listSize` metadata is derived and enforced
- [GraphQL Federation specification](https://graphql.github.io/graphql-federation-spec/draft/) -- The specification that defines these directives
- [Getting Started](./getting-started.md) -- Introduction to Fusion in practice
- [Entities and Lookups](./entities-and-lookups.md) -- Entity resolution patterns with `@key`, `@lookup`, and `@is`
- [Field Ownership](./field-ownership-and-sharing.md) -- Ownership model with `@shareable`, `@external`, and `@provides`
- [Data Requirements](./data-requirements-and-mapping.md) -- Cross-subgraph data dependencies with `@require`
- [Schema Exposure and Evolution](./schema-exposure-and-evolution.md) -- Visibility control with `@internal`, `@inaccessible`, and `@override`
- [Subscriptions](./subscriptions.md) -- Federated event streams with `@eventStream` and `@eventCursor`
- [Cache Control](./cache-control.md) -- CDN and HTTP caching behavior
- [Composition](./composition.md) -- How directives affect schema merging
