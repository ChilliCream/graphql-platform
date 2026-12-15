---
title: Migrate Hot Chocolate Fusion from 16.7 to 16.8
description: "Migration guide for Hot Chocolate Fusion v16.7 to v16.8: review code that assumes non-empty selection sets, now that the gateway accepts empty selection sets by default, fix source schemas with directives that reference themselves indirectly, or whose merged schema breaks GraphQL type system rules, both of which composition now rejects, and note that composition no longer copies `@authorize` or `ApplyPolicy` into the composed schema."
---

Update every Hot Chocolate Fusion package in the application to version 16.8 before applying these changes.

# Deprecations

## EnableEmptySelectionSets deprecated

`FusionOptions.EnableEmptySelectionSets` and `ValidationOptions.EnableEmptySelectionSets` are obsolete and will be removed in version 17. Remove settings that set them to `true`, which is now the default, see [Empty selection sets are valid by default](#empty-selection-sets-are-valid-by-default).

# Behavioral breaking changes

## Directives that reference themselves indirectly fail composition

Composition rejects a source schema in which a directive definition applies a directive that leads back to the definition through types or other directives, as the [GraphQL specification](https://spec.graphql.org/September2026/#sec-Type-System.Directives.Type-Validation) requires. In 16.7, composition rejected only a directive that applied itself directly. A source schema like the following now fails composition with the error code `HCV0033`:

```graphql
directive @a(arg: Int @b) on INPUT_FIELD_DEFINITION

directive @b(arg: I) on ARGUMENT_DEFINITION

input I {
  f: Int @a
}
```

```text
Invalid circular reference. The directive definition '@a' references itself via: '@a(arg:)', '@b(arg:)', 'I.f'. (Schema: 'products')
```

The path lists each reference from the directive back to itself: here, the argument `arg` of `@a` applies `@b`, whose argument `arg` has the type `I`, whose field `f` applies `@a`. Change the source schema so that no such path leads back to the directive.

## Empty selection sets are valid by default

The gateway accepts empty selection sets (`{ }`) on composite fields, on fragments, and on query and mutation operations, as the [September 2026 edition](https://spec.graphql.org/September2026/) of the GraphQL specification allows. In 16.7, `FusionOptions.EnableEmptySelectionSets` defaulted to `false`, and such an operation failed validation. A field with an empty selection set resolves to an empty object, such as `{ "me": {} }`, and an empty query or mutation returns `{ "data": {} }`. An empty subscription operation is still invalid.

The gateway selects `__typename` on the source schema in place of an empty selection set, so subgraphs need no update.

To keep rejecting empty selection sets, for example while other tools that process the same documents reject them, set the obsolete option to `false`:

```csharp
builder
    .AddGraphQLGateway()
    .ModifyOptions(o => o.EnableEmptySelectionSets = false);
```

## Merged schemas that break GraphQL type system rules fail composition

Composition rejects a merged schema that breaks a GraphQL type system rule, as the [GraphQL Federation specification](https://graphql.github.io/graphql-federation-spec/draft/#sec-Invalid-Merged-GraphQL) requires, even when every source schema satisfies the rule on its own. In 16.7, composition accepted such a merged schema. The rules cover input objects that cannot be provided a finite value, default values that form a cycle, default values that do not match the merged type or name an inaccessible input field, and deprecated arguments and input fields that merging makes required. A violation fails composition with the error code `INVALID_MERGED_GRAPHQL`.

Merging gives an input field the most restrictive of its types, so these two source schemas merge into the input field `limit: Int! = null`:

```graphql
# Source schema A
input Filter {
  limit: Int = null
}
```

```graphql
# Source schema B
input Filter {
  limit: Int!
}
```

```text
In the composed schema: The default value of input field 'Filter.limit' is not compatible with the type 'Int!'.
```

Change the source schemas so that the merged types, default values, and deprecations agree: here, remove the default value from source schema A, or make `limit` nullable in source schema B.

## `@authorize` is no longer part of the composed schema

Composition no longer copies the `@authorize` directive, its uses, or the `ApplyPolicy` enum from source schemas into the composed schema. In 16.7, composition merged them into the gateway schema, where the gateway did not enforce them. Hot Chocolate source schemas still apply and enforce `@authorize` as before; only the composed schema changes.

The first configuration that a 16.8 CLI composes and validates against a stage composed by 16.7 reports a schema change:

```text
Type system member ApplyPolicy was removed.
```

Clients that do not reference `ApplyPolicy` or `@authorize`, for example through introspection or generated code, are not affected. Check that this is the only change validation reports before publishing. After the first configuration composed by 16.8 is published to a stage, later validations against that stage no longer report it.

To express authorization requirements that the gateway enforces, use the `@authenticated`, `@requiresScopes`, and `@policy` directives in source schemas. Composition merges them into `@fusion__policy` in the composed schema. [Building Trust into Fusion](https://chillicream.com/blog/2026-12-09-building-trust-into-fusion) introduces these directives.
