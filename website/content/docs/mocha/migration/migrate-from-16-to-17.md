---
title: Migrate Mocha from 16 to 17
description: "Migration guide for upgrading Mocha from version 16 to 17."
---

Update every `Mocha.*` package in the application to version 17 before applying these changes.

# Breaking changes

## Supported target frameworks

Support for .NET 8 and .NET 9 has been removed. Mocha 17 targets .NET 10 and .NET 11, so update every project that references a `Mocha.*` package to `net10.0` or later.

An application that ran on .NET 8 now gets the Entity Framework Core outbox behavior that applications on .NET 9 already had:

- A commit made directly through an externally owned database transaction, and the commit of a transaction enlisted with `Database.EnlistTransaction`, wake the outbox processor at once, like every other save or commit through Entity Framework Core that writes an outbox message. On .NET 8, the outbox processor found those messages the next time it checked the database.
- A handler that runs under `UseTransaction()` sends the messages it wrote as soon as its transaction has committed, before the handled message is acknowledged, see [Reliability](../reliability.md). The outbox processor sends them only when that send fails. On .NET 8, the outbox processor sent them.
- `dbContext.Outbox(bus)` returns the context's `DbContextOutbox`. On .NET 8, it threw a `NotSupportedException`.

## IRuntimeInfo.IsAotCompiled is a bool

`IsAotCompiled` on `IRuntimeInfo` and `RuntimeInfo` is a `bool` instead of a `bool?`. It holds the value configured with `IRuntimeInfoDescriptor.IsAotCompiled`, or `!RuntimeFeature.IsDynamicCodeSupported` when none is configured. Remove `HasValue`, `Value`, and `??` from code that reads the property, and declare it as `bool` in your own `IRuntimeInfo` implementations. `RuntimeInfoConfiguration.IsAotCompiled` remains a `bool?`, where `null` means that the factory detects the value.
