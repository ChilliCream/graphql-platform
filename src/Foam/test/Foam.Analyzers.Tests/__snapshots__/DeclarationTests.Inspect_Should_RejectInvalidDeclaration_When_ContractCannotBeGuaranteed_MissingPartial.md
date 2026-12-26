# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] record Missing;
```

## Diagnostics

```json
[
  {
    "Id": "FOAM101",
    "Title": "Invalid step record declaration",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,14)-(3,21)",
    "MessageFormat": "{0}",
    "Message": "'Missing' has an invalid step declaration. Found 'record Missing'. Declare it as a concrete, top-level partial record: 'partial record Missing'. See https://chillicream.com/docs/foam/diagnostics/foam101 or docs/diagnostics/foam101.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam101.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "global::Missing"
    }
  }
]
```

## Output

```text
No files generated.
```
