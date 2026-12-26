# Generate_Should_ReportAOneLineMessageWithADocsPointer_When_TheDeclarationOrCallIsInvalid

## Input · Steps.cs

```csharp
using Foam;
namespace App;
[Step] partial record Steps { private Result<int> Execute() => Flow.Ok(1); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM108",
    "Title": "Reserved step type name",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (2,22)-(2,27)",
    "MessageFormat": "{0}",
    "Message": "Step type 'Steps' uses a reserved name. Foam reserves 'Steps' for the generated factory or extension type. Rename the record to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam108 or docs/diagnostics/foam108.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam108.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::App.Steps"
    }
  }
]
```

## Output

```text
No files generated.
```
