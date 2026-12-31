using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal readonly partial record struct ResultBranch(int Value)
{
    private IStep<int> Execute()
        => Value switch
        {
            < 0 => Ok(Values.RejectValue()),
            0 => Ok(17),
            _ => Values.ReadValue(Value)
        };
}
