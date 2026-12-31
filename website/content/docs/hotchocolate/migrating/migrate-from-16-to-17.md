---
title: Migrate Hot Chocolate from 16 to 17
metaTitle: "Hot Chocolate 17 Migration Guide"
description: "Migration guide for upgrading Hot Chocolate from version 16 to 17."
---

Apply the [changes in the 16.8 patch releases](./migrate-from-16-7-to-16-8.md#changes-in-patch-releases) first, if the application does not run the latest 16.8 patch yet.

Update every `HotChocolate.*` package in the application to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. Hot Chocolate 17 targets .NET 10 and .NET 11, so update every project that references a `HotChocolate.*` package to `net10.0` or later.

The project templates in `HotChocolate.Templates` no longer offer `net8.0` and `net9.0` as target frameworks.

## CookieCrumble framework constants removed

The `TestEnvironment.NET8_0` and `TestEnvironment.NET9_0` constants have been removed from CookieCrumble. Remove them from the groups you pass to `TestEnvironment.Postfix`, and delete the snapshot files whose names end with `_NET8_0` or `_NET9_0`.

## DataLoader cache pool removed

`PromiseCachePool` and the `PromiseCacheOwner` constructor that takes an `ObjectPool<PromiseCache>` have been removed. `PromiseCacheOwner` now creates its cache itself, and has a constructor that takes the size of the cache:

```csharp
// Before
using var owner = new PromiseCacheOwner(PromiseCachePool.Create(cacheSize: 500));

// After
using var owner = new PromiseCacheOwner(cacheSize: 500);
```

An `ObjectPool<PromiseCache>` that the application registers is no longer used. To change the size of the DataLoader caches, register the owner:

```csharp
builder.Services.AddScoped(
    sp => new PromiseCacheOwner(
        cacheSize: 500,
        sp.GetService<IPromiseCacheInterceptor>()));
```

Without a size, the cache holds up to 100,000 entries. Before, the constructor without a pool created a cache with up to 2,560 entries. The size of the registered caches is the same.

`AddDataLoader` no longer registers an `ObjectPoolProvider`. Register one if the application resolves it and does not use ASP.NET Core or `AddGraphQL`.
