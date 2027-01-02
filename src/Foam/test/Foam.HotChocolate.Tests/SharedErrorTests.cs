using HotChocolate;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests that a mutation that returns a step changes nothing for the resolvers that return none, also when both use the
/// same error type. A GraphQL schema has only one object type for it.
/// </summary>
public sealed partial class SharedErrorTests
{
    private const string Usings =
        """
        #nullable enable
        using System;
        using System.Collections.Generic;
        using Foam;
        using HotChocolate;
        using HotChocolate.Types;
        using static Foam.Flow;

        namespace Board;

        """;

    // Hot Chocolate registers the classes in the order of their names.
    [Theory]
    [MemberData(nameof(CreateRows))]
    public async Task Execute_Should_KeepOrdinaryResolver_When_StepSharesErrorType(
        string name,
        string attribute,
        bool isStepFirst)
    {
        // arrange
        var sharedError = s_sharedErrors[name];
        var ordinary = Usings + sharedError.Types + sharedError.Ordinary;
        const string method = "public static FailToChange FailToChange() => new();";
        var stepClass = isStepFirst ? "AlphaMutations" : "ZetaMutations";
        var step =
            $$"""
            {{Usings}}
            [Step]
            public readonly partial record struct FailToChange
            {
                private Result<int> Execute() => Error<{{sharedError.Error}}>({{sharedError.Value}});
            }

            {{(attribute is "[MutationType]"
                ? $"[MutationType] public static partial class {stepClass} {{ {method} }}"
                : $"public static class {stepClass} {{ [Mutation] {method} }}")}}
            """;

        // act
        var executor = await CreateExecutorAsync(sharedError.Configure, ordinary);
        var sharedExecutor = await CreateExecutorAsync(sharedError.Configure, ordinary, step);
        var answer = await ExecuteAsync(executor, sharedError.Request);
        var sharedAnswer = await ExecuteAsync(sharedExecutor, sharedError.Request);
        var stepAnswer = await ExecuteAsync(
            sharedExecutor,
            $"mutation {{ failToChange {{ {sharedError.StepSelection} }} }}");

        // assert
        Assert.Equal(sharedError.Answer, answer);
        Assert.Equal(answer, sharedAnswer);
        string[] types = [.. executor.Schema.Types.Select(static type => type.Name)];
        Assert.Equal(PrintTypes(executor, types), PrintTypes(sharedExecutor, types));
        Assert.Equal(sharedError.StepAnswer, stepAnswer);
    }

    // An ordinary error attribute adds the error interface to the type as well.
    [Fact]
    public async Task BuildSchema_Should_EqualErrorAttribute_When_StepDeclaresOutputWithMessage()
    {
        // arrange
        var types = Usings + CreateOutput("public sealed record Oops(string Message);", "new Oops(\"text\")");
        const string ordinary =
            """
            [MutationType]
            public static partial class Mutations
            {
                [Error<Oops>]
                public static int FailToChange() => 1;
            }
            """;
        const string step =
            """
            [Step]
            public readonly partial record struct FailToChange
            {
                private Result<int> Execute() => Error(new Oops("text"));
            }

            [MutationType]
            public static partial class Mutations
            {
                public static FailToChange FailToChange() => new();
            }
            """;

        // act
        var executor = await CreateExecutorAsync(static builder => builder.AddMutationConventions(), types + ordinary);
        var stepExecutor = await CreateExecutorAsync(static builder => builder.AddMutationConventions(), types + step);

        // assert
        Assert.Contains("type Oops implements Error", executor.Schema.ToString(), StringComparison.Ordinal);
        Assert.Equal(executor.Schema.ToString(), stepExecutor.Schema.ToString());
    }

    [Theory]
    [InlineData("record Oops(string Message)", "new Oops(\"text\")", "text")]
    [InlineData("record Oops(int Extra)", "new Oops(7)", "Oops.")]
    public async Task Execute_Should_KeepNodeAndObjectField_When_StepMutationSharesTheirError(
        string type,
        string value,
        string message)
    {
        // arrange
        var types = Usings
            + $$"""
            public sealed {{type}};

            public sealed record Project(int Id);

            [Step]
            public readonly partial record struct FailToFind(int Id)
            {
                private Result<Project> Execute() => Error({{value}});
            }

            [Step]
            public readonly partial record struct FailToCount
            {
                private Result<int> Execute() => Error({{value}});
            }

            [ObjectType<Project>]
            public static partial class ProjectNode
            {
                [HotChocolate.Types.Relay.NodeResolver]
                public static FailToFind GetProject(int id) => new(id);

                public static FailToCount GetTaskCount([Parent] Project project) => new();
            }

            [QueryType]
            public static partial class Queries
            {
                public static Project GetFirst() => new(1);
            }

            """;
        const string ordinary =
            "[MutationType] public static partial class Mutations { public static int Change() => 1; }";
        var step =
            $$"""
            {{Usings}}
            [Step]
            public readonly partial record struct FailToChange
            {
                private Result<int> Execute() => Error({{value}});
            }

            public static class StepMutations
            {
                [Mutation]
                public static FailToChange FailToChange() => new();
            }
            """;
        static void Configure(IRequestExecutorBuilder builder)
            => builder.AddMutationConventions().AddGlobalObjectIdentification();

        // act
        var executor = await CreateExecutorAsync(Configure, types + ordinary);
        var sharedExecutor = await CreateExecutorAsync(Configure, types + ordinary, step);

        // assert
        string[] names = [.. executor.Schema.Types.Select(static item => item.Name)];
        Assert.Equal(PrintTypes(executor, names), PrintTypes(sharedExecutor, names));
        foreach (var (request, path) in new[]
        {
            ("{ node(id: \"UHJvamVjdDox\") { id } }", "\"node\""),
            ("{ first { taskCount } }", "\"first\",\"taskCount\"")
        })
        {
            var answer = await ExecuteAsync(executor, request);
            Assert.Contains($"{{\"message\":\"{message}\",\"path\":[{path}]", answer, StringComparison.Ordinal);
            Assert.Equal(answer, await ExecuteAsync(sharedExecutor, request));
        }
        Assert.Equal(
            StepError($"{{\"__typename\":\"Oops\",\"message\":\"{message}\"}}"),
            await ExecuteAsync(sharedExecutor, $"mutation {{ failToChange {{ {StepErrors} }} }}"));
    }

