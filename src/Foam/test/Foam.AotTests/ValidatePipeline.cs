using static Foam.Flow;

namespace Foam.AotTests;

[Step]
internal sealed partial record ValidatePipeline(int First, int Second, int Third)
{
    private IStep<int> Execute()
        => Validate(Values.RequireValue(First), Values.RequireValue(Second), Values.RequireValue(Third))
            .Map((first, second, third) => first + second + third);
}
