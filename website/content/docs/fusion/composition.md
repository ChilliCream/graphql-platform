---
title: "Composition"
description: "How Fusion composition validates and merges source schemas into an execution schema, with the pipeline phases explained."
---

# What Is Composition?

Composition is the build-time process that takes one or more **source schemas** (the schemas exported by your subgraphs) and produces a single, validated, distributable **execution schema** that the gateway uses to plan and execute distributed queries.

Each subgraph is a standalone GraphQL service that exposes a source schema. On its own, a source schema cannot tell whether its types are compatible with the rest of your system, whether the fields it declares actually overlap correctly with another team's source schema, or whether every entity it references can be resolved somewhere. Composition is the step that answers these questions before anything is deployed.

The pipeline runs on the developer machine or in CI. It validates each source schema individually, checks that the schemas are compatible with each other, merges them into one unified schema, validates the merged result, and finally checks that every reachable field can be resolved by at least one subgraph. If any of those phases produces errors, composition fails and emits diagnostic log codes that point to the exact rule that was violated.

The output of a successful composition is a **Fusion archive**: a package built around the execution schema. Lookup, key, and ownership information is embedded directly into the schema as directives, so the gateway has everything it needs to plan and execute distributed queries by reading the schema alone. The gateway loads this archive at startup and never sees raw source schemas, only the composed result.

Composition is the safety net of a Fusion deployment. It catches schema conflicts (mismatched types, broken `@key` references, unreachable fields, ambiguous ownership) at build time, not at request time. A query that succeeds against the gateway is guaranteed to be answerable by your fleet of subgraphs because composition has already proven it.

If you are still onboarding, start with [Getting Started](./getting-started.md). The pages on [Entities and Lookups](./entities-and-lookups.md) and [Field Ownership](./field-ownership-and-sharing.md) cover the directives that most composition errors relate to.

# The Composition Pipeline

Composition runs as an ordered set of phases. Each phase reads the output of the previous one, runs its rules, and either passes the schema to the next phase or aborts with diagnostic errors. Composition halts at the first phase that produces errors. Within a single phase, several errors may be reported together before the pipeline stops at the phase boundary.

```mermaid
flowchart TD
    A[Source Schemas] --> B[1. Parse]
    B --> C[2. Preprocess]
    C --> D[3. Enrich]
    D --> E[4. Validate Source Schemas]
    E --> F[5. Pre-Merge Validation]
    F --> G[6. Merge]
    G --> H[7. Post-Merge Validation]
    H --> I[8. Validate Satisfiability]
    I --> J[Execution Schema]
    B -.fail.-> X[Composition Error]
    C -.fail.-> X
    D -.fail.-> X
    E -.fail.-> X
    F -.fail.-> X
    G -.fail.-> X
    H -.fail.-> X
    I -.fail.-> X
```

## 1. Parse Source Schemas

Parses each source schema into an internal representation. This phase catches syntactically invalid SDL (`INVALID_GRAPHQL`).

## 2. Preprocess Source Schemas

Normalizes each source schema for composition. This includes applying tag-based exclusions and any version-specific or interop transformations needed before the validation phases run.

In an Apollo Federation source schema, an `@authenticated`, `@requiresScopes` or `@policy` directive that is not imported through `@link` is treated as the authorization directive when its local definition is compatible or absent. An incompatible local definition fails composition.

## 3. Enrich Source Schemas

Decorates each schema with metadata extracted from directives, such as key fields, shareability, accessibility flags, and lookup information. The metadata is attached to types and fields so later phases can reason about them efficiently without re-parsing directive arguments.

## 4. Validate Source Schemas

Runs per-schema validation rules against each source schema independently. Each source schema is checked on its own at this stage, before any cross-schema reasoning. Examples of issues caught here include `@external` placed on an interface field, malformed `@key` selection sets, root types with non-default names, and `@override` referencing the same source schema.

## 5. Pre-Merge Validation

Validates compatibility _across_ source schemas. This is where the pipeline checks that two source schemas which both define the same type agree on its shape: enum values match, output field types are mergeable, external argument types align, and input types declare the same required fields. Most "two source schemas disagree" diagnostics are surfaced here.

## 6. Merge Source Schemas

Combines all validated source schemas into a single merged schema. Same-named types are unified, Fusion metadata is applied, and lookup information is recorded so the gateway knows which subgraph owns which field.

