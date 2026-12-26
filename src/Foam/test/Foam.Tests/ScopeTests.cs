namespace Foam.Tests;

public sealed class ScopeTests
{
    [Fact]
    public async Task Get_Should_ThrowWithTheVariableName_When_OnlyANamesakeIsBound()
    {
        // arrange
        var bound = PlanNode.Parameter<int>("value");
        var unbound = PlanNode.Parameter<int>("value");
        var root = default(Unit);
        var read = PlanNode.Ok<Unit, Scope>(static (ref _, scope) => scope);
        var plan = PlanNode.Then(PlanNode.Ok<Unit, int>(17), PlanNode.Lambda(bound, read));
        var scope = (await PlanNode.RunAsync(plan, root)).Value;

        // act
        var error = Assert.Throws<InvalidOperationException>(() => scope.Get(unbound));

        // assert
        Assert.Equal("FOAM919", error.Data["foam.code"]);
        Assert.Contains("'value'", error.Message, StringComparison.Ordinal);
        Assert.Equal(17, scope.Get(bound));
    }
}
