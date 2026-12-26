using HotChocolate;
using HotChocolate.Execution;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// A resolver returns a step whose value generated code cannot name, for example because the project does not reference
/// its assembly. The project builds, and Foam does not complete the field.
/// </summary>
public sealed class UnusableValueTests
{
    private const string Item = "sealed record Item(int Id);";

    private const string Leaf =
        "public sealed partial record GetItem(int Id) { private Items.Item Execute() => new(Id); }";

    private const string Struct =
        "public readonly partial record struct GetItem(int Id) { private Items.Item Execute() => new(Id); }";

    private const string Composition =
        "public sealed partial record GetItem(int Id) { private IStep<Items.Item> Execute() => LoadItem(Id); } "
            + "[Step] public sealed partial record LoadItem(int Id) { private Items.Item Execute() => new(Id); }";

    // The project of the query sees another version of the assembly 'Items' than the project of the step, or none.
    [Theory]
    [InlineData("[QueryType]", null)]
    [InlineData("[Query]", null)]
    [InlineData("[QueryType]", "internal")]
    [InlineData("[Query]", "internal")]
    [InlineData("[QueryType]", "[System.Obsolete(\"Gone.\", true)] public")]
    [InlineData("[Query]", "[System.Obsolete(\"Gone.\", true)] public")]
    public void Generate_Should_LeaveOutField_When_QueryCannotNameValue(string attribute, string? modifiers)
    {
        // arrange
        MetadataReference[] items = modifiers is null
            ? []
            : [MetadataReference.CreateFromImage(EmitItems(modifiers))];

        // act
        var code = GeneratedCode.Create(
            "Acme.Board",
            [MetadataReference.CreateFromImage(EmitSteps(Leaf)), .. items],
            CreateQueries(attribute));

        // assert
        Assert.Empty(code.Errors);
        Assert.Null(code.File);
        Assert.False(Assert.Single(code.ConfigureMethods).IsImplemented);
    }

    // Hot Chocolate then takes the step itself for the value of the field.
    [Theory]
    [InlineData("[QueryType]", Leaf)]
    [InlineData("[Query]", Leaf)]
    [InlineData("[QueryType]", Struct)]
    [InlineData("[QueryType]", Composition)]
    public async Task BuildSchema_Should_Fail_When_QueryCannotNameValue(string attribute, string step)
    {
        // arrange
        var steps = EmitSteps(step);
        var code = GeneratedCode.Create(
            "Acme.Board",
            [MetadataReference.CreateFromImage(steps)],
            CreateQueries(attribute));
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        code.AddTypes(builder, "BoardTypes", EmitItems("public"), steps);

        // act
        async Task Act()
            => await builder.BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var exception = await Assert.ThrowsAsync<SchemaException>(Act);
        Assert.Contains("GetItem.RunAsync(context)", exception.Message, StringComparison.Ordinal);
    }

    private static string CreateQueries(string attribute)
    {
        const string method = "public static Shared.GetItem GetItem(int id) => new(id);";
        var queries = attribute is "[QueryType]"
            ? $"[QueryType] public static partial class ItemQueries {{ {method} }}"
            : $"public static class ItemQueries {{ [Query] {method} }}";
        return $"using HotChocolate; using HotChocolate.Types; namespace Board; {queries}";
    }

    private static byte[] EmitSteps(string step)
        => GeneratedCode
            .Create(
                "Shared",
                [MetadataReference.CreateFromImage(EmitItems("public"))],
                $"using Foam; using static Shared.Steps; namespace Shared; [Step] {step}")
            .Emit();

    private static byte[] EmitItems(string modifiers)
        => GeneratedCode.EmitHandwritten("Items", $"namespace Items; {modifiers} {Item}");
}
