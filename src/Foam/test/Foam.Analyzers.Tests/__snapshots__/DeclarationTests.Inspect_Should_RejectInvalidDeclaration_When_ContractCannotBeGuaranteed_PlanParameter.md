# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Check(int Plan) { private IStep<int> Execute() => Ok(Plan); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM107",
    "Title": "Reserved step member name",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,32)-(3,36)",
    "MessageFormat": "{0}",
    "Message": "'Check' declares reserved member 'Plan'. Foam reserves 'Plan' on this step. Rename 'Plan' to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam107 or docs/diagnostics/foam107.md in the Foam package.",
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
      "foam.step": "global::Check"
    }
  }
]
```

## Output

```text
No files generated.
```
