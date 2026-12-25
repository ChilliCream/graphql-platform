using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// The generated Error type of a step hides a type of the user that has the same name.
/// </summary>
public sealed class HiddenErrorTypeTests
{
    private const string Shared = """
        namespace Shop;

        public sealed record Rejected(int Id);

        public sealed record Wrapped<T>(T Value);

        public sealed class MarkAttribute(System.Type type) : System.Attribute
        {
            public System.Type Type => type;
        }
        """;

    private const string Record = "public sealed record Error(string Text);";
    private const string Leaf = "ReadError(int Id)";
    private const string Wrapper = "ReadError(IStep<string> Next)";
    private const string Fails = "private Result<int> Execute() => Id > 0 ? Ok(Id) : Flow.Error(new Rejected(Id));";
    private const string Runs = "private IStep<string> Execute() => Next;";

    // The C# errors are the only other sign of the clash. The rows with "" compile and mean the generated type.
    [Theory]
    [InlineData(Record, Wrapper, "private IStep<{0}> Execute() => Next.Map(text => new {0}(text));", "CS1729")]
    [InlineData(Record, "ReadError(IStep<global::Shop.Error> Next)", "private IStep<{0}> Execute() => Next;", "CS0266")]
    [InlineData(
        "public static class Error { public const string Prefix = \"!\"; }",
        Wrapper,
        "private IStep<string> Execute() => Next.Map(text => {0}.Prefix + text);",
        "CS0117")]
    [InlineData("public enum Error { None }", Leaf, Fails + " public string Text() => {0}.None.ToString();", "CS0117")]
    [InlineData(Record, Wrapper, Runs + " private static string Read({0} value) => value.Text;", "CS1061")]
    [InlineData(Record, Leaf, Fails + " private static {0} Read() => new {0}(\"a\");", "CS1729")]
    [InlineData(
        Record,
        "ReadError<T>(IStep<T> Next, int Id)",
        "private IStep<T> Execute() => Check(Id).Then(Next); private static {0} Read() => new {0}(\"a\");",
        "CS1729")]
    [InlineData(
        "public sealed class Error : System.Attribute;",
        Leaf,
        Fails + " [{0}] public int Limit => 1;",
        "CS0616")]
    [InlineData(
        Record,
        Leaf,
        "private Result<int> Execute() { object value = Id; return value is {0} ? Ok(Id) : Flow.Error(new Rejected(Id)); }",
        "")]
    [InlineData(Record, Leaf, Fails + " public string Name => nameof({0});", "")]
    [InlineData(Record, Leaf, Fails + " public System.Type Type => typeof({0});", "")]
    [InlineData(Record, Leaf, Fails + " public Wrapped<{0}>? Last { get; init; }", "")]
    [InlineData(Record, Leaf, Fails + " [Mark(typeof({0}))] public int Limit => 1;", "")]
    [InlineData(Record, Leaf, Fails + " private sealed class Log { public {0}? Last { get; set; } }", "")]
    public async Task Analyze_Should_NameTheHiddenType_When_AStepUsesTheNameError(
        string type,
        string declaration,
        string members,
        string compilerErrors)
    {
        // arrange
        var test = Create(type, declaration, members.Replace("{0}", "Error", StringComparison.Ordinal));
        var corrected = Create(
            type,
            declaration,
            members.Replace("{0}", "global::Shop.Error", StringComparison.Ordinal));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(compilerErrors, CompilerErrors(run));
        Assert.Equal(members.Split("{0}").Length - 1, issues.Length);
        Assert.All(
            issues,
            issue =>
            {
                AssertHidden(issue, "global::Shop.Error");
                Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
            });
        await AssertSilent(corrected);
    }

    [Theory]
    [InlineData(
        "namespace Library { public sealed record Error(string Text); }",
        "using Library;",
        "global::Library.Error")]
    [InlineData(
        "namespace Library { public static class Errors { public sealed record Error(string Text); } }",
        "using static Library.Errors;",
        "global::Library.Errors.Error")]
    [InlineData(
        "namespace Library { public sealed record Failed(string Text); }",
        "using Error = Library.Failed;",
        "global::Library.Failed")]
    [InlineData("public sealed record Error(string Text);", "", "global::Error")]
    public async Task Analyze_Should_NameTheHiddenType_When_ItComesFromOutsideTheNamespace(
        string library,
        string import,
        string expected)
    {
        // arrange
        var test = Create("", Leaf, Fails + " private static Error Read() => new(\"a\");", import);
        test.Add(library, "Library.cs");
        var corrected = Create("", Leaf, Fails + $" private static {expected} Read() => new(\"a\");", import);
        corrected.Add(library, "Library.cs");

        // act
        var issue = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        AssertHidden(issue, expected);
        await AssertSilent(corrected);
    }

    [Fact]
    public async Task Analyze_Should_AcceptAnAliasWithAnotherName_When_TheStepUsesTheHiddenType()
    {
        // arrange
        var test = Create(
            Record,
            Wrapper,
            "private IStep<ShopError> Execute() => Next.Map(text => new ShopError(text));",
            "using ShopError = Shop.Error;");

        // act & assert
        await AssertSilent(test);
    }

