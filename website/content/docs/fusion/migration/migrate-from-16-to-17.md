---
title: Migrate Hot Chocolate Fusion from 16 to 17
description: "Migration guide for upgrading Hot Chocolate Fusion from version 16 to 17."
---

Apply the [changes in the 16.8 patch releases](./migrate-from-16-7-to-16-8.md#changes-in-patch-releases) first, if the application does not run the latest 16.8 patch yet.

Update every Hot Chocolate Fusion package in the application to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. Hot Chocolate Fusion 17 targets .NET 10 and .NET 11, so update the gateway and every source schema project that references a Hot Chocolate Fusion package to `net10.0` or later.
