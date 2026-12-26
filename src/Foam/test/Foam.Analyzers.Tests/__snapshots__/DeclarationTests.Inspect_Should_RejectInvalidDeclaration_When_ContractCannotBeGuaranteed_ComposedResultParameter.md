# Inspect_Should_RejectInvalidDeclaration_When_ContractCannotBeGuaranteed

## Input · Steps.cs

```csharp
using Foam;
using static Foam.Flow;

[Step] partial record Check(int Result) { private IStep<int> Execute() => Ok(Result).Then(x => Ok(x)); }
```

## Diagnostics

```json
[
  {
    "Id": "FOAM107",
    "Title": "Reserved step member name",
    "Severity": "Error",
    "WarningLevel": 0,
    "Location": "Steps.cs: (3,22)-(3,27)",
    "MessageFormat": "{0}",
    "Message": "'Check' declares reserved member 'Result'. Foam reserves 'Result' on this step. Rename 'Result' to a non-reserved name and update its uses. See https://chillicream.com/docs/foam/diagnostics/foam107 or docs/diagnostics/foam107.md in the Foam package.",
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
