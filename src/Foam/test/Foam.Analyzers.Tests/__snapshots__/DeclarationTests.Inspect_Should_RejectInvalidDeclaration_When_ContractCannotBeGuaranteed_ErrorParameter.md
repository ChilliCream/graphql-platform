# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Project(int Error) { private Result<int> Execute() => Flow.Error(Error); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM107",
    "Title": "Reserved step member name",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,22)-(3,29)",
    "MessageFormat": "{0}",
    "Message": "'Project' declares reserved member 'Error'. Foam reserves 'Error' on this step. Rename 'Error' to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam107 or docs/diagnostics/foam107.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam107.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Project"
    }
  }
]
```

## Output

```text
No files generated.
```
