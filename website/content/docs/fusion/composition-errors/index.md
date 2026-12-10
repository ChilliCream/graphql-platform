---
title: "Composition Errors"
description: "Every diagnostic that Fusion composition reports, with an example and the fix for each."
---

Composition reports each problem it finds in the source schemas as a diagnostic. A diagnostic has a message that names the affected type, field or source schema, and a stable code such as `INVALID_FIELD_SHARING`.

Every code has a page with an example that produces the diagnostic, the fix for the example, and links to the concept behind it.

| Code                                                    | Severity | Description                                                                |
| ------------------------------------------------------- | -------- | -------------------------------------------------------------------------- |
| [INVALID_FIELD_SHARING](./invalid-field-sharing.md)     | Error    | More than one source schema defines a field and not all mark it shareable. |
| [INVALID_SHAREABLE_USAGE](./invalid-shareable-usage.md) | Error    | A field of an interface type is marked as shareable.                       |
| [OVERRIDE_FROM_SELF](./override-from-self.md)           | Error    | An `@override` directive names its own source schema in `from`.            |
| [OVERRIDE_ON_INTERFACE](./override-on-interface.md)     | Error    | A field of an interface type is annotated with `@override`.                |
