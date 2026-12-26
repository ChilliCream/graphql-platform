# Generate_Should_ReportAOneLineMessageWithADocsPointer_When_TheDeclarationOrCallIsInvalid

## Input · Steps.cs

```csharp
using Foam;
namespace App;
[Step] partial record Job(int Id) { public int Id { get; } = Id; private Result<int> Execute() => Flow.Ok(Id); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM104",
    "Title": "Non-positional step input storage",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (2,22)-(2,25)",
    "MessageFormat": "{0}",
    "Message": "'Job' does not use its positional inputs directly. 'Id' bypasses the input list '(int Id)'. Use only the record's own positional inputs: 'partial record Job(int Id)'. Move custom construction logic into Execute. Do not redeclare a positional property. See https://chillicream.com/docs/foam/diagnostics/foam104 or docs/diagnostics/foam104.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam104.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "Id",
      "foam.step": "global::App.Job"
    }
  }
]
```

## Output

```text
No files generated.
```
