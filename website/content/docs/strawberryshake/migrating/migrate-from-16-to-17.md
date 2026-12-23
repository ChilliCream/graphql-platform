---
title: Migrate Strawberry Shake from 16 to 17
description: "Migration guide for upgrading Strawberry Shake from version 16 to 17."
---

Update every `StrawberryShake.*` package in the application to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. Strawberry Shake 17 targets .NET 10 and .NET 11, so update every project that references a `StrawberryShake.*` package to `net10.0` or later.