## 7. Post-Merge Validation

Validates the merged schema as a whole. The rules here treat the composed schema as if it were a single GraphQL schema and check global invariants: no merged type is empty, all interfaces are implemented, no field references an inaccessible or internal type, the root query type exposes accessible fields, and default values do not point at inaccessible enum values. The merged schema must also satisfy the GraphQL type system rules for input object cycles, default values, and the deprecation of required arguments and input fields, which merging can break even when every source schema satisfies them (`INVALID_MERGED_GRAPHQL`). Post-merge validation also checks that a field reading other fields through `@require` or a lookup key declares every policy requirement of those fields. A field that a source schema declares on a type it cannot reach from its root types fails composition with `UNREACHABLE_SOURCE_FIELD` when clients can reach the type in the composite schema and no other source schema resolves the field.

## 8. Validate Satisfiability

Performs reachability analysis. Starting from the root types, the pipeline walks every reachable field in the merged schema and confirms it can be resolved by at least one subgraph given the available `@lookup` and `@key` paths. If a field is reachable from a query but no subgraph can produce it, satisfiability reports `UNSATISFIABLE_QUERY_PATH`. This is normally an error. When source-schema node resolution has a usable dispatcher but does not cover a composite `Node` type, Fusion reports a warning because the source resolver can return `null` or an error at runtime.

# Cost Metadata Derivation

Fusion composition records each compatible source usage as an internal `@fusion__cost` or `@fusion__listSize` provenance entry, folds the source values, and projects the result as a public directive. A public `@cost` or `@listSize` directive is emitted only when at least one source has a compatible usage. The internal entries identify the source schema and preserve its declared values. An unannotated serving source contributes the coordinate default to the public `@cost` fold without adding an internal provenance entry.

Both folds only consider serving sources: a source schema that resolves the field itself. A source that provides the field only as partial (for example an Apollo Federation `@external` field returned through `@provides`) is not a serving source for either fold, so an unannotated partial member contributes neither the coordinate's default weight nor a gap that widens the `@listSize` bound. Its own `@cost` or `@listSize` usage, when declared, still folds in and is still recorded as its own provenance entry.

A usage without a local directive definition receives the canonical definition during composition. A locally declared definition can use a compatible subset of the canonical arguments.

For `@cost`, the public weight is the maximum effective weight across every serving source. A declared weight is effective as written. An unannotated serving source contributes the default for the coordinate:

| Coordinate                                            | Default weight |
| ----------------------------------------------------- | -------------- |
| Object type                                           | `1`            |
| Scalar or enum type                                   | `0`            |
| Output field returning an object, interface, or union | `1`            |
| Output field returning a scalar or enum               | `0`            |
| Argument or input field with an input-object value    | `1`            |
| Argument or input field with a scalar, enum, or ID    | `0`            |

For example, a composite-typed coordinate with weight `-7` in one source and no declared weight in another source derives the public weight `1`. Given these two source schemas:

```graphql
# Schema A
type Query {
  book: Book @cost(weight: "-7")
}

type Book {
  id: ID
}
```

```graphql
# Schema B
type Query {
  book: Book
}

type Book {
  id: ID
}
```

Composition folds `Query.book` to the public weight `1` and records schema A's declared value as its own provenance entry; schema B contributes the coordinate default without one:

```graphql
type Query @fusion__type(schema: A) @fusion__type(schema: B) {
  book: Book
    @cost(weight: "1")
    @fusion__cost(schema: A, weight: "-7")
    @fusion__field(schema: A)
    @fusion__field(schema: B)
}
```

The public `@listSize` directive applies these folds:

| Argument                             | Fold                                                                   |
| ------------------------------------ | ---------------------------------------------------------------------- |
| `assumedSize`                        | Maximum over sources that declare it.                                  |
| `slicingArguments` and `sizedFields` | Deterministic union in first-seen order.                               |
| `requireOneSlicingArgument`          | Apply each source definition's default when omitted, then true if any. |
| `slicingArgumentDefaultValue`        | Maximum over sources that declare it.                                  |

The name unions are preserved as declared. A name that does not match an argument or child field in the composite schema contributes no runtime value, and list-size selection continues through its remaining fallbacks.

For `assumedSize`, given these two source schemas:

```graphql
# Schema A
type Query {
  field: [Int] @listSize(assumedSize: 10)
}
```

