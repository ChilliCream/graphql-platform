using System.Reflection;
using Foam.Analyzers.Generators;

namespace Foam.Analyzers.Tests;

public sealed class CompiledMethodPrinterTests
{
    private const string Broken =
        "[Step] public partial record Broken { private IStep<int> Execute() => Flow.Ok(1); private IStep<int> Execute(int x) => Flow.Ok(x); }";

    private const string RunAsync =
        "[Step] public partial record RunAsync(int Id) { private IStep<int> Execute() => Flow.Ok(Id); }";

    [Fact]
    public void Printer_Should_HandleEveryNodeRecord_When_ARecordTypeExists()
    {
        // arrange
        var records = typeof(LoweredNode)
            .Assembly.GetTypes()
            .Where(static type => type.IsSubclassOf(typeof(LoweredNode)));

        // act
        var handled = typeof(CompiledMethodPrinter)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(static method => method.Name.StartsWith("Visit", StringComparison.Ordinal))
            .Select(static method => method.GetParameters().Single().ParameterType)
            .ToHashSet();

        // assert
        Assert.Empty(records.Where(record => !handled.Contains(record)).Select(static record => record.Name));
    }

    [Theory]
    [InlineData("Flow.Provide(Flow.Ok(Id), (int?)Id)", "", false)]
    [InlineData("Flow.Provide(Flow.Ok(Id), (int?)Id, () => Flow.Error(new Missing(Id)))", "", true)]
    [InlineData("Flow.Provide(Flow.Ok(Id), new Lease(Id))", "", true)]
    [InlineData("new Read(Id).Then(value => new Broken())", Broken, false)]
    [InlineData("new Read(Id).Then(value => new Read(value))", "", true)]
    [InlineData("new RunAsync(Id)", RunAsync, true)]
    public void Lower_Should_GiveTheCompositionNoCompiledMethod_When_ANodeHasNoCompiledForm(
        string composition,
        string declarations,
        bool expected)
    {
        // act
        var plan = LoweredPlans.Lower($"private IStep<int> Execute() => {composition};", declarations);

        // assert
        Assert.Equal(expected, plan!.HasCompiledMethod);
    }
}
