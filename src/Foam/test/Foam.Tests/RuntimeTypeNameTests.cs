using Foam.Tests.StepListeners;

namespace Foam.Tests;

public sealed class RuntimeTypeNameTests
{
    [Fact]
    public void Get_Should_UseCSharpTypeNames_When_AServiceLookupMisses()
    {
        // arrange
        StepContext context = default;

        // act
        var keyword = Assert.Throws<InvalidOperationException>(() => context.Get<int>());
        var array = Assert.Throws<InvalidOperationException>(() => context.Get<int?[][,]>());
        var generic = Assert.Throws<InvalidOperationException>(() => context.Get<Dictionary<string, int[][]>>());
        var nested = Assert.Throws<InvalidOperationException>(() => context.Get<Outer<int>.Inner<string>>());
        var nestedPlain = Assert.Throws<InvalidOperationException>(() => context.Get<Outer<int>.Plain>());

        // assert
        AssertName(keyword, "int");
        AssertName(array, "int?[][,]");
        AssertName(generic, "System.Collections.Generic.Dictionary<string, int[][]>");
        AssertName(nested, "Foam.Tests.RuntimeTypeNameTests.Outer<int>.Inner<string>");
        AssertName(nestedPlain, "Foam.Tests.RuntimeTypeNameTests.Outer<int>.Plain");
    }

    [Fact]
    public async Task ExecuteAsync_Should_OmitTypeArguments_When_NamingANestedGenericStep()
    {
        // arrange
        var listener = Recording.Of<Outer<int>.Inner<string>>();
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        await executor.ExecuteAsync(new Outer<int>.Inner<string>(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("RuntimeTypeNameTests.Outer.Inner", Assert.Single(listener.Selected).Name);
    }

    private static void AssertName(InvalidOperationException error, string name)
    {
        Assert.Equal("FOAM904", error.Data["foam.code"]);
        Assert.Contains($"Cannot resolve service '{name}'.", error.Message);
        Assert.Contains($"Register '{name}'", error.Message);
    }

    private sealed class Outer<T>
    {
        public sealed class Inner<TItem> : IStep<int>
        {
            private static readonly Plan<Inner<TItem>, int> s_plan = new(
                PlanNode.LeafAsync<Inner<TItem>, int>(static (ref _, _) => new(Flow.Ok(1)), CallContract.Empty, []));

            IPlan<int> IStep<int>.Plan => s_plan;
        }

        public sealed class Plain;
    }
}
