---
title: "FOAM504"
metaTitle: "FOAM504: Missing resource release - Foam"
description: "Missing resource release: what this Foam build error means and how to fix it."
---

**Missing resource release.** This is a build error.

# What you saw

```text wrap
'ReadFirstLine' does not release resource 'Readers.Open(Path)' in Using. 'LegacyReader' implements neither IDisposable nor IAsyncDisposable. Declare an infallible 'Result<Unit>' leaf that releases 'LegacyReader'. Supply its call as the third argument to Using. See https://chillicream.com/docs/foam/diagnostics/foam504 or docs/diagnostics/foam504.md in the Foam package.
```

# Why it fires

With two arguments, `Using` relies on the acquire step's result type implementing `IDisposable` or `IAsyncDisposable`. Without one of those interfaces or an explicit release step, Foam cannot guarantee that it releases the resource when the body exits.

# How to fix it

## The acquired type has no disposal interface

`LegacyReader` has a `Close` method, but `Using` does not discover cleanup methods by name.

```csharp
using System.IO;
using Foam;
using static Foam.Flow;

namespace Imports;

public sealed class LegacyReader(string path)
{
    private readonly StreamReader _reader = File.OpenText(path);

    public string ReadLine() => _reader.ReadLine() ?? "";
    public void Close() => _reader.Close();
}

public static partial class Readers
{
    [Step]
    public sealed partial record Open(string Path)
    {
        private Result<LegacyReader> Execute() => Ok(new LegacyReader(Path));
    }
}

[Step]
public sealed partial record ReadFirstLine(string Path)
{
    private IStep<string> Execute() => Using(Readers.Open(Path), reader => Ok(reader.ReadLine()));
}
```

Put `Close` in an infallible `Result<Unit>` leaf and pass a release callback as the third argument. That callback receives the same reader as the body. With an explicit release, Foam uses it instead of automatic disposal.

```csharp
using System.IO;
using Foam;
using static Foam.Flow;

namespace Imports;

public sealed class LegacyReader(string path)
{
    private readonly StreamReader _reader = File.OpenText(path);

    public string ReadLine() => _reader.ReadLine() ?? "";
    public void Close() => _reader.Close();
}

public static partial class Readers
{
    [Step]
    public sealed partial record Open(string Path)
    {
        private Result<LegacyReader> Execute() => Ok(new LegacyReader(Path));
    }
}

public static partial class Readers
{
    [Step]
    public sealed partial record Close(LegacyReader Reader)
    {
        private Result<Unit> Execute()
        {
            Reader.Close();
            return Ok();
        }
    }
}

[Step]
public sealed partial record ReadFirstLine(string Path)
{
    private IStep<string> Execute()
        => Using(Readers.Open(Path), reader => Ok(reader.ReadLine()), reader => Readers.Close(reader));
}
```

If you own the resource type, you can instead implement `IDisposable` or `IAsyncDisposable` and keep the two-argument call. Here the acquire step returns the `StreamReader` directly, so `Using` can dispose it without a release callback. Keep the disposal interface visible in the result type: returning the reader as `object` hides it from the analyzer.

```csharp
using System.IO;
using Foam;
using static Foam.Flow;

namespace Imports;

public static partial class Readers
{
    [Step]
    public sealed partial record Open(string Path)
    {
        private Result<StreamReader> Execute() => Ok(File.OpenText(Path));
    }
}

[Step]
public sealed partial record ReadFirstLine(string Path)
{
    private IStep<string> Execute() => Using(Readers.Open(Path), reader => Ok(reader.ReadLine() ?? ""));
}
```

# What not to do

Do not add an empty `Dispose()` just to pass the check. Foam will call it, but the file will stay open. Do not move cleanup to the end of the body either: a close scheduled only on success is skipped if the body fails.

# Related

- [FOAM503: Fallible cleanup](./foam503.md): a release step can return a failure.
- [FOAM510: Unsupported Using callback](./foam510.md): a body or release callback has an unsupported shape.
- [Resources](../resources/index.md#using): own a resource's lifetime with `Using`.
