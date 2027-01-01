using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class InheritedStepRequirementTests
{
    private const string Library = """
        using Foam;
        namespace Library;

        public sealed class Ready;
        public static partial class S
        {
            [Step] {{scope}}
            public partial record Load({{input}} int Value)
            {
                {{result}}
                private int Execute() => Value;
            }
        }
        """;

    private const string Derived = """
        public record Intermediate(int Passed) : S.Load(Passed);
        public sealed record Derived(int Argument) : Intermediate(Argument);
        """;

    private const string Marked = """
        public sealed class Active;
        [Step]
        public sealed partial record Marked([Requires<Active>] int Other) : S.Load(Other)
        {
            private int Execute() => Other + 1;
        }
        """;

    [Theory]
    [InlineData("input", false)]
    [InlineData("input", true)]
    [InlineData("scope", false)]
    [InlineData("scope", true)]
    [InlineData("result", false)]
    [InlineData("result", true)]
    public async Task Analyze_Should_ReportFoam410_When_TheBaseStepRequiresACondition(string requirement, bool imported)
    {
        // arrange
        const string body = "_ = executor.ExecuteAsync(new Derived(1));";

        // act
        var guarded = await AnalyzeAsync(CreateCaller(requirement, imported, body));
        var plain = await AnalyzeAsync(CreateCaller("", imported, body));

        // assert
        Assert.Empty(plain);
        var issue = Assert.Single(guarded);
        Assert.Equal(("FOAM410", "new Derived(1)"), (issue.Id, Span(issue)));
        Assert.Equal(ExpectedMessage(requirement) + DiagnosticMessages.Docs("FOAM410"), issue.GetMessage());
    }

    [Theory]
    [InlineData("input", false, "FOAM401")]
    [InlineData("input", true, "FOAM401")]
    [InlineData("scope", false, "FOAM401")]
    [InlineData("scope", true, "FOAM401")]
    [InlineData("result", false, "FOAM205")]
    [InlineData("result", true, "FOAM205")]
    public async Task Generate_Should_RejectTheInheritedCondition_When_TheCompositionRunsADerivedStep(
        string requirement,
        bool derivedInLibrary,
        string id)
    {
        string[] expressions = ["new Derived(Id)", "Stored", "Items[0]", "Ok(1).Then(_ => Stored)"];
        foreach (var expression in expressions)
        {
            // arrange
            var stored = expression == "Ok(1).Then(_ => Stored)" ? "Stored" : expression;
            var guarded = CreateComposition(requirement, expression, imported: true, derivedInLibrary);
            var plain = CreateComposition("", expression, imported: true, derivedInLibrary);

            // act
            var guardedIssues = await guarded.Run(allowAuthoredErrors: true).AnalyzeAsync();
            var plainIssues = await AnalyzeAsync(plain);

            // assert
            Assert.Empty(plainIssues);
            var issue = Assert.Single(guardedIssues);
            Assert.Equal((id, stored), (issue.Id, Span(issue)));
        }
    }

    [Theory]
    [InlineData("input", false)]
    [InlineData("input", true)]
    [InlineData("scope", false)]
    [InlineData("scope", true)]
    [InlineData("result", false)]
    [InlineData("result", true)]
    public async Task Analyze_Should_AcceptTheDirectRun_When_TheTestAssumesTheInheritedCondition(
        string requirement,
        bool imported)
    {
        // arrange
        const string body = "_ = executor.ExecuteAsync(new Derived(1).Assume<Ready>());";
        var test = CreateCaller(requirement, imported, body);

        // act
        var issues = await AnalyzeAsync(test);

        // assert
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("", "FOAM214")]
    [InlineData("input", "FOAM401")]
    [InlineData("scope", "FOAM401")]
    [InlineData("result", "FOAM205")]
    public async Task Generate_Should_UseThePlanDiagnostic_When_TheBaseStepIsInTheSameProject(
        string requirement,
        string id)
    {
        // arrange
        var test = CreateComposition(requirement, "Stored", imported: false, derivedInLibrary: false);

        // act
        var issues = await test.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Equal([id], issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportBothConditions_When_TheDerivedStepDeclaresItsOwn(bool imported)
    {
        // arrange
        var test = Create(
            "input",
            imported,
            derivedInLibrary: false,
            Marked
                + """

                public static class Caller
                {
                    public static void Run(IStepExecutor executor)
                        => _ = executor.ExecuteAsync(new Marked(1));
                }
                """);

        // act
        var issues = await AnalyzeAsync(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM410", issue.Id);
        Assert.Equal(
            "'new Marked(1)' requires 'App.Active' on input 'Other', 'Library.Ready' on input 'Value'. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'Marked' in a [Step] that establishes 'App.Active', 'Library.Ready' first, and run that step. "
                + "Do not remove the condition from 'Marked'."
                + DiagnosticMessages.Docs("FOAM410"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RejectTheInheritedCondition_When_TheCompositionConstructsAMarkedStep(
        bool imported)
    {
        // arrange
        const string source =
            Marked
            + """

                [Step] public sealed partial record Job([Requires<Active>] int Input)
                {
                    private IStep<int> Execute() => new Marked(Input);
                }
                """;
        var guarded = Create("result", imported, derivedInLibrary: false, source);
        var plain = Create("", imported, derivedInLibrary: false, source);

        // act
        var issues = await guarded.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Empty(await AnalyzeAsync(plain));
        Assert.Equal(("FOAM205", "new Marked(Input)"), (Assert.Single(issues).Id, Span(issues[0])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RejectTheInheritedCondition_When_TheCompositionCallsAFactory(bool imported)
    {
        // arrange
        const string source = """
            public static partial class Operations
            {
                [Step]
                public sealed partial record Read(int Other) : S.Load(Other)
                {
                    private int Execute() => Other + 1;
                }
            }

            [Step] public sealed partial record Job(int Input)
            {
                private IStep<int> Execute() => Operations.Read(Input);
            }
            """;
        var guarded = Create("result", imported, derivedInLibrary: false, source);
        var plain = Create("", imported, derivedInLibrary: false, source);

        // act
        var issues = await guarded.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Empty(await AnalyzeAsync(plain));
        Assert.Equal(("FOAM205", "Operations.Read(Input)"), (Assert.Single(issues).Id, Span(issues[0])));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveTheDerivedType_When_AMarkedStepOnlyInheritsACondition(bool imported)
    {
        // arrange
        var test = Create(
            "result",
            imported,
            derivedInLibrary: false,
            """
            [Step] public sealed partial record Marked(int Other) : S.Load(Other)
            {
                private int Execute() => Other + 1;
            }

            public static class Caller
            {
                public static void Run(IStepExecutor executor)
                {
                    Marked step = new Marked(1).Assume<Ready>();
                    _ = executor.ExecuteAsync(step);
                }
            }
            """);

        // act
        var issues = await AnalyzeAsync(test);

        // assert
        Assert.Empty(issues);
    }

    private static async Task<IReadOnlyList<Diagnostic>> AnalyzeAsync(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        return await run.AnalyzeAsync();
    }

    private static string Span(Diagnostic diagnostic)
        => diagnostic
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(diagnostic.Location.SourceSpan);

    private static string ExpectedMessage(string requirement)
        => requirement switch
        {
            "input" => "'new Derived(1)' requires 'Library.Ready' on input 'Value'. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'Derived' in a [Step] that establishes 'Library.Ready' first, and run that step. "
                + "Do not remove the condition from 'Derived'.",
            "scope" => "'new Derived(1)' requires the scope 'Library.Ready'. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'Derived' inside that scope in a [Step], and run that step. "
                + "Do not remove the condition from 'Derived'.",
            _ => "'new Derived(1)' requires 'Library.Ready' on its result. "
                + "Foam verifies this only in the Execute of a composition. "
                + "Call 'Derived' in a [Step] that checks the result, and run that step."
        };

    private static CompilationTest CreateCaller(string requirement, bool imported, string body)
        => Create(
            requirement,
            imported,
            derivedInLibrary: false,
            $$"""
            public static class Caller
            {
                public static void Run(IStepExecutor executor)
                {
                    {{body}}
                }
            }
            """);

    private static CompilationTest CreateComposition(
        string requirement,
        string expression,
        bool imported,
        bool derivedInLibrary)
        => Create(
            requirement,
            imported,
            derivedInLibrary,
            $$"""
            [Step] public sealed partial record Job(int Id)
            {
                private static readonly Derived Stored = new(1);
                private static readonly Derived[] Items = [Stored];

                private IStep<int> Execute() => {{expression}};
            }
            """);

    private static CompilationTest Create(string requirement, bool imported, bool derivedInLibrary, string source)
    {
        var library = Library
            .Replace("{{input}}", requirement == "input" ? "[Requires<Ready>]" : "", StringComparison.Ordinal)
            .Replace("{{scope}}", requirement == "scope" ? "[Requires<Ready>]" : "", StringComparison.Ordinal)
            .Replace(
                "{{result}}",
                requirement == "result" ? "[return: Requires<Ready>]" : "",
                StringComparison.Ordinal);
        if (derivedInLibrary)
        {
            library += "\n" + Derived;
        }

        var caller =
            """
                using Foam;
                using Foam.Testing;
                using Library;
                using static Foam.Flow;
                namespace App;

                """
            + (derivedInLibrary ? "" : Derived + "\n")
            + source;
        if (imported)
        {
            var reference = new CompilationTest(library, "Library").Run().EmitReference();
            return new CompilationTest(caller, reference: reference, withTesting: true);
        }

        var test = new CompilationTest(library, withTesting: true);
        test.Add(caller, "Caller.cs");
        return test;
    }
}
