using static Foam.Testing.Tests.Steps;

namespace Foam.Testing.Tests;

[Step]
internal sealed partial record Lookup(int Id)
{
    private IStep<int> Execute()
        => ReadNumber(Id)
            .OrElse(failure =>
                failure switch
                {
                    Missing missing => Flow.Ok(missing.Id + 100),
                    _ => failure
                }
            );
}
