# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Bad<T>(T Item) { private Result<T> Execute() => Ok(Item); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM505",
    "Title": "Invalid wrapper signature",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,22)-(3,25)",
    "MessageFormat": "{0}",
    "Message": "'Bad' has an invalid wrapper signature. Found 'Foam.Result<T> Execute()' with child inputs 'none'. Declare one 'IStep<T>' child and parameterless 'IStep<T> Execute()': 'partial record Bad<T>(IStep<T> child, T Item) { private IStep<T> Execute() => child; }'. Use at most two type parameters without constraints. Use the first as the child and result type. It can have the constraint 'class', and then the result type can be 'T?'. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable"
    ],
    "AdditionalLocations": [],
    "Properties": {
      "foam.candidates": "",
      "foam.docs": "docs/diagnostics/foam505.md",
      "foam.fact": "",
      "foam.fix": "",
      "foam.input": "",
      "foam.step": "Bad"
    }
  }
]
```

## Output

```text
No files generated.
```
