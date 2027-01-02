using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A Hot Chocolate resolver returns a step with a value or an error that generated code cannot use.
/// </summary>
public sealed partial class ResolverTypeTests
{
    private const string Id = "FOAM608";
    private const string ErrorAdvice = "Use another error, or suppress this warning if the text is enough.";

    // The resolvers of each kind. The step stands in a project that the project of the resolver references.
    private const string Query =
        "[QueryType] public static partial class C { public static {0} Run(int id) => new(id); }";
    private const string QueryMethod = "public static class C { [Query] public static {0} Run(int id) => new(id); }";
    private const string Mutation =
        "[MutationType] public static partial class C { public static {0} Run(int id) => new(id); }";
    private const string MutationMethod =
        "public static class C { [Mutation] public static {0} Run(int id) => new(id); }";
    private const string Field =
        "[ObjectType<Project>] public static partial class C "
            + "{ public static {0} Run([Parent] Project project) => new(project.Id); }";
    private const string Node =
        "[ObjectType<Project>] public static partial class C "
            + "{ [NodeResolver] public static {0} Run(int id) => new(id); }";

    public static TheoryData<string> Resolvers { get; } =
        [Query, QueryMethod, Mutation, MutationMethod, Field, Node];

    [Theory]
    [MemberData(nameof(Resolvers))]
    public async Task Analyze_Should_NameTheAssembly_When_ItDeclaresTheErrorAndIsNotReferenced(string resolver)
    {
        // arrange
        const string types = "public sealed record ItemMissing(string Message);";
        var steps = CreateSteps(types, FailWith("new Items.ItemMissing(\"\")"));

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps));

        // assert
        AssertIssue(
            issue,
            "When the step 'GetItem' of 'C.Run' fails with 'ItemMissing', the client only gets its code and the text "
                + "'The step failed.' The error type 'ItemMissing' is in the assembly 'Items', which this project does "
                + "not reference. Reference that assembly.");
    }

    [Theory]
    [MemberData(nameof(Resolvers))]
    public async Task Analyze_Should_NameTheAssembly_When_ItDeclaresTheValueAndIsNotReferenced(string resolver)
    {
        // arrange
        var steps = CreateSteps("public sealed record Item(int Id);", Return("Items.Item", "new(Id)"));

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps));

        // assert
        AssertIssue(
            issue,
            "Foam cannot run the step 'GetItem' of 'C.Run', so the GraphQL field fails at run time. The value type "
                + "'Item' is in the assembly 'Items', which this project does not reference. Reference that assembly.");
    }

    // The project of the resolver sees another version of the assembly 'Items' than the project of the step.
    [Theory]
    [InlineData(Query, "internal", "The error type 'ItemMissing' is not accessible from this project. "
        + "Make it accessible, for example public.")]
    [InlineData(QueryMethod, "internal", "The error type 'ItemMissing' is not accessible from this project. "
        + "Make it accessible, for example public.")]
    [InlineData(Mutation, "internal", "The error type 'ItemMissing' is not accessible from this project. "
        + "Make it accessible, for example public.")]
    [InlineData(Query, "[System.Obsolete] public",
        "The error type 'ItemMissing' is marked as obsolete, and each use of it is reported. " + ErrorAdvice)]
    [InlineData(Query, "[System.Obsolete(\"Gone.\", true)] public",
        "The error type 'ItemMissing' is marked as obsolete, and each use of it is reported. " + ErrorAdvice)]
    [InlineData(Mutation, "[System.Obsolete] public",
        "The error type 'ItemMissing' is marked as obsolete, and each use of it is reported. " + ErrorAdvice)]
    [InlineData(Query, "[System.Diagnostics.CodeAnalysis.Experimental(\"ITEM002\")] public",
        "The error type 'ItemMissing' is marked as experimental, and each use of it is reported. " + ErrorAdvice)]
    [InlineData(Query, "[System.Runtime.Versioning.RequiresPreviewFeatures] public",
        "The error type 'ItemMissing' is marked as a preview feature, and each use of it is reported. " + ErrorAdvice)]
    [InlineData(Query, null,
        "The error type 'ItemMissing' is not in the referenced version of the assembly 'Items'. "
            + "Reference the version that the step uses.")]
    public async Task Analyze_Should_ExplainTheReason_When_TheErrorTypeCannotBeUsed(
        string resolver,
        string? modifiers,
        string reason)
    {
        // arrange
        const string error = "sealed record ItemMissing(string Message);";
        var steps = CreateSteps($"public {error}", FailWith("new Items.ItemMissing(\"\")"));
        var items = EmitItems(modifiers is null ? "" : $"{modifiers} {error}");

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps, items));

        // assert
        AssertIssue(
            issue,
            "When the step 'GetItem' of 'C.Run' fails with 'ItemMissing', the client only gets its code and the text "
                + "'The step failed.' " + reason);
    }

    [Theory]
    [InlineData(Query, "internal", "is not accessible from this project. Make it accessible, for example public.")]
    [InlineData(Mutation, "internal", "is not accessible from this project. Make it accessible, for example public.")]
    [InlineData(Field, "internal", "is not accessible from this project. Make it accessible, for example public.")]
    [InlineData(Node, "internal", "is not accessible from this project. Make it accessible, for example public.")]
    [InlineData(Query, "[System.Obsolete(\"Gone.\", true)] public",
        "is marked as obsolete, and each use of it is reported. Return a value of another type.")]
    [InlineData(QueryMethod, "[System.Obsolete(\"Gone.\", true)] public",
        "is marked as obsolete, and each use of it is reported. Return a value of another type.")]
    [InlineData(MutationMethod, "[System.Obsolete(\"Gone.\", true)] public",
        "is marked as obsolete, and each use of it is reported. Return a value of another type.")]
    [InlineData(Field, "[System.Obsolete(\"Gone.\", true)] public",
        "is marked as obsolete, and each use of it is reported. Return a value of another type.")]
    [InlineData(Query, null,
        "is not in the referenced version of the assembly 'Items'. Reference the version that the step uses.")]
    public async Task Analyze_Should_ExplainTheReason_When_TheValueTypeCannotBeUsed(
        string resolver,
        string? modifiers,
        string reason)
    {
        // arrange
        const string item = "sealed record Item(int Id);";
        var steps = CreateSteps($"public {item}", Return("Items.Item", "new(Id)"));
        var items = EmitItems(modifiers is null ? "" : $"{modifiers} {item}");

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps, items));

        // assert
        AssertIssue(
            issue,
            "Foam cannot run the step 'GetItem' of 'C.Run', so the GraphQL field fails at run time. "
                + "The value type 'Item' " + reason);
    }

    // Generated code can switch these warnings off, so it runs the step.
    [Theory]
    [InlineData(Query, "[System.Obsolete]")]
    [InlineData(Field, "[System.Obsolete]")]
    [InlineData(Query, "[System.Diagnostics.CodeAnalysis.Experimental(\"ITEM002\")]")]
    [InlineData(Mutation, "[System.Runtime.Versioning.RequiresPreviewFeatures]")]
    public async Task Analyze_Should_StaySilent_When_UseOfTheValueIsOnlyAWarning(string resolver, string attribute)
    {
        // arrange
        const string item = "public sealed record Item(int Id);";
        var steps = CreateSteps(item, Return("Items.Item", "new(Id)"));

        // act
        var issues = await AnalyzeAsync(resolver, steps, EmitItems($"{attribute} {item}"));

        // assert
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData(Query, "[System.Obsolete]", "obsolete")]
    [InlineData(Mutation, "[System.Obsolete]", "obsolete")]
    [InlineData(Node, "[System.Diagnostics.CodeAnalysis.Experimental(\"ITEM002\")]", "experimental")]
    [InlineData(Field, "[System.Runtime.Versioning.RequiresPreviewFeatures]", "a preview feature")]
    public async Task Analyze_Should_NameTheProperty_When_UseOfTheMessageIsReported(
        string resolver,
        string attribute,
        string mark)
    {
        // arrange
        const string error = "public sealed class ItemMissing { * public string Message => \"\"; }";
        var steps = CreateSteps(
            error.Replace("*", "", StringComparison.Ordinal),
            FailWith("new Items.ItemMissing()"));
        var items = EmitItems(error.Replace("*", attribute, StringComparison.Ordinal));

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps, items));

        // assert
        AssertIssue(
            issue,
            "When the step 'GetItem' of 'C.Run' fails with 'ItemMissing', the client gets the text 'Item missing.' and "
                + $"not its message. The property 'ItemMissing.Message' is marked as {mark}, and each use of it is "
                + "reported. " + ErrorAdvice);
    }

    // Foam reports such an error in the project of the step. A contract that is written by hand can still have it.
    [Theory]
    [InlineData(Query, "Private", "ReadItem.Private")]
    [InlineData(QueryMethod, "Private", "ReadItem.Private")]
    [InlineData(Query, "Protected", "ReadItem.Protected")]
    [InlineData(QueryMethod, "Protected", "ReadItem.Protected")]
    [InlineData(Query, "FileLocal", "FileLocal")]
    [InlineData(QueryMethod, "FileLocal", "FileLocal")]
    [InlineData(Mutation, "Private", "ReadItem.Private")]
    [InlineData(Field, "FileLocal", "FileLocal")]
    public async Task Analyze_Should_ReportTheError_When_OnlyTheStepCanAccessIt(
        string resolver,
        string error,
        string name)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;

            namespace Shared;

            file sealed record FileLocal(string Message);

            [Step]
            [StepContract(typeof({{error}}))]
            public record ReadItem(int Id) : IStep<int>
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
                    => new(Flow.Error(new {{error}}("")));
            }
            """,
            "Shared");
        var steps = Emit(test.Compilation);

        // act
        var issue = Assert.Single(await AnalyzeAsync(resolver, steps, step: "Shared.ReadItem"));

        // assert
        AssertIssue(
            issue,
            $"When the step 'ReadItem' of 'C.Run' fails with '{name}', the client only gets its code and the text "
                + $"'The step failed.' The error type '{name}' is not accessible from this project. "
                + "Make it accessible, for example public.",
            "Shared.ReadItem");
    }

    [Theory]
    [InlineData("List<Items.Item>", "[]", "'Item' in the value type 'List<Item>'")]
    [InlineData("Items.Item[]", "[]", "'Item' in the value type 'Item[]'")]
    [InlineData("Items.Item?", "null", "The value type 'Item'")]
    [InlineData("Items.Group.Item", "new()", "The value type 'Group.Item'")]
    public async Task Analyze_Should_NameThePart_When_OnlyAPartOfTheValueTypeIsUnknown(
        string type,
        string value,
        string subject)
    {
        // arrange
        var steps = CreateSteps(
            "public sealed record Item(int Id); public static class Group { public sealed record Item; }",
            Return(type, value));

        // act
        var issue = Assert.Single(await AnalyzeAsync(Query, steps));

        // assert
        Assert.Equal(Id, issue.Id);
        Assert.Contains(
            $"at run time. {subject} is in the assembly 'Items', which this project does not reference.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_NameTheContainingType_When_ThatTypeIsObsolete()
    {
        // arrange
        const string types = "public static class Group { public sealed record Missing; }";
        var steps = CreateSteps(types, FailWith("new Items.Group.Missing()"));

        // act
        var issue = Assert.Single(await AnalyzeAsync(Query, steps, EmitItems($"[System.Obsolete] {types}")));

        // assert
        Assert.Contains(
            "'Group' in the error type 'Group.Missing' is marked as obsolete, and each use of it is reported.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportEachErrorOnce_When_AStepHasSeveral()
    {
        // arrange
        var steps = CreateSteps(
            "public sealed record First; public sealed record Second;",
            """
            private Result<int> Execute()
            {
                if (Id == 1)
                {
                    return Error(new Items.First());
                }
                if (Id == 2)
                {
                    return Error(new Items.First());
                }
                return Id == 3 ? Error(new Known("")) : Error(new Items.Second());
            }
            """);

        // act
        var issues = await AnalyzeAsync(
            "[QueryType] public static partial class C "
                + "{ public static {0} Run(int id) => new(id); public static {0} Again(int id) => new(id); }",
            steps);

        // assert
        Assert.Equal(
            [
                "When the step 'GetItem' of 'C.Again' fails with 'First'",
                "When the step 'GetItem' of 'C.Again' fails with 'Second'",
                "When the step 'GetItem' of 'C.Run' fails with 'First'",
                "When the step 'GetItem' of 'C.Run' fails with 'Second'"
            ],
            issues.Select(static issue => issue.GetMessage().Split(',')[0]).Order(StringComparer.Ordinal));
    }

    // The step does not run, so nobody sees its errors.
    [Fact]
    public async Task Analyze_Should_ReportOnlyTheValue_When_TheErrorIsUnknownToo()
    {
        // arrange
        var steps = CreateSteps(
            "public sealed record Item(int Id); public sealed record ItemMissing;",
            "private Result<Items.Item> Execute() => Error(new Items.ItemMissing());");

        // act
        var issue = Assert.Single(await AnalyzeAsync(Query, steps));

        // assert
        Assert.StartsWith("Foam cannot run the step", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportTheName_When_TheProjectHasATypeWithTheSameFullName()
    {
        // arrange
        const string types = "public sealed record Item(int Id);";
        var steps = CreateSteps(types, Return("Items.Item", "new(Id)"));

        // act
        var issue = Assert.Single(
            await AnalyzeAsync(Query, steps, EmitItems(types), declarations: $"namespace Items {{ {types} }}"));

        // assert
        AssertIssue(
            issue,
            "Foam cannot run the step 'GetItem' of 'C.Run', so the GraphQL field fails at run time. The value type "
                + "'Item' has the same full name as another type or namespace. Rename one of them.");
    }

    // C# allows an obsolete type in an obsolete member.
    [Theory]
    [InlineData(
        "[Obsolete(\"Gone.\", true)] public sealed record Item;",
        "private Item Execute() => new();",
        "Foam cannot run the step 'GetItem' of 'C.Run', so the GraphQL field fails at run time. "
            + "The value type 'Item' is marked as obsolete, and each use of it is reported. "
            + "Return a value of another type.")]
    [InlineData(
        "[Obsolete] public sealed record ItemMissing(string Message);",
        "private Result<int> Execute() => Error(new ItemMissing(\"\"));",
        "When the step 'GetItem' of 'C.Run' fails with 'ItemMissing', the client only gets its code and the text "
            + "'The step failed.' The error type 'ItemMissing' is marked as obsolete, and each use of it is reported. "
            + ErrorAdvice)]
    [InlineData(
        "public sealed class ItemMissing { [Obsolete] public string Message => \"\"; }",
        "private Result<int> Execute() => Error(new ItemMissing());",
        "When the step 'GetItem' of 'C.Run' fails with 'ItemMissing', the client gets the text 'Item missing.' and not "
            + "its message. The property 'ItemMissing.Message' is marked as obsolete, and each use of it is reported. "
            + ErrorAdvice)]
    public async Task Analyze_Should_ReportTheType_When_TheStepIsInTheSameProject(
        string types,
        string execute,
        string message)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            using HotChocolate.Types;
            using static Foam.Flow;

            namespace Api;

            {{types}}

            [Obsolete]
            [Step]
            public sealed partial record GetItem(int Id)
            {
                {{execute}}
            }

            [QueryType]
            public static partial class C
            {
                [Obsolete]
                public static GetItem Run(int id) => new(id);
            }
            """,
            withHotChocolate: true);

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        AssertIssue(issue, message, "GetItem");
    }

    [Theory]
    [MemberData(nameof(Resolvers))]
    public async Task Analyze_Should_StaySilent_When_AllTypesCanBeUsed(string resolver)
    {
        // arrange
        const string types =
            """
            public sealed record Item(int Id);
            public sealed record ItemMissing(string Message);
            public sealed record ItemLocked;
            public sealed class ItemBroken : System.Exception;
            """;
        var steps = CreateSteps(
            types,
            """
            private Result<List<Items.Item>> Execute()
            {
                if (Id == 1)
                {
                    return Error(new Items.ItemMissing(""));
                }
                if (Id == 2)
                {
                    return Error(new Items.ItemLocked());
                }
                return Id == 3 ? Error(new Items.ItemBroken()) : Error(new Known(""));
            }
            """);

        // act & assert
        Assert.Empty(await AnalyzeAsync(resolver, steps, EmitItems(types)));
    }

    // The method is no resolver, or returns no step.
    [Theory]
    [InlineData("public static class C { public static {0} Run(int id) => new(id); }")]
    [InlineData("[QueryType] public static partial class C { internal static {0} Run(int id) => new(id); }")]
    [InlineData(
        "[QueryType] public static partial class C "
            + "{ [GraphQLIgnore] public static {0} Run(int id) => new(id); }")]
    [InlineData("[QueryType] public static partial class C { public static int Run(int id) => new {0}(id).Id; }")]
    public async Task Analyze_Should_StaySilent_When_TheMethodIsNoResolverOfAStep(string source)
    {
        // arrange
        var steps = CreateSteps("public sealed record Item(int Id);", Return("Items.Item", "new(Id)"));

        // act & assert
        Assert.Empty(await AnalyzeAsync(source, steps));
    }

    [Theory]
    [InlineData("default", DiagnosticSeverity.Warning)]
    [InlineData("pragma", null)]
    [InlineData("NoWarn", null)]
    [InlineData("TreatWarningsAsErrors", DiagnosticSeverity.Error)]
    public async Task Analyze_Should_FollowTheSetting_When_TheProjectConfiguresTheWarning(
        string setting,
        DiagnosticSeverity? severity)
    {
        // arrange
        var steps = CreateSteps("public sealed record ItemMissing;", FailWith("new Items.ItemMissing()"));
        var test = CreateProject(
            setting == "pragma" ? $"#pragma warning disable {Id}\n{Query}\n#pragma warning restore {Id}" : Query,
            steps);
        var options = test.Compilation.Options;
        test.SetOptions(
            setting switch
            {
                "NoWarn" => options.WithSpecificDiagnosticOptions([new(Id, ReportDiagnostic.Suppress)]),
                "TreatWarningsAsErrors" => options.WithGeneralDiagnosticOption(ReportDiagnostic.Error),
                _ => options
            });

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(
            severity is { } reported ? [(Id, reported)] : [],
            issues.Select(static issue => (issue.Id, issue.Severity)));
    }

    // The examples are the projects of the error, the step and the resolver, and the resolver without the warning.
    [Fact]
    public async Task Page_Should_QuoteTheMessage_When_TheThirdProjectLacksTheReference()
    {
        // arrange
        var page = ReadPage();
        var examples = Example().Matches(page).Select(static match => match.Groups["code"].Value).ToArray();
        Assert.Equal(4, examples.Length);
        var errors = Emit(new CompilationTest(examples[0], "Projects.Errors").Compilation);
        var domain = new CompilationTest(examples[1], "Projects.Domain", errors).Run().EmitReference();

        // act
        var issue = Assert.Single(await AnalyzeExampleAsync(examples[2]));
        var repaired = await AnalyzeExampleAsync(examples[2], errors);
        var suppressed = await AnalyzeExampleAsync(examples[3]);

        // assert
        Assert.Equal(Id, issue.Id);
        Assert.Contains($"\n{issue.GetMessage()}\n", page, StringComparison.Ordinal);
        Assert.Empty(repaired);
        Assert.Empty(suppressed);

        async Task<Diagnostic[]> AnalyzeExampleAsync(string source, params MetadataReference[] references)
        {
            var test = new CompilationTest(source, "Projects.Api", domain, withHotChocolate: true);
            foreach (var reference in references)
            {
                test.AddReference(reference);
            }
            var run = test.Run();
            run.AssertValid();
            return await run.AnalyzeAsync();
        }
    }

    private static string ReadPage()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Foam.slnx")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File
            .ReadAllText(
                Path.Combine(directory.FullName, "../../website/content/docs/foam/diagnostics/foam608.md"))
            .ReplaceLineEndings("\n");
    }

    private static string FailWith(string error) => $"private Result<int> Execute() => Error({error});";

    private static string Return(string type, string value) => $"private {type} Execute() => {value};";

    private static void AssertIssue(Diagnostic issue, string message, string step = "Shared.GetItem")
    {
        Assert.Equal((Id, DiagnosticSeverity.Warning), (issue.Id, issue.Severity));
        Assert.Equal(message + DiagnosticMessages.Docs(Id), issue.GetMessage());
        Assert.Equal(
            step,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    private static async Task<Diagnostic[]> AnalyzeAsync(
        string source,
        MetadataReference steps,
        MetadataReference? items = null,
        string step = "Shared.GetItem",
        string declarations = "")
    {
        var test = CreateProject(source, steps, step);
        if (items is not null)
        {
            test.AddReference(items);
        }
        if (declarations.Length > 0)
        {
            test.Add(declarations, "Declarations.cs");
        }
        var run = test.Run();
        run.AssertValid();
        return await run.AnalyzeAsync();
    }

    private static CompilationTest CreateProject(
        string source,
        MetadataReference steps,
        string step = "Shared.GetItem")
        => new(
            $"""
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace Api;

            public sealed record Project(int Id);

            {source.Replace("{0}", step, StringComparison.Ordinal)}
            """,
            reference: steps,
            withHotChocolate: true);

    // Compiles the project of the step, which references the first version of the assembly 'Items'.
    private static MetadataReference CreateSteps(string types, string execute)
        => new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;

            namespace Shared;

            public sealed record Known(string Message);

            [Step]
            public sealed partial record GetItem(int Id)
            {
                {{execute}}
            }
            """,
            "Shared",
            EmitItems(types))
            .Run()
            .EmitReference();

    private static MetadataReference EmitItems(string types)
        => Emit(new CompilationTest($"namespace Items; {types}", "Items").Compilation);

    // Compiles without the generator.
    private static MetadataReference Emit(CSharpCompilation compilation)
    {
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    [GeneratedRegex(@"^```csharp\n(?<code>.*?)\n^```$", RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Example();
}