```graphql
# Schema B
type Query {
  field: [Int] @listSize(assumedSize: 5)
}
```

Composition folds `assumedSize` to the maximum of the two, `10`, and records both declared values as provenance entries:

```graphql
type Query @fusion__type(schema: A) @fusion__type(schema: B) {
  field: [Int]
    @listSize(assumedSize: 10)
    @fusion__field(schema: A)
    @fusion__field(schema: B)
    @fusion__listSize(schema: A, assumedSize: 10)
    @fusion__listSize(schema: B, assumedSize: 5)
}
```

The `slicingArgumentDefaultValue` argument is optional. A source can use a spec-only `@listSize` definition that omits this ChilliCream extension, and it composes without a warning. If every source omits the value, the public directive omits it too.

Composition reports a normal `INVALID_GRAPHQL` error for invalid locally declared definitions. Applying an argument-less local `@cost` definition reports `The @cost directive must have a 'weight' argument of type String.`, the source schema name, and the usage coordinate.

## Default List Size

The assumed size for a list field that carries no applicable `@listSize` information is a composition setting, not a gateway runtime option. Set `SourceSchemaMergerOptions.DefaultListSize` on the composer:

```csharp
var options = new SchemaComposerOptions
{
    Merger =
    {
        DefaultListSize = 100
    }
};
```

When set, composition writes the value onto the execution schema with a schema-level `@fusion__cost_options(defaultListSize:)` directive, and folds it into the effective `assumedSize` of a field for which at least one serving source declares a `@listSize`, so the public `@listSize` reflects the higher, sound bound. For a field no source annotates, composition emits no `@listSize` and the gateway applies the value directly from `@fusion__cost_options`. When absent (the default), no `@fusion__cost_options` usage is emitted and the gateway treats an unannotated list as unbounded.

See [Cost Analysis](./cost-analysis.md) for gateway enforcement, reporting, and options.

# Common Scenarios

A few rules account for most composition failures. Knowing the shape of the error helps you spot the cause quickly.

**Two source schemas return incompatible types for the same field.** If `Product.price` is `Float` in one source schema and `Int` in another, composition fails with [`OUTPUT_FIELD_TYPES_NOT_MERGEABLE`](./composition-errors/output-field-types-not-mergeable.md). Scalar and enum return types must match exactly, while object, interface, and union types merge when one declared type is a supertype of the others (for example, `Product` and a `#!sdl union FeaturedItem = Product` merge to `FeaturedItem`). Align the types when no common supertype exists.

**A field is defined in multiple source schemas without `@shareable`.** Defining `User.name` in both Accounts and Reviews without marking it `@shareable` produces [`INVALID_FIELD_SHARING`](./composition-errors/invalid-field-sharing.md).

```graphql
# Accounts source schema
type User @key(fields: "id") {
  id: ID!
  name: String!
}

# Reviews source schema
type User @key(fields: "id") {
  id: ID!
  name: String!
}
```

Composition emits one diagnostic per non-shareable definition, so both source schemas are reported:

> The field 'User.name' in schema 'Accounts' must be shareable.
>
> The field 'User.name' in schema 'Reviews' must be shareable.

Add `@shareable` to `User.name` in both source schemas that define it. See [Field Ownership](./field-ownership-and-sharing.md) for when sharing is appropriate.

If you do not want to mark shared fields manually, you can set the per-source-schema `preprocessor.inferShareable` option in that schema's `schema-settings.json` to `true`. When enabled, the composition automatically marks every field on that source schema that is also exposed by other source schemas as `@shareable`. Only enable `inferShareable`, if there are other processes in place that ensure fields are semantically the same across source schemas.

**`@key` references a field that does not exist on the type.** A `#!sdl @key(fields: "sku")` on a type that has no `sku` field fails with [`KEY_INVALID_FIELDS`](./composition-errors/key-invalid-fields.md). The fix is to either add the missing field to the type or correct the selection set in the `@key` directive. See [Entities and Lookups](./entities-and-lookups.md) for the rules around key selection sets.

# Composition Errors

Every diagnostic that composition reports has a code, such as `INVALID_FIELD_SHARING`. Each code has its own page under [Composition Errors](./composition-errors/index.md) with an example that produces it, the fix, and links to the concept behind it. Codes are stable identifiers and are safe to match on in CI scripts.
