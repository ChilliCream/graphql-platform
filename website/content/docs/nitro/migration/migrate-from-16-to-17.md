---
title: Migrate Nitro from 16 to 17
description: "Migration guide for upgrading the Nitro packages and the Nitro CLI from version 16 to 17."
---

Update every `ChilliCream.Nitro.*` package in the application, and the Nitro CLI, to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. The `ChilliCream.Nitro.*` packages target .NET 10 and .NET 11, so update every project that references one of them to `net10.0` or later.

## The Nitro CLI .NET tool requires .NET 10

The `ChilliCream.Nitro.CommandLine` .NET tool runs on .NET 10 or later. Install a .NET 10 or later SDK on every machine and CI agent that installs the CLI as a .NET tool, see [Installation](../cli/installation.md).
