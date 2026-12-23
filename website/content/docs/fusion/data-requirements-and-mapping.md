---
title: "Data Requirements"
description: "Declare cross-subgraph data dependencies in Fusion with the @require directive: required fields are validated at composition and fetched by the gateway."
---

In traditional distributed systems, dependencies between services hide beneath the surface. A service assumes another service provides certain fields, responds in a certain shape, or is available at a certain time. These assumptions are invisible: they live in code, not in contracts. You discover them when something breaks in production. A field gets renamed, a service changes its response format, or a new team removes data another team depended on without knowing.

Fusion makes these dependencies **declarative and validated at build time**. When a resolver in one subgraph needs data from another subgraph, it declares that dependency explicitly in the schema using the `@require` directive. The composition step validates that every declared dependency is satisfiable before any code reaches production: the required fields must exist, be reachable, and have compatible types. If a dependency cannot be satisfied, composition fails and tells you exactly what is missing and where.

This shifts cross-service data dependencies from hidden runtime failures to visible, validated build-time contracts.

This chapter covers the directives and attributes that make this work: `@require` for declaring data requirements, `@context` for providing values to the fields below a type, and `@provides` for declaring fields that a subgraph can resolve locally alongside an entity reference. You will learn the full range of patterns and the syntax behind each directive.

# Declaring Data Dependencies

Use `@require` on a resolver argument when that argument's value must come from fields owned by other subgraphs. Instead of calling another service yourself, you declare what data you need and the gateway fetches it for you.

Here is the simplest case: a resolver in the Shipping subgraph needs the product's `weight` to calculate a shipping estimate. The Products subgraph owns `weight`, not the Shipping subgraph. With `@require`, the Shipping subgraph declares this dependency directly in its schema:

**GraphQL schema**

```graphql
# Shipping subgraph
type Product {
  id: ID!
  shippingEstimate(zip: String!, weight: Float! @require(field: "weight")): Int!
}

type Query {
  productById(id: ID!): Product @lookup @internal
}
```

The `#!sdl @require(field: "weight")` directive on the `weight` argument tells the gateway: "Before calling this resolver, fetch `weight` from whichever subgraph can provide it and pass it in as the `weight` argument."

**C# resolver**

```csharp
[ObjectType<Product>]
public static partial class ProductNode
{
    public static int GetShippingEstimate(
        [Parent] Product product,
        string zip,
        [Require] float weight)
        => ShippingCalculator.Estimate(zip, weight);
}
```

The `[Require]` attribute maps to `#!sdl @require(field: "weight")` in the exported schema. Because the C# argument name `weight` matches the entity field name, the field path is inferred automatically.

When the names differ, provide the field path explicitly:

```csharp
public static int GetShippingEstimate(
    [Parent] Product product,
    string zip,
    [Require("weight")] float packageWeight)
    => ShippingCalculator.Estimate(zip, packageWeight);
```

**Public facing composite schema (what clients see)**

```graphql
type Product {
  shippingEstimate(zip: String!): Int!
}
```

The `weight` argument is gone. Clients pass only `zip`. The gateway handles the resolution of `weight` transparently.

## How the Gateway Resolves Requirements

When a resolver declares a data requirement with `@require`, three things happen during composition and execution:

1. **Composition** reads the `@require` directive and removes the annotated argument from the composite schema. Clients never see it.
2. **Query planning** detects the dependency. The gateway plans an additional fetch to retrieve the required fields from whichever subgraph can provide it.
3. **Execution** fetches the required data first, then passes it as a resolver argument when invoking the downstream subgraph.

The resolver receives the data as if it were a normal argument. It does not know or care where the data came from. Services are not coupled to each other. The contract is between a resolver and the data it needs, not between one service and another.

![The gateway fetches required data from the Products subgraph first, then passes it to the Shipping subgraph as resolved @require arguments](../../../public/images/fusion-docs/data-requirements-require-flow.png)

## Complex Requirements with Input Objects

When a resolver needs multiple fields, you can gather them into a single input object using FieldSelectionMap syntax. This is a clean approach as it puts all the requirements for a resolver into a single argument.

**GraphQL schema**

```graphql
# Shipping subgraph
type Product {
  id: ID!
  deliveryEstimate(
    zip: String!
    dimension: ProductDimensionInput!
      @require(
        field: """
        {
          weight,
          length: dimensions.length,
          width: dimensions.width,
          height: dimensions.height
        }
        """
      )
  ): Int!
}

input ProductDimensionInput {
  weight: Float!
  length: Float!
  width: Float!
  height: Float!
}
```

