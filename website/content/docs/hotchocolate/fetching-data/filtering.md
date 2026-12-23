---
title: Filtering
metaTitle: "GraphQL Filtering in Hot Chocolate"
description: "Generate filter input types from .NET models with the [UseFiltering] attribute in Hot Chocolate, translating client filters into native database queries."
---

Hot Chocolate generates filter input types from your .NET models and translates client-supplied filter arguments into native database queries. The default implementation builds expression trees that apply to `IQueryable`, but you can customize filters for other data sources.

Given a model like `User` with a `Name` property, Hot Chocolate generates a `UserFilterInput` with string operations such as `eq`, `contains`, `startsWith`, and more. Clients use the `where` argument to filter results.

# Getting Started

Filtering is part of the `HotChocolate.Data` package.

<PackageInstallation packageName="HotChocolate.Data" />

Register filtering on the schema:

```csharp
builder
    .AddGraphQL()
    .AddFiltering();
```

Apply the `[UseFiltering]` attribute to a resolver that returns `IQueryable<T>` or `IEnumerable<T>`:

<ExampleTabs>
<Implementation>

```csharp
[QueryType]
public static partial class UserQueries
{
    [UseFiltering]
    public static IQueryable<User> GetUsers(CatalogContext db)
        => db.Users;
}
```

</Implementation>
<Code>

```csharp
public class UserQueries
{
    public IQueryable<User> GetUsers(CatalogContext db)
        => db.Users;
}

public class UserQueriesType : ObjectType<UserQueries>
{
    protected override void Configure(IObjectTypeDescriptor<UserQueries> descriptor)
    {
        descriptor
            .Field(f => f.GetUsers(default!))
            .Type<ListType<NonNullType<UserType>>>()
            .UseFiltering();
    }
}
```

</Code>
</ExampleTabs>

Clients can now filter users:

```graphql
query {
  users(where: { name: { contains: "Alice" } }) {
    name
    email
  }
}
```

> [!WARNING]
> **Middleware order matters.** When combining multiple middleware, apply them in this order: `UsePaging` > `UseProjection` > `UseFiltering` > `UseSorting`.

# Filter Types

Hot Chocolate generates filter operations based on the .NET type of each property.

## String Filters

Operations: `eq`, `neq`, `contains`, `ncontains`, `in`, `nin`, `startsWith`, `nstartsWith`, `endsWith`, `nendsWith`.

## Boolean Filters

Operations: `eq`, `neq`.

## Comparable Filters

For numeric types (`int`, `long`, `float`, `double`, `decimal`), `Guid`, `DateTime`, `DateTimeOffset`, and `TimeSpan`.

Operations: `eq`, `neq`, `in`, `nin`, `gt`, `ngt`, `gte`, `ngte`, `lt`, `nlt`, `lte`, `nlte`.

## Enum Filters

Operations: `eq`, `neq`, `in`, `nin`.

## Object Filters

Filters are generated for nested objects, supporting filtering across database relationships:

```csharp
public class User
{
    public string Name { get; set; }
    public Address Address { get; set; }
}

public class Address
{
    public string City { get; set; }
}
```

```graphql
query {
  users(where: { address: { city: { eq: "Berlin" } } }) {
    name
  }
}
```

## List Filters

For collection properties, Hot Chocolate generates `all`, `none`, `some`, and `any` operations:

```graphql
query {
  users(where: { orders: { some: { total: { gt: 100 } } } }) {
    name
  }
}
```

# Combining Filters with "and" / "or"

Every filter input type includes `and` and `or` fields for composing multiple conditions:

```graphql
query {
  users(
    where: {
      or: [{ name: { contains: "Alice" } }, { name: { contains: "Bob" } }]
    }
  ) {
    name
  }
}
```

The `or` field must be used at the top level of the filter. Placing it inside a field operation results in `and` semantics instead.

## Removing "and" / "or"

Disable these combinators in a custom filter type:

```csharp
public class UserFilterType : FilterInputType<User>
{
    protected override void Configure(IFilterInputTypeDescriptor<User> descriptor)
    {
        descriptor.AllowAnd(false).AllowOr(false);
    }
}
```

# Custom Filter Types

Customize which fields are filterable and which operations are available by extending `FilterInputType<T>`:

```csharp
public class UserFilterType : FilterInputType<User>
{
    protected override void Configure(IFilterInputTypeDescriptor<User> descriptor)
    {
        descriptor.BindFieldsExplicitly();
        descriptor.Field(f => f.Name);
        descriptor.Field(f => f.Email).Type<CustomStringOperationFilterInputType>();
    }
}
```

