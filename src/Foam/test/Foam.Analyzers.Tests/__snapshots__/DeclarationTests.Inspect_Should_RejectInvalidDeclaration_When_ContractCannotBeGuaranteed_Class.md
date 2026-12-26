# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial class Plain;
```

## Diagnostics

```json
[
  {
    "Id": "FOAM101",
    "Title": "Invalid step record declaration",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,21)-(3,26)",
    "MessageFormat": "{0}",
    "Message": "'Plain' has an invalid step declaration. Found 'partial class Plain'. Declare it as a concrete, top-level partial record: 'partial record Plain'. See https://chillicream.com/docs/foam/diagnostics/foam101 or docs/diagnostics/foam101.md in the Foam package.",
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
      "foam.step": "global::Plain"
    }
  }
]
```

## Output

```text
No files generated.
```