The FieldSelectionMap inside `@require` tells the gateway how to populate the `ProductDimensionInput` from fields on the `Product` entity:

- `weight` maps directly because the input field name matches the entity field name.
- `length: dimensions.length` maps the input field `length` from the nested entity path `dimensions.length`. The same applies to `width` and `height`.

The fields referenced in the map do not all have to come from the same subgraph. The gateway resolves each field from whichever subgraph owns it. Your resolver declares what data it needs, not which services to call.

Every field path of the map must contain at least one field that the requiring subgraph does not serve. A path may start at or pass through fields that the requiring subgraph serves. A field that the requiring subgraph declares `@external` does not count as served by it. In `length: dimensions.length`, the path is `dimensions.length`: the requiring subgraph may serve `dimensions` as long as another subgraph serves `length`.

**C# resolver**

```csharp
[ObjectType<Product>]
public static partial class ProductNode
{
    public static int GetDeliveryEstimate(
        [Parent] Product product,
        string zip,
        [Require(
            """
            {
              weight,
              length: dimensions.length,
              width: dimensions.width,
              height: dimensions.height
            }
            """)]
        ProductDimensionInput dimension)
        => ShippingCalculator.Estimate(zip, dimension);
}
```

```csharp
public sealed class ProductDimensionInput
{
    public float Weight { get; init; }
    public float Length { get; init; }
    public float Width { get; init; }
    public float Height { get; init; }
}
```

**Public facing composite schema (what clients see)**

```graphql
type Product {
  deliveryEstimate(zip: String!): Int!
}
```

The `dimension` requirement argument is hidden from clients. Clients see only `zip`; the gateway resolves the nested fields (`weight`, `length`, `width`, `height`) automatically.

## Multiple Scalar Requirements

You can annotate multiple arguments with `@require` on the same field. Each one declares an independent data dependency. So, while you can aggregate them into a single input object like explained above you also can spread them across arguments.

**GraphQL schema**

```graphql
# Inventory subgraph
type Product {
  id: ID!
  shippingEstimate(
    zip: String!
    weight: Float! @require(field: "weight")
    price: Float! @require(field: "price")
  ): Int!
}
```

**C# resolver**

```csharp
[ObjectType<Product>]
public static partial class ProductNode
{
    public static int GetShippingEstimate(
        [Parent] Product product,
        string zip,
        [Require] float weight,
        [Require] float price)
        => weight > 500 || price > 1000
            ? ExpressShipping.Calculate(weight)
            : StandardShipping.Calculate(weight);
}
```

## Nested Field Paths

`@require` can reach into nested objects using dot notation.

**GraphQL schema**

```graphql
type Product {
  id: ID!
  taxEstimate(
    countryCode: String! @require(field: "seller.address.countryCode")
    price: Float! @require(field: "price")
  ): Float!
}
```

The gateway traverses `seller.address.countryCode` on the entity and passes the resolved value as the `countryCode` argument.

## Constant Arguments in Field Selections

Fields referenced in a `@require` or `@is` field selection map may carry constant arguments to parameterize or disambiguate the selected field. This is useful when a field offers multiple representations via an argument, and the resolver always needs one specific form.

**GraphQL schema**

```graphql
# Shipping subgraph
type Product {
  shippingCost(size: Int! @require(field: "dimension(unit: METRIC)")): Float
  dimension(unit: Unit!): Int
}
```

Here the `@require` path selects `dimension` with the constant argument `unit: METRIC`. The gateway evaluates this selection against the Products subgraph and passes the resulting value to `shippingCost`.

Argument values in a field selection map must be constant literals (no variables). They must match the field's declared argument definitions, and all required arguments must be supplied. Violations surface as `IS_INVALID_FIELDS` for `@is` and `REQUIRE_INVALID_FIELDS` for `@require`. Note that `@provides` field selections must not include arguments at all; any argument usage there is reported as `PROVIDES_FIELDS_HAS_ARGUMENTS`.

## List Aggregation Paths

When an entity field is a list, you can use bracket notation to select a field from each element. The gateway collects the selected values into a flat list.

**GraphQL schema**

```graphql
type Product {
  id: ID!
  taxEstimate(
    countryCodes: [String!]! @require(field: "seller.addresses[countryCode]")
    price: Float! @require(field: "price")
  ): Float!
}
```

