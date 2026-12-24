# Check_Should_RejectAWrapper_When_ItCannotGuaranteeTheChildOutcome

## Input · Steps.cs

```csharp
using Foam;
using System.Threading.Tasks;
[Step] public partial record Test<T>(IStep<T> Next)
{
    private async ValueTask<Result<T>> Execute(StepContext context)
    {
        var r = await Next.RunAsync(context); void Change() => r = default; Change(); return r;
    }
}
```

## Diagnostics

```json
[
  {
    "Id": "FOAM505",
    "Title": "Invalid wrapper signature",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (2,29)-(2,33)",
    "MessageFormat": "{0}",
    "Message": "'Test' has an invalid wrapper signature. Found 'System.Threading.Tasks.ValueTask<Foam.Result<T>> Execute(Foam.StepContext context)' with child inputs 'Foam.IStep<T> Next'. Declare one 'IStep<T>' child and parameterless 'IStep<T> Execute()': 'partial record Test<T>(IStep<T> Next) { private IStep<T> Execute() => Next; }'. Use at most two unconstrained type parameters. Use the first as the child and result type. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/FOAM505.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/FOAM505.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "Next",
      "foam.step": "Test"
    }
  }
]
```

## Output

```text
No files generated.
```
