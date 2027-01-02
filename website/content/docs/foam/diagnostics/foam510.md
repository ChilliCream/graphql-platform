---
title: "FOAM510"
metaTitle: "FOAM510: Unsupported Using callback - Foam"
description: "Unsupported Using callback: what this Foam build error means and how to fix it."
---

**Unsupported Using callback.** This is a build error.

# What you saw

```text wrap
'App.Job' cannot compose the 'body' callback for Using. Found 'Measure'. Use a single-parameter expression lambda that calls a declared step. See https://chillicream.com/docs/foam/diagnostics/foam510 or docs/diagnostics/foam510.md in the Foam package.
```

# Why it fires

`Flow.Using` takes a `body` callback and, when supplied, a `release` callback. In a composition, each must be an inline lambda with one resource parameter and a single expression that Foam can turn into part of the plan. Without that expression, Foam cannot see which work to run with the acquired resource.

# How to fix it

Use the slot named in the message. If both callbacks have unsupported shapes, Foam reports FOAM510 for `body` first; fix it to see the report for `release`. If the callback is a private `Result<T>` method of the operation, pass a lambda that calls it, such as `stream => Measure(stream)`.

Both callbacks take exactly one parameter, even if you name it `_` because you do not use it. A lambda with zero or two parameters can also produce C# error `CS1593`. Passing a delegate field or casting a lambda to a delegate can also report [FOAM212](./foam212.md) on the same `Using` call.

## The `body` callback

The two-argument overload disposes the `MemoryStream` automatically. Each repair passes the acquired stream to a declared step.

### Body passed as a method group

```csharp
using System.IO;
using Foam;
using static App.StreamsExtensions;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute() => Flow.Using<MemoryStream, long>(Flow.Ok(new MemoryStream()), Measure);
}
```

Call the factory from inside the lambda.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using<MemoryStream, long>(Flow.Ok(new MemoryStream()), stream => Streams.Measure(stream));
}
```

### Body written as a block lambda

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using<MemoryStream, long>(
            Flow.Ok(new MemoryStream()),
            stream =>
            {
                return Streams.Measure(stream);
            });
}
```

Return the step directly as an expression. If the block does work before returning, put that work in the leaf.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using<MemoryStream, long>(Flow.Ok(new MemoryStream()), stream => Streams.Measure(stream));
}
```

### Body stored in a delegate

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Open
    {
        private Result<MemoryStream> Execute() => Flow.Ok(new MemoryStream());
    }
}

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private static readonly System.Func<MemoryStream, IStep<long>> s_measure = stream => Streams.Measure(stream);

    private IStep<long> Execute() => Flow.Using<MemoryStream, long>(Streams.Open(), s_measure);
}
```

Put the lambda directly in the `body` argument instead of passing the field.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Open
    {
        private Result<MemoryStream> Execute() => Flow.Ok(new MemoryStream());
    }
}

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute() => Flow.Using<MemoryStream, long>(Streams.Open(), stream => Streams.Measure(stream));
}
```

### Body written as an anonymous method

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using<MemoryStream, long>(
            Flow.Ok(new MemoryStream()),
            delegate(MemoryStream stream)
            {
                return Streams.Measure(stream);
            });
}
```

Replace the `delegate` block with an expression lambda.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Measure(MemoryStream Stream)
    {
        private Result<long> Execute() => Flow.Ok(Stream.Length);
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using<MemoryStream, long>(Flow.Ok(new MemoryStream()), stream => Streams.Measure(stream));
}
```

## The `release` callback

The three-argument overload runs the release step instead of automatic disposal. Keep the cleanup in that step, and pass the acquired stream to it from the lambda.

### Release passed as a method group

```csharp
using System.IO;
using Foam;
using static App.StreamsExtensions;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(Flow.Ok(new MemoryStream()),
            stream => Flow.Ok(stream.Length), Close);
}
```

Call the release factory from inside the lambda.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(Flow.Ok(new MemoryStream()), stream => Flow.Ok(stream.Length), stream => Streams.Close(stream));
}
```

### Release written as a block lambda

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(
            Flow.Ok(new MemoryStream()),
            stream => Flow.Ok(stream.Length),
            stream =>
            {
                return Streams.Close(stream);
            });
}
```

Make the factory call the lambda's expression. Put cleanup statements in the release leaf.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(Flow.Ok(new MemoryStream()), stream => Flow.Ok(stream.Length), stream => Streams.Close(stream));
}
```

### Release stored in a delegate

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Open
    {
        private Result<MemoryStream> Execute() => Flow.Ok(new MemoryStream());
    }
}

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private static readonly System.Func<MemoryStream, IStep<Unit>> s_close = stream => Streams.Close(stream);

    private IStep<long> Execute() => Flow.Using(Streams.Open(), stream => Flow.Ok(stream.Length), s_close);
}
```

Put the lambda directly in the `release` argument instead of passing the field.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Open
    {
        private Result<MemoryStream> Execute() => Flow.Ok(new MemoryStream());
    }
}

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute() => Flow.Using(Streams.Open(), stream => Flow.Ok(stream.Length), stream => Streams.Close(stream));
}
```

### Release written as an anonymous method

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(
            Flow.Ok(new MemoryStream()),
            stream => Flow.Ok(stream.Length),
            delegate(MemoryStream stream)
            {
                return Streams.Close(stream);
            });
}
```

Replace the `delegate` block with an expression lambda.

```csharp
using System.IO;
using Foam;

namespace App;

public static partial class Streams
{
    [Step]
    public sealed partial record Close(MemoryStream Stream)
    {
        private Result<Unit> Execute()
        {
            Stream.Dispose();
            return Flow.Ok();
        }
    }
}

[Step]
public sealed partial record Job
{
    private IStep<long> Execute()
        => Flow.Using(Flow.Ok(new MemoryStream()), stream => Flow.Ok(stream.Length), stream => Streams.Close(stream));
}
```

# Related

- [FOAM504: Missing resource release](./foam504.md): the resource needs an explicit release step.
- [FOAM509: Unknown provided resource type](./foam509.md) and [FOAM511: Unsupported cancellation handler](./foam511.md): other scope expressions Foam cannot turn into a plan.
- [FOAM508: Omitted wrapper child](./foam508.md): the wrapper call does not supply the step it runs.
- [Commit after success and release on exit](../resources/index.md#using).
