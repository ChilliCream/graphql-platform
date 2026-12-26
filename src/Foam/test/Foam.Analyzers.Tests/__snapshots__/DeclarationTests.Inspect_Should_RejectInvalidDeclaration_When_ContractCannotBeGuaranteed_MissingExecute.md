# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record NoBody;
```

## Diagnostics

```json
[
  {
    "Id": "FOAM102",
    "Title": "Invalid Execute member",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,22)-(3,28)",
    "MessageFormat": "{0}",
    "Message": "'NoBody' needs one instance method named 'Execute'. Found 'no Execute member'. Use one non-generic method with a body and by-value parameters: 'Result<Unit> Execute()'. See https://chillicream.com/docs/foam/diagnostics/foam102 or docs/diagnostics/foam102.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam102.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::NoBody"
    }
  }
]
```

## Output

```text
No files generated.
```
