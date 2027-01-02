# Foam.Testing.Compilation

Install `Foam.Testing.Compilation` in a test project to check Foam diagnostics. Use the same version as Foam. If you only need to rewrite and run plans, install `Foam.Testing` instead; it does not reference Roslyn.

```csharp
using Foam.Testing.Compilation;

var result = FoamCompilation.Verify("""
    using Foam;

    public static partial class Numbers
    {
        [Step]
        public sealed partial record Read(int Number)
        {
            private Result<int> Execute() => Flow.Ok(Number);
        }
    }
    """);

result.ShouldHaveNoFoamDiagnostics();
```

Each argument is a separate C# file in the same library. Include the `using` directives you need. The helper uses the test host's assembly references and the Foam compiler; it does not import settings from your project file or execute the source. Read `result.Diagnostics` to inspect individual Foam warnings or errors. `ShouldHaveNoFoamDiagnostics()` fails with the full message for each one. If the source has C# errors but no Foam diagnostics, `Verify` reports the C# errors rather than returning a clean result.

To fail a build on Foam warnings, add these diagnostic IDs from the Foam catalog to your project file:

```xml
<PropertyGroup>
  <WarningsAsErrors>$(WarningsAsErrors);FOAM208;FOAM304</WarningsAsErrors>
</PropertyGroup>
```
