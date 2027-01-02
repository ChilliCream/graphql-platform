namespace Foam.Testing.Tests;

[Step]
internal sealed partial record Lookup(int Id)
{
    private IStep<int> Execute()
        => Reads
            .ReadNumber(Id)
            .OrElse(failure =>
                failure switch
                {
                    Missing missing => Flow.Ok(missing.Id + 100),
                    _ => failure
                }
            );
}
