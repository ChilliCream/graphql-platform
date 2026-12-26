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
    "Message": "The generic leaf 'Bad' has an unsupported signature. Found 'Foam.Result<T> Execute()'. Its value type 'T' depends on a type parameter. In a generic leaf that can fail, use a value type and error types without type parameters, such as 'Result<Unit>'. A generic leaf that cannot fail can return any value. See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the Foam package.",
    "Category": "Foam",
    "CustomTags": [
      "NotConfigurable",
      "Compiler"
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
