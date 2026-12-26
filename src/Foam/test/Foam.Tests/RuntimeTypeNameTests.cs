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
