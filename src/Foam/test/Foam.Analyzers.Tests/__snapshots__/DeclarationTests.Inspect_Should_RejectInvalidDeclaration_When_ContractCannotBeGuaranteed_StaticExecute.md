# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Static { private static Result<int> Execute() => Ok(1); }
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
    "Message": "'Static' needs one instance method named 'Execute'. Found 'static Foam.Result<int> Execute()'. Use one non-generic method with a body and by-value parameters: 'Foam.Result<int> Execute()'. See https://chillicream.com/docs/foam/diagnostics/foam102 or docs/diagnostics/foam102.md in the Foam package.",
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
      "foam.step": "global::Static"
    }
  }
]
```

## Output

```text
No files generated.
```
