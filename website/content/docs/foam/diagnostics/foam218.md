---
title: "FOAM218"
metaTitle: "FOAM218: Composition nesting limit - Foam"
description: "Composition nesting limit: what this Foam build error means and how to fix it."
---

**Composition nesting limit.** This is a build error.

# What you saw

```text wrap
'Job' exceeds the composition nesting limit. The generator reaches depth '128' at 'Flow.Ok(Start)'. Extract this subchain into a named '[Step]' composition and call it at this site. See https://chillicream.com/docs/foam/diagnostics/foam218 or docs/diagnostics/foam218.md in the Foam package.
```

# Why it fires

Foam stops reading a composition expression when it reaches depth 128. This is the depth the generator walks, not the total number of steps or how far the plan gets at runtime. Beyond that limit, Foam cannot build and check the complete plan.

# How to fix it

## One composition expression nests too deeply

A long fluent chain can hit the limit because each call wraps the preceding expression. Nested branches can hit it too, once for each expression the generator reaches at the limit.

This example builds C# test source with 128 `Map` calls so you can reproduce the error without writing them out by hand.

```csharp
using System;
using System.Linq;
using Foam.Testing.Compilation;

var maps = string.Concat(Enumerable.Repeat(".Map(value => value + 1)", 128));
var source = $$"""
    using Foam;

    [Step]
    public sealed partial record Job(int Start)
    {
        private IStep<int> Execute() => Flow.Ok(Start){{maps}};
    }
    """;

var issue = FoamCompilation.Verify(source).Diagnostics.Single();
if (issue.Id != "FOAM218" || source.Substring(issue.Location.SourceSpan.Start,
    issue.Location.SourceSpan.Length) != "Flow.Ok(Start)")
{
    throw new InvalidOperationException($"Unexpected diagnostic: {issue}");
}
```

Move the last half of the chain to a named `[Step]` composition. Call it with `Then` and pass in the result of the first half. This keeps all 128 `Map` calls in order, but Foam reads each composition separately.

```csharp
using System.Linq;
using Foam.Testing.Compilation;

var maps = string.Concat(Enumerable.Repeat(".Map(value => value + 1)", 64));
var source = $$"""
    using Foam;
    using static Steps;

    [Step]
    public sealed partial record FinishJob(int Value)
    {
        private IStep<int> Execute() => Flow.Ok(Value){{maps}};
    }

    [Step]
    public sealed partial record Job(int Start)
    {
        private IStep<int> Execute()
            => Flow.Ok(Start){{maps}}
                .Then(value => FinishJob(value));
    }
    """;

FoamCompilation.Verify(source).ShouldHaveNoFoamDiagnostics();
```

# Related

- [FOAM201: Unrecognized plan construct](./foam201.md): the generator cannot lift the form of an expression, rather than reaching a depth limit.
- [FOAM212: Helper returning a step](./foam212.md): an ordinary method that returns a step does not declare a composition plan.
- [Compose steps](../composition/then-do-map.md#do): build a fluent chain and pass each result to the next operation.
