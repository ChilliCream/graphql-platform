# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Read { private IStep<int> Execute(int x) => Ok(x); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM103",
    "Title": "Invalid Execute result signature",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,37)-(3,47)",
    "MessageFormat": "{0}",
    "Message": "'Read.Execute' has an unsupported signature. Found 'Foam.IStep<int> Execute(int x)'. Use 'Foam.IStep<int> Execute()'. Do not add execution parameters to an 'IStep<T>' composition. See https://chillicream.com/docs/foam/diagnostics/foam103 or docs/diagnostics/foam103.md in the Foam package.",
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
      "foam.fix": "Foam.IStep<int> Execute()",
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