    [Theory]
    [InlineData("public int Error => 1;", "Ok(Error)", "Ok(base.Error)", "CS0119")]
    [InlineData("public const int Error = 1;", "Ok(Error)", "Ok(global::Shop.Settings.Error)", "CS0119")]
    [InlineData(
        "public sealed record Error(int Id);",
        "Ok(new Error(1).Id)",
        "Ok(new global::Shop.Settings.Error(1).Id)",
        "CS1729")]
    public async Task Analyze_Should_NameTheHiddenMember_When_TheBaseRecordDeclaresError(
        string member,
        string used,
        string corrected,
        string compilerError)
    {
        // arrange
        var type = $"public abstract record Settings {{ {member} }}";
        const string members = "private Result<int> Execute() => Id > 0 ? {0} : Flow.Error(new Rejected(Id));";
        var test = Create(type, "ReadError(int Id) : Settings", members.Replace("{0}", used, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(compilerError, CompilerErrors(run));
        var replacement = corrected.Contains("base.", StringComparison.Ordinal)
            ? "base.Error"
            : "global::Shop.Settings.Error";
        // The C# error can also leave the outcome of the leaf unclear (FOAM301).
        AssertHidden(Assert.Single(await run.AnalyzeAsync(), issue => issue.Id != "FOAM301"), replacement);
        var repaired = Create(
                type,
                "ReadError(int Id) : Settings",
                members.Replace("{0}", corrected, StringComparison.Ordinal))
            .Run();
        Assert.Empty(CompilerErrors(repaired));
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    // The step has no generated Error type.
    [InlineData(Record, "ReadError(int Id)", "private Result<Error> Execute() => Ok(new Error(Id.ToString()));")]
    [InlineData(
        Record,
        "ReadError<T>(IStep<T> Next)",
        "private IStep<T> Execute() => Next; private static Error Read() => new(\"a\");")]
    [InlineData(
        Record,
        "ReadError(int Id)",
        "private Result<int> Execute() => Ok(new Error(Id).Id); private sealed record Error(int Id);")]
    // The code means the generated type.
    [InlineData(Record, Leaf, Fails + " private static int Read(ReadError.Error value) => 1;")]
    [InlineData("", Leaf, Fails + " private static int Read(Error value) => 1;")]
    // C# does not find the generated type.
    [InlineData(Record, Leaf, "private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Rejected(Id));")]
    [InlineData(
        "public sealed record Error<T>(T Value);",
        Leaf,
        Fails + " private static Error<int> Read() => new(1);")]
    [InlineData(
        "public sealed class ErrorAttribute : System.Attribute;",
        Leaf,
        Fails + " [Error] public int Limit => 1;")]
    [InlineData(
        Record,
        Leaf,
        Fails + " private static int Read(Wrapped<int> value) { var Error = value; return Error.Value; }")]
    public async Task Analyze_Should_StaySilent_When_TheGeneratedTypeHidesNothing(
        string type,
        string declaration,
        string members)
    {
        // arrange
        var test = Create(type, declaration, members);

        // act & assert
        await AssertSilent(test);
    }

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CodeOutsideTheStepUsesTheName()
    {
        // arrange
        var test = Create(Record, Leaf, Fails);
        test.Add(
            """
            namespace Shop;

            [Mark(typeof(Error))]
            public static class Reader
            {
                public static Error Read() => new("a");

                public static bool Matches(ReadError.Error value) => value is Rejected;
            }
            """,
            "Reader.cs");

        // act & assert
        await AssertSilent(test);
    }

    [Fact]
    public async Task Analyze_Should_NameTheHiddenType_When_TheStepIsARecordStruct()
    {
        // arrange
        var test = Create(
            Record,
            Leaf,
            $$"""
            {{Fails}}
            }

            [Step]
            public readonly partial record struct ReadValue(int Id)
            {
                {{Fails}}
                private static Error Read() => new("a");
            """);

        // act
        var issue = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        AssertHidden(issue, "global::Shop.Error");
        Assert.StartsWith(
            "'Error' in 'ReadValue' names the generated type 'ReadValue.Error', not 'global::Shop.Error'.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportThePart_When_AnotherFileOfTheStepUsesTheName()
    {
        // arrange
        var test = Create(Record, Leaf, Fails);
        test.Add(
            """
            namespace Shop;

            public sealed partial record ReadError
            {
                private static Error Read() => new("a");
            }
            """,
            "ReadError.Helpers.cs");

        // act
        var issue = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        AssertHidden(issue, "global::Shop.Error");
        Assert.Equal("ReadError.Helpers.cs", issue.Location.SourceTree!.FilePath);
    }

    private static CompilationTest Create(string type, string declaration, string members, string import = "")
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.Steps;
            {{import}}

            namespace Shop;

            {{type}}

            [Step]
            public sealed partial record Check(int Id)
            {
                private Result<Unit> Execute() => Id > 0 ? Ok() : Flow.Error(new Rejected(Id));
            }

            [Step]
            public sealed partial record {{declaration}}
            {
                {{members}}
            }
            """);
        test.Add(Shared, "Shared.cs");
        return test;
    }

    private static string CompilerErrors(RunResult run)
        => string.Join(
            ",",
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(static diagnostic => diagnostic.Id)
                .Distinct());

    private static void AssertHidden(Diagnostic issue, string expected)
    {
        Assert.Equal("FOAM107", issue.Id);
        Assert.Equal(
            "Error",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.Contains($"not '{expected}'.", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Contains($"Write '{expected}'", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(expected, issue.Properties["foam.fix"]);
    }

    private static async Task AssertSilent(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }
}
