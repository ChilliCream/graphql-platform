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
    public async Task RunAsync_Should_ReportThePrivateMethodName_When_AServiceLookupMisses()
    {
        // arrange
        var step = Shop.Order.Create();
        var listener = new StepListeners.Recording(info => info.Type == step.GetType());
        var executor = new StepExecutor(new StepRuntime(listener));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await executor.ExecuteAsync(step, TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("Create", Assert.Single(listener.Selected).Name);
        Assert.Equal("Shop.Order.Create", error.Data["foam.step"]);
        Assert.Equal(
            "[FOAM904] Step 'Shop.Order.Create': Cannot resolve service 'int'. "
                + "The current context has no service of that type. Register 'int' and pass its service provider to "
                + "'StepExecutor'. See https://chillicream.com/docs/foam/diagnostics/foam904 or "
                + "docs/diagnostics/foam904.md in the Foam package.",
            error.Message);
    }

    private static void AssertName(InvalidOperationException error, string name)
    {
        Assert.Equal("FOAM904", error.Data["foam.code"]);
        Assert.Contains($"Cannot resolve service '{name}'.", error.Message);
        Assert.Contains($"Register '{name}'", error.Message);
    }

    private sealed class Outer<T>
    {
        public sealed class Inner<TItem>;

        public sealed class Plain;
    }
}