The path `seller.addresses[countryCode]` means: navigate to `seller.addresses` (a list), then select `countryCode` from each element. If the seller has three addresses with country codes `"US"`, `"DE"`, and `"US"`, the resolver receives `#!json ["US", "DE", "US"]` as the `countryCodes` argument.

# Reading Values from a Context

Use a context when a resolver needs a value from a type above it in the query, and not from the entity that the field belongs to. For example, the amount of a transaction is converted to the currency of the user whose transactions are queried.

A context has two parts:

1. **Create the context.** Annotate the type that has the value with `@context` and give the context a name.
2. **Read from the context.** Use a path that starts with `$` and the context name in `@require`.

## Creating a Context

**GraphQL schema**

```graphql
type User @key(fields: "id") @context(name: "userContext") {
  id: ID!
  userCurrency: Currency!
  transactions: [Transaction!]!
}

type Currency {
  isoCode: String!
}
```

Every `User` in a query now provides `userContext` to the fields below it. The name starts with an ASCII letter and contains only ASCII letters and digits.

**C# type**

```csharp
[Context("userContext")]
public sealed class User
{
    public required string Id { get; init; }

    public required Currency UserCurrency { get; init; }

    public required List<Transaction> Transactions { get; init; }
}
```

With a type descriptor, call `Context`:

```csharp
public sealed class UserType : ObjectType<User>
{
    protected override void Configure(IObjectTypeDescriptor<User> descriptor)
    {
        descriptor.Context("userContext");
    }
}
```

You can also put `@context` on an interface or a union. Every object type that implements the interface or belongs to the union then provides the context. A type can provide more than one context.

## Reading from the Context

**GraphQL schema**

```graphql
type Transaction @key(fields: "id") {
  id: ID!
  amount(
    currency: String! @require(field: "$userContext.userCurrency.isoCode")
  ): Int!
}

type Query {
  me: User
  transactionById(id: ID!): Transaction @lookup @internal
}
```

**C# resolver**

```csharp
[ObjectType<Transaction>]
public static partial class TransactionNode
{
    public static int GetAmount(
        [Parent] Transaction transaction,
        [Require("$userContext.userCurrency.isoCode")] string currency)
        => CurrencyConverter.Convert(transaction.Amount, currency);
}
```

**Client query**

```graphql
query {
  me {
    transactions {
      amount
    }
  }
}
```

The gateway reads `userCurrency.isoCode` from the `User` that `me` returns and passes it as the `currency` argument. Clients do not see the argument.

- The type that provides the context and the field that reads it must be declared in the same source schema. The fields on the path can be served by any source schema.
- If several values above the field provide the same context, the nearest one is used.
- Every query path to the field must pass through a value that provides the context, unless another source schema can resolve the field without it. Otherwise composition fails with `UNSATISFIABLE_QUERY_PATH`. This is why the `transactionById` lookup is `@internal`.

