---
title: Migrate Hot Chocolate from 16.7 to 16.8
metaTitle: "Hot Chocolate 16.8 Migration Guide"
description: "Migration guide for Hot Chocolate v16.7 to v16.8: review code that assumes non-empty selection sets, now that empty selection sets are valid by default, review operation costs, now that fields added by type interceptors get the default resolver cost, update code that compares directive argument coordinates, which now name the directive, update code that reads or passes the `@deprecated` reason, which is now non-null, and fix directives that reference themselves indirectly, which schema validation now rejects."
---

Update every `HotChocolate.*` package in the application to version 16.8 before applying these changes.

# Deprecations

## Draft20230127 transport version deprecated

`HttpTransportVersion.Draft20230127` is obsolete. It selects the same behavior as `Draft20250508`. Use `Latest`, which resolves to the server's default version, or `Draft20250508` to keep the current behavior, see [Transport Versions](../server/http-transport.md#transport-versions).

## Draft20260903 transport version renamed to September2026

`HttpTransportVersion.Draft20260903` is obsolete. Use `HttpTransportVersion.September2026`, which names the [September 2026 edition](https://http-spec.graphql.org/September2026/) of the GraphQL over HTTP specification and selects the same behavior, see [Transport Versions](../server/http-transport.md#september2026).

## EnableEmptySelectionSets deprecated

`SchemaOptions.EnableEmptySelectionSets`, `IReadOnlySchemaOptions.EnableEmptySelectionSets`, and `ValidationOptions.EnableEmptySelectionSets` are obsolete and will be removed in version 17. Remove settings that set them to `true`, which is now the default, see [Empty selection sets are valid by default](#empty-selection-sets-are-valid-by-default).

# Behavioral breaking changes

## Deprecation reason is non-null

The `reason` argument of `@deprecated` has the type `String!` with the default `"No longer supported"`, as declared in the [GraphQL specification](https://spec.graphql.org/September2026/#sec--deprecated). In 16.7, its type was `String`. Introspection reports the new type, so update clients and tools that compare the declaration of `@deprecated`.

Applying `@deprecated` in code with a `null` reason, as in `Directive("deprecated", new ArgumentNode("reason", NullValueNode.Default))`, fails schema building with an invalid argument error. Use `Deprecated()` on the descriptor to deprecate a member with the default reason.

`DeprecatedDirective.Reason` is a non-nullable `string`. The parameterless constructor of `DeprecatedDirective` sets the default reason, and the constructor that takes a reason throws an `ArgumentNullException` for `null`. Use the parameterless constructor where code passed `null` to get the default reason.

## Directive argument coordinates name the directive

The schema coordinate of a directive argument has the form `@directive(argument:)`, as in `@cost(weight:)`. In 16.7, `DirectiveArgument.Coordinate` returned `cost.weight`, and errors named the argument that way: schema errors such as an incompatible default value, and the `coordinate` extension of a request error for an invalid directive argument value. Update code and clients that compare directive argument coordinates with the old form.

## Directives that reference themselves indirectly are rejected

A directive definition must not apply a directive that leads back to the definition through types or other directives, as the [GraphQL specification](https://spec.graphql.org/September2026/#sec-Type-System.Directives.Type-Validation) requires. In 16.7, schema validation rejected only a directive that applied itself directly. A schema like the following now fails to build:

```graphql
directive @a(arg: Int @b) on INPUT_FIELD_DEFINITION

directive @b(arg: I) on ARGUMENT_DEFINITION

input I {
  f: Int @a
}
```

```text
Invalid circular reference. The directive definition '@a' references itself via: '@a(arg:)', '@b(arg:)', 'I.f'.
```

The path lists each reference from the directive back to itself: here, the argument `arg` of `@a` applies `@b`, whose argument `arg` has the type `I`, whose field `f` applies `@a`. Change the schema so that no such path leads back to the directive. A cycle through directives applied to directive definitions alone, such as `directive @a @b` with `directive @b @a`, still fails earlier, with an error that the dependencies of the directives cannot be resolved. The check runs when `StrictValidation` is enabled, which is the default.

## Empty selection sets are valid by default

Validation accepts empty selection sets (`{ }`) on composite fields, on fragments, and on query and mutation operations, as the [September 2026 edition](https://spec.graphql.org/September2026/) of the GraphQL specification allows. In 16.7, `EnableEmptySelectionSets` defaulted to `false`, and such an operation failed validation. A field with an empty selection set resolves to an empty object, such as `{ "hero": {} }`, and an empty query or mutation returns `{ "data": {} }`. An empty subscription operation is still invalid.

Review custom code that assumes a composite field selects at least one field, such as validation rules or resolvers that inspect the selection set. To keep rejecting empty selection sets, for example while other tools that process the same documents reject them, set the obsolete option to `false`:

```csharp
builder
    .AddGraphQL()
    .ModifyOptions(o => o.EnableEmptySelectionSets = false);
```

## Fields added by type interceptors get the default resolver cost

A field that a type interceptor adds gets the [default resolver cost](../security/cost-analysis.md#how-cost-is-calculated) of `10` when it has no pure resolver, whatever the order in which the cost analyzer and the interceptor are registered. In 16.7, when the cost analyzer was registered first, which `AddGraphQLServer()` does, such a field had no `@cost` directive and was priced like a field without a resolver.

These fields now have a field cost of `10` per selection, where 16.7 charged `1` for a field that returns an object, interface, or union type, and `0` otherwise:

- `_entities`, which `AddApolloFederation()` adds to the query type.
- `query`, which `AddQueryFieldToMutationPayloads()` adds to mutation payload types.
- Fields with a resolver that an application's own `TypeInterceptor` adds.

An operation whose field cost was close to `MaxFieldCost` can now exceed it and be rejected with the error code `HC0047`. [Raise `MaxFieldCost`](../security/cost-analysis.md#adjust-maxfieldcost-and-maxtypecost) if such operations must still run. To keep a lower cost for a field that your own interceptor adds, give the field an explicit `@cost` directive, which the cost analyzer does not replace.

# Changes in patch releases

## 16.8.3

### Latitude and Longitude scalars use the invariant culture

The `Latitude` and `Longitude` scalars parse and format numbers with the invariant culture. Before 16.8.3, they used the server's culture, so a server with a decimal comma, such as `de-DE`, misread input and wrote output like `51° 30' 28,8" N`. Update clients that expect a decimal comma.

### Latitude and Longitude scalars read back what they write

The `Latitude` and `Longitude` scalars write every value in a form they accept as input, accept latitude `±90` and longitude `±180`, and read a lowercase `s` or `w` as a negative value. Before 16.8.3, values between `-1` and `0` and seconds that rounded up to `60` were written in forms the scalars rejected, the limits were rejected, and a lowercase `s` or `w` read as positive. Update clients that depend on the previous output.

### Reading a cached result does not notify promise cache observers

Reading a cached DataLoader result does not call `PromiseCacheObserver<TValue>.OnNext`, unless an entry that the observer added for that result was removed. `OnNext` is not called for `null` either. Before 16.8.3, it was called for each read and for `null`. Results added to the cache, published values, and results that were cached before the observer subscribed call it as before. Update custom observers that expect a call for each read or for `null`. Lookups declared with `[DataLoader(Lookups = [...])]` need no change.

### Promise cache observers receive a view of the cache

The `cache` argument of `PromiseCacheObserver<TValue>.OnNext` is an `IPromiseCache` that is not a `PromiseCache`. Before 16.8.3, it was the `PromiseCache` instance itself. Replace casts to `PromiseCache` with the members of `IPromiseCache`.
