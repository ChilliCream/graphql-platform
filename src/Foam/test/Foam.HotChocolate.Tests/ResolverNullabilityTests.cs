using CookieCrumble;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests that a resolver that returns a step has the schema of an ordinary resolver with the same value type. With the
/// compiler feature <c>nullablePublicOnly</c>, generated code has no nullable metadata that Hot Chocolate could read.
/// </summary>
public sealed class ResolverNullabilityTests
{
    private const string NullablePublicOnly = "nullablePublicOnly";

    private const string Usings =
        """
        using System;
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Foam;
        using HotChocolate;
        using HotChocolate.Types;
        using HotChocolate.Types.Relay;

        namespace Board;

        """;

    private const string Types =
        Usings
        + """
        public sealed record Project(int Id, string Name);

        public sealed record Shelf(int Id);

        public sealed class ProjectMap<TKey, TItem> : Dictionary<TKey, TItem>
            where TKey : notnull;

        [Flags]
        public enum Access
        {
            None = 0,
            Read = 1
        }
        """;

    /// <summary>
    /// Gets value types with the type of a field that returns them. A tuple is a string in this schema, because Hot
    /// Chocolate has no type for it.
    /// </summary>
    public static TheoryData<string, string> Values
        => new()
        {
            { "Project", "Project!" },
            { "Project?", "Project" },
            { "int", "Int!" },
            { "int?", "Int" },
            { "string?", "String" },
            { "Access?", "Access" },
            { "List<Project>", "[Project!]!" },
            { "List<Project?>", "[Project]!" },
            { "List<int?>?", "[Int]" },
            { "List<Access>", "[Access!]!" },
            { "Project?[]", "[Project]!" },
            { "Project[][]", "[[Project!]!]!" },
            { "Project[]?[]", "[[Project!]]!" },
            { "IQueryable<Project?>", "[Project]!" },
            { "IAsyncEnumerable<Project?>?", "[Project]" },
            { "Dictionary<string, int>", "[KeyValuePairOfStringAndInt32!]!" },
            { "Dictionary<string, Project>", "[KeyValuePairOfStringAndProject!]!" },
            { "Dictionary<string, Project>?", "[KeyValuePairOfStringAndProject!]" },
            { "Dictionary<string, List<Project?>?>", "[KeyValuePairOfStringAndNullableListOfNullableProject!]!" },
            { "IReadOnlyDictionary<string, Project?>?", "[KeyValuePairOfStringAndNullableProject!]" },
            { "ProjectMap<string, Project>", "[KeyValuePairOfStringAndProject!]!" },
            { "List<Dictionary<string, Project>>", "[[KeyValuePairOfStringAndProject!]!]!" },
            { "Dictionary<string, Project>?[]", "[[KeyValuePairOfStringAndProject!]]!" },
            { "List<KeyValuePair<string, Project>>", "[KeyValuePairOfStringAndProject!]!" },
            { "KeyValuePair<string?, Project>?", "KeyValuePairOfNullableStringAndProject" },
            { "ImmutableArray<Project>", "[Project!]!" },
            { "ImmutableArray<int>?", "[Int!]" },
            { "ImmutableArray<string?>?", "[String]" },
            { "ImmutableArray<ImmutableArray<int>?>", "[[Int!]]!" },
            { "(int Id, string? Name)?", "String" },
            { "List<(int, string?)>", "[String!]!" }
        };

    [Theory]
    [MemberData(nameof(Values))]
    public Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_StepHasValue(string value, string type)
        => AssertEqualSchemasAsync(value, type, features: []);

    [Theory]
    [MemberData(nameof(Values))]
    public Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_OnlyPublicMembersHaveMetadata(
        string value,
        string type)
        => AssertEqualSchemasAsync(value, type, NullablePublicOnly);

    // Hot Chocolate reads an ordinary operation method at run time, where one that is not public has no nullability.
    [Theory]
    [InlineData("public", "", "[Project!]!")]
    [InlineData("internal", "", "[Project]")]
    [InlineData(
        "internal",
        """[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Tests")]""",
        "[Project!]!")]
    public async Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_OperationClassHasAccessibility(
        string accessibility,
        string attributes,
        string type)
    {
        // arrange
        var ordinary = CreateOperationMethods("List<Project>", accessibility);
        var step = CreateOperationMethods("GetValue", accessibility);

        // act
        var ordinarySchema = await CreateSchemaAsync([NullablePublicOnly], ordinary, attributes);
        var stepSchema = await CreateSchemaAsync(
            [NullablePublicOnly],
            step,
            attributes,
            CreateStep("List<Project>"));

        // assert
        Assert.Contains($"  someValue: {type}\n", ordinarySchema, StringComparison.Ordinal);
        Assert.Equal(ordinarySchema, stepSchema);
    }