For typed paths, alternatives and paths inside selections, see [When to Use Which Syntax](#when-to-use-which-syntax). For all rules, see [`@context`](./directives-reference.md#context).

# Declaring Contextually Available Fields

Use `@provides` on a field that returns an entity to tell the gateway that certain subfields of that entity are available when resolved through this specific field. The subgraph does not own those fields globally, but it can provide them in this context.

## When Contextual Availability Helps

Consider a Reviews subgraph where the `author` field returns a `User` entity. The `User` type and its `username` field are owned by the Accounts subgraph. Normally the gateway would need to call the Accounts subgraph to fetch `username`. But the Reviews subgraph already has the author's username available when resolving `Review.author`. By annotating the `author` field with `#!sdl @provides(fields: "username")`, the subgraph tells the gateway: "When you resolve `author` through the `Review` entity on my subgraph, I can also give you `username`."

This is different from `@shareable`, which declares that a subgraph can always resolve a field. `@provides` is conditional: the data is only available when coming through a specific field path.

**GraphQL schema**

```graphql
# Reviews subgraph
type Review {
  id: ID!
  body: String!
  author: User @provides(fields: "username")
}

type User {
  id: ID!
  username: String! @external
}

type Query {
  reviewById(id: ID!): Review @lookup
}
```

The `#!sdl @provides(fields: "username")` on `author` tells the gateway that when it resolves `author` from the Reviews subgraph, it can also get `username` without a separate call to the Accounts subgraph.

The `@external` on `username` declares that this field is owned by another subgraph (Accounts), but the Reviews subgraph can provide it in the context of `Review.author`.

**C# resolver**

```csharp
[ObjectType<Review>]
public static partial class ReviewNode
{
    [Provides("username")]
    public static User GetAuthor(
        [Parent(requires: nameof(Review.AuthorId))] Review review)
        => new User(review.AuthorId, review.AuthorUsername);
}
```

## Providing Multiple and Nested Fields

`@provides` accepts a field selection set, so you can declare multiple fields or nested fields:

```graphql
type Review {
  product: Product @provides(fields: "name price")
}
```

```graphql
type Review {
  product: Product @provides(fields: "sku variation { size color }")
}
```

## When to Provide Fields Contextually

Use `@provides` when:

- Your subgraph stores denormalized data from another subgraph (e.g., a cached username)
- Avoiding the extra round-trip measurably improves performance
- The locally stored data is kept in sync with the owning subgraph

Do not use `@provides` as a substitute for proper entity ownership. If your subgraph is the authoritative source for a field, that field should be defined as a regular field, not as `@external` with `@provides`. Similarly, if your subgraph can resolve a field on every path, use `@shareable` instead of marking it `@external` and adding `@provides` to each field that returns the entity.

# FieldSelectionMap Syntax Reference

`@require` uses the FieldSelectionMap scalar for its `field` argument. This is a mini-language for describing how to map entity fields, or the fields of a type that provides a context, to argument shapes.

| Syntax           | Example                                | Meaning                                                          |
| ---------------- | -------------------------------------- | ---------------------------------------------------------------- |
| Simple path      | `"weight"`                             | Maps the `weight` field directly                                 |
| Nested path      | `"dimensions.weight"`                  | Traverses into `dimensions`, then selects `weight`               |
| Object selection | `"{ weight, height }"`                 | Selects multiple fields into an object shape                     |
| Mapped selection | `"{ w: dimensions.weight }"`           | Renames: maps entity's `dimensions.weight` to argument field `w` |
| Mixed selection  | `"{ weight, len: dimensions.length }"` | Combines direct and renamed mappings                             |
| List aggregation | `"addresses[countryCode]"`             | Selects `countryCode` from each element in the `addresses` list  |
| List projection  | `"dimensions[{ weight, height }]"`     | Selects multiple fields from each list element into an object    |
| Context path     | `"$userContext.userCurrency.isoCode"`  | Reads a path from the nearest value that provides the context    |
| Typed context    | `"$account<User>.locale"`              | Reads a path from the context value when it is a `User`          |

## When to Use Which Syntax

**Simple path.** Use when `@require` maps one argument to one field.

```graphql
weight: Float! @require(field: "weight")
```

**Object selection.** Use when mapping multiple entity fields into a single input object argument.

```graphql
dimension: ProductDimensionInput! @require(field: "{ weight, length, width, height }")
```

**Mapped selection.** Use when the input field names differ from the entity field names, or when you need to reach into nested fields.

```graphql
dimension: ProductDimensionInput! @require(field: "{ w: weight, l: dimensions.length }")
```

**List aggregation.** Use when you need to collect a single field from each element of a list.

```graphql
countryCodes: [String!]! @require(field: "seller.addresses[countryCode]")
```

**List projection.** Use when you need multiple fields from each element but want to drop the rest.

```graphql
dims: [ProductDimensionInput!]! @require(field: "dimensions[{ weight, height }]")
```

**Context path.** Use when the value comes from a type above the field that declares it with [`@context`](#reading-values-from-a-context). A context path starts with `$` and the context name, followed by a path of fields on the type that provides the context.

```graphql
currency: String! @require(field: "$userContext.userCurrency.isoCode")
```

If several types provide the same context, a path without a type condition must be valid on every one of them. Add a type condition in angle brackets to read the path from one type only: `$name<Type>.path`. The type must be an object type that provides the context, directly or through an interface or union that declares it.

**Choice of typed alternatives.** Use when different types provide the same context and expose the value under different fields. Separate the alternatives with `|`.

```graphql
locale: String!
  @require(field: "$account<User>.locale | $account<Organization>.defaultLocale")
```

**No alternative for a type.** The alternatives do not have to cover every type that provides the context. What happens on a query path where no alternative matches depends on the argument:

- A nullable argument receives `null`, and the field is resolved. Use this when the resolver has a default.
- A non-null argument makes composition fail with `UNSATISFIABLE_QUERY_PATH` for that query path.

```graphql
# Below an Organization the resolver receives locale: null.
greeting(locale: String @require(field: "$account<User>.locale")): String!
```

**Mixed selection with a context path.** Use when one input object combines a value from the context with a value from the entity. Context paths and normal paths can appear side by side in an object selection.

```graphql
conversion: ConversionInput!
  @require(field: "{ currency: $userContext.userCurrency.isoCode, rate: exchange.rate }")
```

A normal path in the same map starts at the entity that the field is selected on, while a context path starts at the value that provides the context.

**Context path inside a selection.** Use when each entry of a list, or a nested input object, needs a value from the context. A context path can appear inside the object or list selection of another path. It still starts at the value that provides the context.

```graphql
lines: [LineInput!]!
  @require(field: "items[{ weight: weight, currency: $tenant.currency }]")
```

The gateway builds one `LineInput` for each item. `weight` is read from the item and `currency` from the tenant.

A selection can read from contexts only. The path in front of it still decides the shape of the value: a `null` value gives `null`, and a list gives one entry for each element.

```graphql
lines: [CurrencyInput!]! @require(field: "items[{ currency: $tenant.currency }]")
```

> For the full FieldSelectionMap grammar, see the [GraphQL Federation specification](https://graphql.github.io/graphql-federation-spec/draft/#sec-Appendix-A-Specification-of-FieldSelectionMap-Scalar).

# Troubleshooting

## `REQUIRE_INVALID_FIELDS`: Referenced field does not exist

```text
Error: The @require directive on argument "weight" references field "weight"
which does not exist on type "Product".
```

The field path in `@require(field: "...")` points to a field that does not exist on the entity type after composition. Check that the field name matches exactly (GraphQL field names, not C# property names) and that the owning subgraph is included in composition.

## `REQUIRE_INVALID_FIELDS`: Required path served by the requiring schema

```text
The @require directive on argument 'Product.shippingEstimate(weight:)' in schema 'Shipping' specifies an invalid field selection against the composed schema.
- The required path 'Product.dimensions.weight' selects only fields that the requiring source schema 'Shipping' serves.
```

The requiring subgraph serves every field on a path of the `@require` map, so the requirement would ask the requiring subgraph for its own data. The path is the declaring type followed by the selected field names. Declare a field of the path `@external` in the requiring subgraph and let another subgraph serve it, or move the requiring field to a subgraph that does not serve the whole path.

```graphql
# Shipping subgraph
type Product {
  id: ID!
  dimensions: ProductDimensions
  shippingEstimate(
    zip: String!
    weight: Float! @require(field: "dimensions.weight")
  ): Int!
}

type ProductDimensions {
  weight: Float! @external
}
```

## `UNSATISFIABLE_QUERY_PATH`: No alternative for the context type

Composition reports this when a non-null argument reads from a context with typed alternatives, and a query path reaches the field below a type that none of them matches. Add an alternative for that type, or make the argument nullable so that the resolver receives `null` there.

## `PROVIDES_INVALID_FIELDS`: Invalid field selection in `@provides`

The `@provides(fields: "...")` selection references one or more fields that do not exist on the returned entity type. Verify each field path (including nested fields) against the GraphQL schema.

## `PROVIDES_FIELDS_MISSING_EXTERNAL`: Provided field must be marked `@external`

A field referenced by `@provides(fields: "...")` must be declared as `@external` in the same subgraph. Mark the provided field (and nested fields, when applicable) as `@external`, or remove it from `@provides` if this subgraph owns it globally.

## `EXTERNAL_UNUSED`: External field is not referenced

Every `@external` field must be referenced by a `@provides` directive. Remove unused `@external` declarations or add the corresponding `@provides` selection.

## Required argument still visible in composite schema

If a `@require` argument appears in the composite schema when it should not, check that:

- The `@require` directive is on the argument, not on the field
- The `field` value is a valid FieldSelectionMap (invalid syntax triggers a `REQUIRE_INVALID_SYNTAX` composition error)

# Next Steps

- **Need entity identity and lookup patterns?** See [Entities and Lookups](./entities-and-lookups.md) for the full guide to keys, public vs. internal lookups, and composite keys.
- **Need field ownership contracts?** See [Field Ownership](./field-ownership-and-sharing.md).
- **Need the directive and attribute quick reference?** See the [Attribute and Directive Reference](./directives-reference.md).
