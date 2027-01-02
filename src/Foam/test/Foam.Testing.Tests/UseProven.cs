namespace Foam.Testing.Tests;

[Step]
internal sealed partial record UseProven<T, TCondition>([Requires(nameof(TCondition))] T Value)
{
    private T Execute() => Value;
}
