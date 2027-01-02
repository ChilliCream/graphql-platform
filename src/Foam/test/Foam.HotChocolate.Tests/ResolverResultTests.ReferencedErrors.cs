using HotChocolate.Execution;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

public sealed partial class ResolverResultTests
{
    private const string ReferencedErrors =
        """
        using System;
        using System.Runtime.CompilerServices;

        [assembly: InternalsVisibleTo("Shared")]

        namespace Errors;

        public sealed record ItemMissing(string Message);

        internal sealed record ItemHidden(string Message);

        public record AnyItemError(string Message);

        public class ItemException(string message) : Exception(message);

        public interface IItemError;
        """;

    // A project can use a step without a reference to the assembly of its error.
    [Theory]
    [InlineData("[QueryType]", "new Errors.ItemMissing(\"secret\")", "ItemMissing", "The step failed.")]
    [InlineData("[Query]", "new Errors.ItemMissing(\"secret\")", "ItemMissing", "The step failed.")]
    [InlineData("[QueryType]", "new[] { new Errors.ItemMissing(\"secret\") }", "ItemMissing[]", "The step failed.")]
    [InlineData("[QueryType]", "new Wrapped<Errors.ItemMissing>(\"secret\")", "Wrapped", "The step failed.")]
    // The project knows these errors and not their base type, which can be an exception.
    [InlineData("[QueryType]", "new ItemLost(\"secret\")", "ItemLost", "Item lost.")]
    [InlineData("[QueryType]", "new LostException(\"secret\")", "LostException", "Lost exception.")]
    [InlineData("[QueryType]", "new ItemBroken(\"The item is broken.\")", "ItemBroken", "The item is broken.")]
    // C# cannot read a property of an interface whose base interface is unknown.
    [InlineData("[QueryType]", "(ILocalError)new ItemStolen(\"secret\")", "ILocalError", "Local error.")]
    [InlineData("[QueryType]", "new ItemSold(\"The item is sold.\")", "ItemSold", "The item is sold.")]
    [InlineData("[Query]", "new ItemSold(\"The item is sold.\")", "ItemSold", "The item is sold.")]
    public async Task Execute_Should_ReturnError_When_AssemblyOfErrorIsNotReferenced(
        string attribute,
        string error,
        string code,
        string message)
    {
        // arrange
        var errors = GeneratedCode.Create("Errors", [], ReferencedErrors).Emit();
        var steps = GeneratedCode
            .Create(
                "Shared",
                [MetadataReference.CreateFromImage(errors)],
                $$"""
                using Foam;
                using static Foam.Flow;

                namespace Shared;

                public sealed record ItemSold(string Message);

                public sealed record ItemLost(string Text) : Errors.AnyItemError(Text)
                {
                    public new string Message => Text;
                }

                public sealed class LostException(string message) : Errors.ItemException(message)
                {
                    public override string Message => "secret";
                }

                public sealed record ItemBroken(string Message) : Errors.IItemError;

                public interface ILocalError : Errors.IItemError
                {
                    string Message { get; }
                }

                public sealed record ItemStolen(string Message) : ILocalError;

                public sealed record Wrapped<T>(string Message);

                [Step]
                public readonly partial record struct ReadItem
                {
                    private Result<int> Execute() => Error({{error}});
                }
                """)
            .Emit();

        // act & assert
        await AssertReferencedErrorAsync(
            [CreateQueries(attribute, ["public static Shared.ReadItem GetNumber() => new();"])],
            [MetadataReference.CreateFromImage(steps)],
            [errors, steps],
            code,
            message);
    }

    // The step is visible to the project and its error only to the assembly of the step.
    [Theory]
    [InlineData("[QueryType]")]
    [InlineData("[Query]")]
    public async Task Execute_Should_SendOnlyCode_When_ReferencedErrorIsInternal(string attribute)
    {
        // arrange
        var errors = GeneratedCode.Create("Errors", [], ReferencedErrors).Emit();
        var steps = GeneratedCode
            .Create(
                "Shared",
                [MetadataReference.CreateFromImage(errors)],
                """
                using System.Runtime.CompilerServices;
                using Foam;
                using static Foam.Flow;

                [assembly: InternalsVisibleTo("Acme.Board")]

                namespace Shared;

                [Step]
                internal readonly partial record struct ReadItem
                {
                    private Result<int> Execute() => Error(new Errors.ItemHidden("secret"));
                }
                """)
            .Emit();

        // act & assert
        await AssertReferencedErrorAsync(
            [
                """
                using HotChocolate;

                [assembly: Module("BoardTypes", ModuleOptions.Default | ModuleOptions.IncludeInternalMembers)]
                """,
                CreateQueries(attribute, ["internal static Shared.ReadItem GetNumber() => new();"])
            ],
            [MetadataReference.CreateFromImage(errors), MetadataReference.CreateFromImage(steps)],
            [errors, steps],
            "ItemHidden",
            "The step failed.");
    }

    // Foam reports such an error in the project of the step. A contract that is written by hand can still have it.
    [Theory]
    [InlineData("[QueryType]", "Private")]
    [InlineData("[Query]", "Private")]
    [InlineData("[QueryType]", "Protected")]
    [InlineData("[Query]", "Protected")]
    [InlineData("[QueryType]", "FileLocal")]
    [InlineData("[Query]", "FileLocal")]
    public async Task Execute_Should_SendOnlyCode_When_ReferencedErrorCannotBeNamed(string attribute, string error)
    {
        // arrange
        var steps = GeneratedCode.EmitHandwritten(
            "Shared",
            $$"""
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Foam;

            [assembly: InternalsVisibleTo("Acme.Board")]

            namespace Shared;

            file sealed record FileLocal(string Message);

            [Step]
            [StepContract(typeof({{error}}))]
            public record ReadItem : IStep<int>
            {
                private sealed record Private(string Message);

                protected sealed record Protected(string Message);

                private static readonly Plan<ReadItem, int> s_plan = new(
                    PlanNode.LeafAsync<ReadItem, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private ValueTask<Result<int>> Execute(StepContext context)
                    => new(Flow.Error(new {{error}}("secret")));
            }
            """);

        // act & assert
        await AssertReferencedErrorAsync(
            [CreateQueries(attribute, ["public static Shared.ReadItem GetNumber() => new();"])],
            [MetadataReference.CreateFromImage(steps)],
            [steps],
            error,
            "The step failed.");
    }

    private static async Task AssertReferencedErrorAsync(
        string[] sources,
        MetadataReference[] references,
        byte[][] dependencies,
        string code,
        string message)
    {
        var generated = GeneratedCode.Create("Acme.Board", references, sources);
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        generated.AddTypes(builder, "BoardTypes", dependencies);
        var executor = await builder.BuildRequestExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var result = await executor.ExecuteAsync("{ number }", TestContext.Current.CancellationToken);

        MatchError(result, code, message);
    }
}