    // The flags of the generated code follow the source, where a project without nullable types has no '?'.
    [Fact]
    public async Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_SourceIsNotNullable()
    {
        // arrange
        const string disable = "#nullable disable\n";
        const string value = "Dictionary<string, List<Project>>";

        // act
        var ordinary = await CreateSchemaAsync([NullablePublicOnly], disable + CreateTypeMembers(value));
        var step = await CreateSchemaAsync(
            [NullablePublicOnly],
            disable + CreateTypeMembers("GetValue"),
            disable + CreateStep(value));

        // assert
        Assert.Contains("  someValue: [KeyValuePairOfStringAndListOfProject!]!\n", ordinary, StringComparison.Ordinal);
        Assert.Equal(ordinary, step);
    }

    [Theory]
    [InlineData("Project")]
    [InlineData("Project?")]
    public async Task BuildSchema_Should_EqualSchemaOfOrdinaryResolver_When_StepLoadsNode(string value)
    {
        // act
        var ordinaryMember = await CreateNodeSchemaAsync(CreateNodeOfObjectType(value));
        var ordinaryField = await CreateNodeSchemaAsync(CreateNodeOfQueryType(value));
        var stepMember = await CreateNodeSchemaAsync(CreateNodeOfObjectType("GetValue"), CreateStep(value));
        var stepField = await CreateNodeSchemaAsync(CreateNodeOfQueryType("GetValue"), CreateStep(value));

        // assert
        Assert.Contains("type Project implements Node", ordinaryMember, StringComparison.Ordinal);
        Assert.Equal(ordinaryMember, stepMember);
        Assert.Contains("type Project implements Node", ordinaryField, StringComparison.Ordinal);
        Assert.Equal(ordinaryField, stepField);

        static string CreateNodeOfObjectType(string returnType)
            => $$"""
            {{Usings}}
            [ObjectType<Project>]
            public static partial class ProjectNode
            {
                [NodeResolver]
                public static {{returnType}} GetProject(int id) => default!;
            }
            [QueryType]
            public static partial class Queries
            {
                public static Project FindProject() => new(1, "Launch");
            }
            """;

        static string CreateNodeOfQueryType(string returnType)
            => $$"""
            {{Usings}}
            [QueryType]
            public static partial class Queries
            {
                [NodeResolver]
                public static {{returnType}} GetProjectById(int id) => default!;
            }
            """;
    }

    [Theory]
    [InlineData("[QueryType] public static partial class Queries", "")]
    [InlineData("public static class Queries", "[Query]")]
    public async Task Execute_Should_ReturnValues_When_OnlyPublicMembersHaveMetadata(string type, string attribute)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var code = GeneratedCode.CreateWithFeature(
            NullablePublicOnly,
            Types,
            $$"""
            {{Usings}}
            [Step]
            public readonly partial record struct GetProjects
            {
                private Dictionary<string, Project> Execute() => new() { ["first"] = new(1, "Launch") };
            }

            [Step]
            public readonly partial record struct GetNumbers
            {
                private ImmutableArray<int>? Execute() => [1, 2];
            }

            [Step]
            public readonly partial record struct FindNames
            {
                private ImmutableArray<string?>? Execute() => ["Launch", null];
            }

            {{type}}
            {
                {{attribute}} public static GetProjects GetProjects() => new();
                {{attribute}} public static GetNumbers GetNumbers() => new();
                {{attribute}} [ID<Project>] public static GetNumbers GetIds() => new();
                {{attribute}} public static FindNames GetNames() => new();
            }
            """);
        var services = new ServiceCollection();
        services.AddFoam();
        var builder = services.AddGraphQL();
        code.AddTypes(builder, "BoardTypes");

        // act
        var executor = await builder.BuildRequestExecutorAsync(cancellationToken: cancellationToken);
        var result = await executor.ExecuteAsync(
            "{ projects { key value { name } } numbers ids names }",
            cancellationToken);

