---
title: Migrate Strawberry Shake from 14 to 15
description: "Upgrade Strawberry Shake from 14 to 15: the `Date` scalar runtime type changes from `DateTime` to `DateOnly`, plus other breaking changes to address."
---

This guide will walk you through the manual migration steps to update your Strawberry Shake GraphQL client to version 15.

# Breaking changes

Things that have been removed or had a change in behavior that may cause your code not to compile or lead to unexpected behavior at runtime if not addressed.

## Supported target frameworks

Support for .NET Standard 2.0, .NET Standard 2.1, .NET 6, and .NET 7 has been removed. Strawberry Shake 15 targets .NET 8 and .NET 9, so update every project that references a `StrawberryShake.*` package to `net8.0` or later.

## Runtime type changes

The runtime type for the `Date` scalar is now `DateOnly` instead of `DateTime`.
