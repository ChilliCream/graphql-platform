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