    // The type of the first two errors is registered after all others.
    [Theory]
    [InlineData(
        "record Oops(string Code, Place Place, Color Color, IReadOnlyList<Room>? Rooms, DateTimeOffset? At)",
        "new Oops(\"A1\", new Place(\"Hall\"), Color.Red, [new Room(3)], null)",
        "code place { name } color rooms { number } at",
        """{"message":"Oops.","code":"A1","place":{"name":"Hall"},"color":"RED","rooms":[{"number":3}],"at":null}""")]
    [InlineData(
        "record Oops(string? Message, Oops? Inner)",
        "new Oops(\"text\", new Oops(null, null))",
        "inner { message }",
        """{"message":"text","inner":{"message":"Oops."}}""")]
    [InlineData(
        "record Oops(string Message) { public string GetLabel(Filter filter) => filter.Name; }",
        "new Oops(\"text\")",
        "label(filter: { name: \"a\" })",
        """{"message":"text","label":"a"}""")]
    [InlineData(
        "record Oops([property: GraphQLDeprecated(\"old\")] string Message, int Extra)",
        "new Oops(\"text\", 7)",
        "extra",
        """{"message":"text","extra":7}""")]
    // Generated code cannot read an obsolete property.
    [InlineData(
        "record Oops([property: Obsolete(\"old\")] string? Message, int Extra)",
        "new Oops(\"text\", 7)",
        "extra",
        """{"message":"Oops.","extra":7}""")]
    public async Task Execute_Should_ReturnFields_When_OnlyStepUsesError(
        string type,
        string value,
        string fields,
        string error)
    {
        // arrange
        var source = CreateOnlyStep(type, value);

        // act
        var executor = await CreateExecutorAsync(static builder => builder.AddMutationConventions(), source);
        var answer = await ExecuteAsync(
            executor,
            $"mutation {{ failToChange {{ errors {{ ... on Oops {{ message {fields} }} }} }} }}");

        // assert
        Assert.Equal(StepError(error), answer);
    }

    [Theory]
    [InlineData("record Oops(int Extra) { public string GetLabel(Filter filter) => filter.Name; }")]
    [InlineData("record Oops(int Extra) { public IReadOnlyList<Labels> Labels => []; }")]
    [InlineData(
        "record Oops(int Extra); [ObjectType<Oops>] public static partial class OopsNode"
            + " { public static string GetHint([Parent] Oops oops) => \"hint\"; }")]
    // No object type of the schema implements the interface.
    [InlineData("record Oops(int Extra) { public IPart? Part => null; }")]
    [InlineData("record Oops(int Extra) { public IReadOnlyList<Parts> Parts => []; }")]
    public async Task Execute_Should_ReturnGraphQLError_When_TypeOfErrorCannotBeInPayload(string type)
    {
        // act
        var executor = await CreateExecutorAsync(
            static builder => builder.AddMutationConventions(),
            CreateOnlyStep(type, "new Oops(7)"));
        var answer = await ExecuteAsync(executor, "mutation { failToChange { int } }");

        // assert
        Assert.Equal(GraphQLError("Oops.", "Oops"), answer);
    }

    private static string CreateOnlyStep(string type, string value)
        => $$"""
            {{Usings}}
            {{Version}}
            public sealed {{type}};

            public sealed record Place(string Name);

            public sealed record Room(int Number);

            public sealed record Filter(string Name);

            public sealed record Labels(int Count) { public string GetLabel(Filter filter) => filter.Name; }

            public interface IPart { int Number { get; } }

            public sealed record Parts(IPart First);

            public enum Color { Red }

            [Step]
            public readonly partial record struct FailToChange
            {
                private Result<int> Execute() => Error({{value}});
            }

            [MutationType]
            public static partial class Mutations
            {
                public static FailToChange FailToChange() => new();
            }
            """;

    public static TheoryData<string, string, bool> CreateRows()
    {
        var rows = new TheoryData<string, string, bool>();
        foreach (var name in s_sharedErrors.Keys)
        {
            rows.Add(name, "[MutationType]", true);
            rows.Add(name, "[Mutation]", false);
        }
        return rows;
    }

    private static async Task<IRequestExecutor> CreateExecutorAsync(
        Action<IRequestExecutorBuilder> configure,
        params string[] sources)
    {
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        GeneratedCode.Create(sources).AddTypes(builder, "BoardTypes");
        configure(builder);
        return await builder.BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);
    }

    private static async Task<string> ExecuteAsync(IRequestExecutor executor, string request)
        => (await executor.ExecuteAsync(request, TestContext.Current.CancellationToken))
            .ToJson(withIndentations: false);

    // Leaves out the field of the step.
    private static string[] PrintTypes(IRequestExecutor executor, IEnumerable<string> names)
        => [.. names.Select(name => executor.Schema.Types[name]
            .ToString()!
            .Replace("  failToChange: FailToChangePayload!\n", "", StringComparison.Ordinal))];
}