        // assert
        executor.Schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              projects: [KeyValuePairOfStringAndProject!]!
              numbers: [Int!]
              ids: [ID!]
              names: [String]
            }

            type KeyValuePairOfStringAndProject {
              key: String!
              value: Project!
            }

            type Project {
              id: Int!
              name: String!
            }
            """);
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "projects": [
                  {
                    "key": "first",
                    "value": {
                      "name": "Launch"
                    }
                  }
                ],
                "numbers": [
                  1,
                  2
                ],
                "ids": [
                  "1",
                  "2"
                ],
                "names": [
                  "Launch",
                  null
                ]
              }
            }
            """);
    }

    [Fact]
    public void Generate_Should_PassNullability_When_OnlyPublicMembersHaveMetadata()
    {
        // act
        var code = GeneratedCode.CreateWithFeature(
            NullablePublicOnly,
            Types,
            CreateStep("IQueryable<Project?>?"),
            $$"""
            {{Usings}}
            [QueryType]
            internal static partial class Queries
            {
                public static GetValue GetValue() => new();
            }

            internal static class Operations
            {
                [Query] public static GetValue GetOther() => new();
            }
            """);

        // assert
        Assert.Empty(code.Errors);
        Assert.Contains(
            "ListPostProcessor<global::Board.Project?>.Default, nullable: [true, true]);",
            code.File,
            StringComparison.Ordinal);
        Assert.Contains(
            "ListPostProcessor<global::Board.Project?>.Default);",
            code.File,
            StringComparison.Ordinal);
    }

    private static async Task AssertEqualSchemasAsync(string value, string type, params string[] features)
    {
        // act
        var ordinaryMembers = await CreateSchemaAsync(features, CreateTypeMembers(value));
        var ordinaryMethods = await CreateSchemaAsync(features, CreateOperationMethods(value, "public"));
        var stepMembers = await CreateSchemaAsync(features, CreateTypeMembers("GetValue"), CreateStep(value));
        var stepMethods = await CreateSchemaAsync(
            features,
            CreateOperationMethods("GetValue", "public"),
            CreateStep(value));

        // assert
        Assert.Contains($"  someValue: {type}\n", ordinaryMembers, StringComparison.Ordinal);
        Assert.Contains($"  shelfValue: {type}\n", ordinaryMembers, StringComparison.Ordinal);
        Assert.Contains("  changeValue: ChangeValuePayload!\n", ordinaryMembers, StringComparison.Ordinal);
        Assert.Equal(ordinaryMembers, stepMembers);
        Assert.Contains($"  someValue: {type}\n", ordinaryMethods, StringComparison.Ordinal);
        Assert.Equal(ordinaryMethods, stepMethods);
    }

    private static string CreateStep(string value)
        => $$"""
        {{Usings}}
        [Step]
        public readonly partial record struct GetValue
        {
            private {{value}} Execute() => default!;
        }
        """;

    private static string CreateTypeMembers(string returnType)
        => $$"""
        {{Usings}}
        [QueryType]
        public static partial class Queries
        {
            public static Shelf GetShelf() => new(1);

            public static {{returnType}} GetSomeValue() => default!;
        }

        [MutationType]
        public static partial class Mutations
        {
            public static {{returnType}} ChangeValue() => default!;

            [UseMutationConvention(Disable = true)]
            public static {{returnType}} ReplaceValue() => default!;
        }

        [ObjectType<Shelf>]
        public static partial class ShelfNode
        {
            public static {{returnType}} GetShelfValue() => default!;
        }
        """;

    private static string CreateOperationMethods(string returnType, string accessibility)
        => $$"""
        {{Usings}}
        {{accessibility}} static class Operations
        {
            [Query]
            public static {{returnType}} GetSomeValue() => default!;

            [Mutation]
            public static {{returnType}} ChangeValue() => default!;

            [Mutation]
            [UseMutationConvention(Disable = true)]
            public static {{returnType}} ReplaceValue() => default!;
        }
        """;

    private static Task<string> CreateNodeSchemaAsync(params string[] sources)
        => CreateSchemaAsync(
            static builder => builder.AddGlobalObjectIdentification(),
            [NullablePublicOnly],
            sources);

    private static Task<string> CreateSchemaAsync(string[] features, params string[] sources)
        => CreateSchemaAsync(
            static builder => builder.AddMutationConventions().BindRuntimeType<(int, string?), StringType>(),
            features,
            sources);

    private static async Task<string> CreateSchemaAsync(
        Action<IRequestExecutorBuilder> configure,
        string[] features,
        string[] sources)
    {
        string[] files = [Types, .. sources];
        var code = features is [var feature]
            ? GeneratedCode.CreateWithFeature(feature, files)
            : GeneratedCode.Create(files);
        var builder = new ServiceCollection().AddGraphQL();
        configure(builder);
        code.AddTypes(builder, "BoardTypes");
        var executor = await builder.BuildRequestExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);
        return executor.Schema.ToString();
    }
}
