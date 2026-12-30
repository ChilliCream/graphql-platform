using System.Reflection;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

public sealed class CompositionOperationTableTests
{
    // The public operations that no composition site names, with the reason.
    private static readonly string[] s_excluded =
    [
        // The body of a private step and not an operation of a plan. FOAM231 reports it anywhere else.
        "Step"
    ];

    [Fact]
    public void Table_Should_NameEveryPublicOperation_When_AnOperatorOrFlowFunctionExists()
    {
        // arrange
        var names = typeof(StepExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Concat(typeof(Flow).GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(static method => !method.IsSpecialName)
            .Select(static method => method.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // act
        var missing = names
            .Where(name => CompositionOperationTable.Find(name) is null && !s_excluded.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToArray();

        // assert
        Assert.Contains("Then", names);
        Assert.Contains("Ok", names);
        Assert.Empty(missing);
    }

    [Fact]
    public void Table_Should_ListEveryOperationOnce_When_ItIsRead()
    {
        // act
        var names = CompositionOperationTable.All.Select(static operation => operation.Name).ToArray();

        // assert
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, name => Assert.Equal(name, CompositionOperationTable.Find(name)!.Value.Name));
    }

    [Theory]
    [InlineData("Then", "Continuation", true)]
    [InlineData("Do", "Continuation", true)]
    [InlineData("Map", "Continuation", false)]
    [InlineData("Map", "Projection", true)]
    [InlineData("OrElse", "ErrorHandler", true)]
    [InlineData("MapError", "ErrorHandler", true)]
    [InlineData("Finally", "ErrorHandler", false)]
    [InlineData("Ok", "LeafOutcome", true)]
    [InlineData("Error", "LeafOutcome", true)]
    [InlineData("Provide", "LeafOutcome", false)]
    [InlineData("Provide", "FlowFunction", true)]
    [InlineData("When", "FlowFunction", true)]
    [InlineData("When", "ComposedArgument", true)]
    [InlineData("When", "Fluent", false)]
    [InlineData("When", "Combinator", false)]
    [InlineData("Where", "Fluent", false)]
    [InlineData("Where", "Combinator", true)]
    [InlineData("Select", "ComposedArgument", false)]
    [InlineData("SelectMany", "ComposedArgument", true)]
    [InlineData("IfNull", "Fluent", true)]
    [InlineData("IfNull", "Combinator", true)]
    [InlineData("IfNull", "ComposedArgument", false)]
    [InlineData("Recover", "Fluent", false)]
    [InlineData(null, "Fluent", false)]
    public void Has_Should_AnswerTheSitesQuestion_When_ANameIsAsked(string? name, string flags, bool expected)
        => Assert.Equal(expected, CompositionOperationTable.Has(name, Enum.Parse<CompositionOperationFlags>(flags)));

    [Fact]
    public void Table_Should_ExcludeChoice_When_ItIsOnlyAPlanKind()
    {
        // arrange
        const string name = nameof(PlanOperationKind.Choice);

        // act
        var method = typeof(Flow).GetMethod(name, BindingFlags.Public | BindingFlags.Static);
        var operation = CompositionOperationTable.Find(name);

        // assert
        Assert.Null(method);
        Assert.Null(operation);
    }

    [Fact]
    public void Table_Should_GiveEachOperationItsPlanKind_When_ItIsRead()
    {
        // act
        var kinds = CompositionOperationTable.All.ToDictionary(
            static operation => operation.Name,
            static operation => operation.Kind);

        // assert
        Assert.Equal(PlanOperationKind.Bind, kinds["Then"]);
        Assert.Equal(PlanOperationKind.Do, kinds["Do"]);
        Assert.Equal(PlanOperationKind.Fallback, kinds["OrElse"]);
        Assert.Equal(PlanOperationKind.Fail, kinds["Error"]);
        Assert.Equal(PlanOperationKind.ParallelForEach, kinds["ParallelForEach"]);
    }
}
