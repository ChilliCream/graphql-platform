# Inspect_Should_IgnoreUnrelatedAttributes_When_ShortNamesMatch

## Input · Steps.cs

```csharp
class StepAttribute : System.Attribute;
[Step] public record Thing;
```

## Output

```text
No files generated.
```
