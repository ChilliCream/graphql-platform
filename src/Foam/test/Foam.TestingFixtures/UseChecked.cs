namespace Foam.TestingFixtures;

[Step]
public sealed partial record UseChecked<T, TCheck>([Requires(nameof(TCheck))] T Value)
{
    private T Execute() => Value;
}
