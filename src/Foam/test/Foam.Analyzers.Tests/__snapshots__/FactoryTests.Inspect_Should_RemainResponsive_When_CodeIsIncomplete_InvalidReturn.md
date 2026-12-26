# Inspect_Should_RemainResponsive_When_CodeIsIncomplete

## Input · Steps.cs

```csharp
using System.Threading.Tasks;
using Foam;
using static Foam.Flow;

[Step] public partial record Read { private Task<Task<int[]>> Execute() => null!; }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM103",
    "Title": "Invalid Execute result signature",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (4,44)-(4,61)",
    "MessageFormat": "{0}",
    "Message": "'Read.Execute' has an unsupported signature. Found 'System.Threading.Tasks.Task<System.Threading.Tasks.Task<int[]>> Execute()'. Use 'System.Threading.Tasks.Task<int[]> Execute()'. Return one task and await any inner task in Execute. See https://chillicream.com/docs/foam/diagnostics/foam103 or docs/diagnostics/foam103.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam103.md",
      "foam.fact": "",
      "foam.fix": "System.Threading.Tasks.Task<int[]> Execute()",
      "foam.input": "",
      "foam.step": "global::Read"
    }
  }
]
```

## Output

```text
No files generated.
```