Restrict operations on a field by defining a custom operation type:

```csharp
public class CustomStringOperationFilterInputType : StringOperationFilterInputType
{
    protected override void Configure(IFilterInputTypeDescriptor descriptor)
    {
        descriptor.Operation(DefaultFilterOperations.Equals).Type<StringType>();
        descriptor.Operation(DefaultFilterOperations.Contains).Type<StringType>();
    }
}
```

Apply the custom filter type:

<ExampleTabs>
<Implementation>

```csharp
[QueryType]
public static partial class UserQueries
{
    [UseFiltering(typeof(UserFilterType))]
    public static IQueryable<User> GetUsers(CatalogContext db)
        => db.Users;
}
```

</Implementation>
<Code>

```csharp
public class UserQueriesType : ObjectType<UserQueries>
{
    protected override void Configure(IObjectTypeDescriptor<UserQueries> descriptor)
    {
        descriptor
            .Field(f => f.GetUsers(default!))
            .UseFiltering<UserFilterType>();
    }
}
```

</Code>
</ExampleTabs>

# Filter Conventions

Filter conventions let you change filtering behavior globally across your schema.

## Setting Up a Convention

Extend `FilterConvention` and override `Configure`, or use `FilterConventionExtension` to build on top of the defaults:

```csharp
public class CustomFilterConvention : FilterConvention
{
    protected override void Configure(IFilterConventionDescriptor descriptor)
    {
        descriptor.AddDefaults();
        descriptor.ArgumentName("filter");
    }
}
```

```csharp
builder
    .AddGraphQL()
    .AddConvention<IFilterConvention, CustomFilterConvention>();
```

## Binding Filter Types Globally

Bind custom filter types to .NET types through the convention:

```csharp
public class CustomFilterConvention : FilterConvention
{
    protected override void Configure(IFilterConventionDescriptor descriptor)
    {
        descriptor.AddDefaults();
        descriptor.BindRuntimeType<User, UserFilterType>();
    }
}
```

## Custom Scalar Filters

When you use custom scalars (including those from `HotChocolate.Types.Scalars`), you must create and bind a filter type for each scalar:

```csharp
public class EmailAddressOperationFilterInputType : FilterInputType
{
    protected override void Configure(IFilterInputTypeDescriptor descriptor)
    {
        descriptor.Operation(DefaultFilterOperations.Equals).Type<EmailAddressType>();
        descriptor.Operation(DefaultFilterOperations.NotEquals).Type<EmailAddressType>();
        descriptor.Operation(DefaultFilterOperations.Contains).Type<EmailAddressType>();
    }
}
```

```csharp
builder
    .AddGraphQL()
    .AddFiltering(x => x
        .AddDefaults()
        .BindRuntimeType<string, EmailAddressOperationFilterInputType>());
```

# Filter Limits

The filter convention limits how many operations a filter argument holds and how deep it nests list operations. A field whose filter argument exceeds a limit returns an error, and its value is `null`.

| Limit                           | Default | Error code |
| ------------------------------- | ------- | ---------- |
| Operations in a filter argument | 64      | `HC0117`   |
| Depth of nested list operations | 3       | `HC0147`   |

Every operation, such as `eq`, `contains`, or `some`, counts toward the operation limit. Fields such as `orders` do not count, and neither do `and` and `or`.

The list operations `some`, `all`, and `none` each add a level of depth when they hold a nested filter. This filter nests them 3 levels deep:

```graphql
query {
  users(
    where: {
      orders: { some: { items: { some: { tags: { some: { eq: "gift" } } } } } }
    }
  ) {
    name
  }
}
```

A filter that nests them 4 levels deep gets this error:

```json
{
  "message": "The filter argument nests list operations 4 levels deep, which exceeds the maximum allowed depth of 3.",
  "path": ["users"],
  "extensions": {
    "code": "HC0147",
    "listOperationDepth": 4,
    "maxAllowedListOperationDepth": 3
  }
}
```

`AddDefaults()` sets both limits. Change them after it, or set one to `null` to remove it:

```csharp
builder
    .AddGraphQL()
    .AddFiltering(x => x
        .AddDefaults()
        .MaxAllowedFilterOperations(128)
        .MaxAllowedListOperationDepth(5));
```

A convention that does not call `AddDefaults()` has neither limit.

# Next Steps

- **Need to sort results?** See [Sorting](./sorting.md).
- **Need to page through results?** See [Pagination](./pagination.md).
- **Need to optimize database queries?** See [Projections](./projections.md).
- **Need to protect against expensive filter queries?** See [Cost Analysis](../security/cost-analysis.md).
