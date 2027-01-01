using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class PrivateMethodUsageTests
{
    private const string Header = """
        using System;
        using System.Linq;
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        public sealed class Checked;
        public sealed record Missing;
        [Step] public sealed partial record Read(int Id) { private int Execute() => Id; }
        [Step] public sealed partial record Write([Requires<Checked>] int Id) { private int Execute() => Id; }
        public static class Elsewhere
        {
            public static IStep<int> Load() => Ok(1);
            public static IStep<int> OrderBy(this IStep<int> step, Func<int, int> key) => step;
        }

        """;

    private const string Cycle =
        "'Shop.Run.Load' calls itself. Foam puts the body of a private method at its call. "
        + "Make it a '[Step]' record.";
    private const string OutsidePlan =
        "'Shop.Run.Load' runs only as part of a plan. "
        + "Call it in 'Execute' or in another private method that returns 'IStep<T>'.";
    private const string StepInput =
        "'Shop.Run.Load' takes the step 'work'. A private method takes only values. "
        + "Declare a wrapper as a '[Step]' record.";

    [Theory]
    [InlineData("private IStep<int> Load() => Load();", "Load()", "Load", Cycle)]
    [InlineData("private IStep<int> Load() => Next(); private IStep<int> Next() => Load();", "Load()", "Load", Cycle)]
    [InlineData("private IStep<int> Load<T>() => Load<T>();", "Load<int>()", "Load", Cycle)]
    [InlineData("private IStep<int> Load<T>() => Load<(T, int)>();", "Load<int>()", "Load", Cycle)]
    [InlineData(
        "private IStep<int> Load<T>() => Next<T>(); private IStep<int> Next<T>() => Load<(T, int)>();",
        "Load<int>()",
        "Load",
        Cycle)]
    [InlineData(
        "private IStep<int> Load<T>(in T id) => Ok(Id);",
        "Load(Id).Then(_ => Load(\"another construction\"))",
        "Load",
        "'Shop.Run.Load' takes 'id' by reference. Take it by value.")]
    [InlineData(
        "private IStep<int> Load<T>() => Ok(Id); private IStep<int> Load() => Ok(Id);",
        "Load<int>().Then(_ => Load<string>()).Then(_ => Load())",
        "Load",
        "'Shop.Run' has another member named 'Load'. Give the method its own name.")]
    [InlineData(
        "private IStep<int> Load<T>() => new Write(Id);",
        "(this with { Id = 2 }).Load<int>()",
        "Execute",
        "'Shop.Run.Load' can run only on the current instance. Call it on 'this' or declare a '[Step]' record.")]
    [InlineData(
        "private IStep<int> Forward<T>() => (this with { Id = 2 }).Load<T>(); "
            + "private IStep<int> Load<T>() => new Write(Id);",
        "Forward<int>().Then(_ => Forward<string>())",
        "Forward",
        "'Shop.Run.Load' can run only on the current instance. Call it on 'this' or declare a '[Step]' record.")]
    [InlineData(
        "private IStep<T> Load<T>(T value) => Ok(value);",
        "new Read(Id).Map(n => Load(n).GetHashCode()).Map(_ => Id)",
        "Execute",
        OutsidePlan)]
    [InlineData(
        "private IStep<int> Load() => new Run(Id);",
        "Load()",
        "Load",
        "'Shop.Run.Load' calls its own operation. To recurse, call 'Shop.Run' in 'Execute'.")]
    [InlineData("private IStep<int> Load(IStep<int> work) => work;", "Load(Ok(Id))", "Load", StepInput)]
    [InlineData("private IStep<int> Load(Read work) => work;", "Load(new Read(Id))", "Load", StepInput)]
    [InlineData(
        "private IStep<int> Load(in int id) => Ok(id);",
        "Load(Id)",
        "Load",
        "'Shop.Run.Load' takes 'id' by reference. Take it by value.")]
    [InlineData(
        "private IStep<int> Load() => Ok(Id); private IStep<int> Load(int id) => Ok(id);",
        "Load().Then(n => Load(n))",
        "Load",
        "'Shop.Run' has another member named 'Load'. Give the method its own name.")]
    [InlineData(
        "private IStep<int> RunAsync() => Ok(Id);",
        "RunAsync()",
        "RunAsync",
        "'Shop.Run.RunAsync' uses a name reserved by Foam. Give the method its own name.")]
    [InlineData(
        "private IStep<int> Load() => new Write(Id);",
        "(this with { Id = 2 }).Load()",
        "Execute",
        "'Shop.Run.Load' can run only on the current instance. Call it on 'this' or declare a '[Step]' record.")]
    [InlineData(
        "private IStep<int> Load() => Ok(Id);",
        "new Read(Id).Map(_ => Load().GetHashCode()).Map(_ => Id)",
        "Execute",
        OutsidePlan)]
    [InlineData("private IStep<int> Load() => Ok(Id); private object Make() => Load();", "Load()", "Make", OutsidePlan)]
    [InlineData(
        "private IStep<int> Load(in int id) => Ok(id);",
        "new Read(Id).Map(n => Load(n).GetHashCode()).Map(_ => Id)",
        "Execute",
        OutsidePlan)]
    public async Task Analyze_Should_ReportOnePrivateMethodError_When_APlanUsesTheWrongForm(
        string members,
        string body,
        string member,
        string message)
    {
        // arrange
        var test = Create(members, $"=> {body};");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM231", member), (issue.Id, issue.Member));
        Assert.Equal(message + " " + Help("FOAM231"), issue.Message);
    }

    [Theory]
    [InlineData("Ok(Id).Then(Load)")]
    [InlineData("Ok(Id).Then(Load<int>)")]
    public async Task Analyze_Should_AcceptAThenMethodGroup_When_ItIsAGenericPrivatePlan(string body)
    {
        // arrange
        var test = Create("private IStep<T> Load<T>(T value) => Ok(value);", $"=> {body};");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Empty(issues);
    }

    [Fact]
    public async Task Analyze_Should_AcceptATypeParameter_When_TheArgumentTypeIsAStep()
    {
        // arrange
        var test = Create("private IStep<int> Load<T>(T value) => Ok(Id);", "=> Load<IStep<int>>(default!);");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Empty(issues);
    }

    [Fact]
    public async Task Analyze_Should_ReportTheCall_When_ATypeArgumentCannotBeInferred()
    {
        // arrange
        var test = Create("private IStep<int> Load<T>() => Ok(Id);", "=> Load();");

        // act
        var issues = await Analyze(test, allowAuthoredErrors: true);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM231", "Execute", "Load()"), (issue.Id, issue.Member, issue.Text));
        Assert.Equal(
            "Foam cannot determine the type arguments for 'Shop.Run.Load'. Write the type arguments at the call. "
                + Help("FOAM231"),
            issue.Message);
    }

    [Theory]
    [InlineData("Child", false)]
    [InlineData("Child.Map(value => value)", false)]
    [InlineData("Child", true)]
    public async Task Analyze_Should_ReportTheChildUse_When_AWrapperHidesItInAPrivateMethod(string body, bool generic)
    {
        // arrange
        var call = generic ? "Load<int>().Then(_ => Load<string>())" : "Load()";
        var name = generic ? "Load<TValue>" : "Load";
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Wrap<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => {{call}};
                    private IStep<T> {{name}}() => {{body}};
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM231", "Load", "Child"), (issue.Id, issue.Member, issue.Text));
    }

    [Theory]
    [InlineData("=> default(IStep<int>)!;", "FOAM201")]
    [InlineData("=> new Read(Id).Map(n => (object)new Read(n)).Map(_ => Id);", "FOAM205")]
    [InlineData("{ int value = Id; return Ok(value); }", "FOAM211")]
    [InlineData("=> Elsewhere.Load();", "FOAM212")]
    [InlineData("=> Work; private dynamic Work => Id;", "FOAM213")]
    [InlineData("=> new Keep<int>(Stored); private IStep<int> Stored => Ok(Id);", "FOAM214")]
    [InlineData("=>\n#if UNDEFINED\nOk(0)\n#else\nOk(1)\n#endif\n;", "FOAM217")]
    [InlineData("=> from n in new Read(Id) orderby n select n;", "FOAM219")]
    [InlineData("=> Ok(new[] { Id }.Select(n => new Read(n)).Count());", "FOAM220")]
    [InlineData("=> new Read(Id).Do(n => new Read(n));", "FOAM208")]
    [InlineData("=> new System.Collections.Generic.List<int> { Id }.ForEach(n => new Read(n));", "FOAM221")]
    public async Task Analyze_Should_ReportOnlyTheOrigin_When_APlanCallsARejectedMethodTwice(string body, string id)
    {
        // arrange
        var test = Create("private IStep<int> Load() " + body, "=> Load().Then(_ => Load());");
        test.Add(
            """
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Keep<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            """,
            "Wrapper.cs");

        if (id == "FOAM213")
        {
            test.AddReference(
                MetadataReference.CreateFromFile(
                    typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        }

        // act
        var issues = await Analyze(test, allowAuthoredErrors: id == "FOAM221");

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal((id, "Load"), (issue.Id, issue.Member));
    }

    [Theory]
    [InlineData("from n in new Read(Id) let r = n > 0 ? Find(n) : Find(0) select n", "FOAM205")]
    [InlineData("new Read(Id).Map(n => n > 0 ? Find(n) : Find(0)).Map(_ => Id)", "FOAM205")]
    [InlineData("new Read(Id).Map(n => Find(n).IsOk).Map(_ => Id)", "FOAM205")]
    [InlineData("new Read(Id).Do(Check)", "FOAM206")]
    [InlineData("new Read(Id).Then(Check).Map(_ => Id)", "FOAM206")]
    [InlineData("Elsewhere.Load().Do(Check)", "FOAM206,FOAM212")]
    [InlineData("new Read(Id).Map(n => Find(n).IsOk).Then(_ => Elsewhere.Load())", "FOAM205,FOAM212")]
    [InlineData("new Read(Id).Map(n => Load().GetHashCode()).Then(_ => Elsewhere.Load())", "FOAM212,FOAM231")]
    [InlineData("new Read(Id).Map(n => n > 0 ? Find(n) : Find(0)).Then(_ => Elsewhere.Load())", "FOAM205,FOAM212")]
    [InlineData(
        "(from n in new Read(Id) let r = n > 0 ? Find(n) : Find(0) select n).Then(_ => Elsewhere.Load())",
        "FOAM205,FOAM212")]
    public async Task Analyze_Should_NotRepeatAResultUseError_When_APlanUsesAHelperIncorrectly(string body, string ids)
    {
        // arrange
        var test = Create(
            """
            private Result<int> Find(int n) => n < 0 ? Error(new Missing()) : Ok(n);
            private Result<Unit> Check(int n) => n < 0 ? Error(new Missing()) : Ok();
            private IStep<int> Load() => Ok(Id);
            """,
            $"=> {body};");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal(ids.Split(','), issues.Select(static issue => issue.Id));
        Assert.All(
            issues.Where(static issue => issue.Id == "FOAM206"),
            static issue =>
                Assert.Equal(
                    "'Shop.Run' passes the private result method 'Check' as a method group. "
                        + "Pass a lambda that calls the method. "
                        + Help("FOAM206"),
                    issue.Message));
        Assert.All(
            issues.Where(static issue => issue.Id == "FOAM205"),
            static issue =>
                Assert.EndsWith(
                    "Use 'from' or 'Then' to continue with the value or propagate the error. " + Help("FOAM205"),
                    issue.Message,
                    StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Find(Id).IsOk", "FOAM205", "FOAM211")]
    [InlineData("Load().GetHashCode() != 0", "FOAM211", "FOAM231")]
    public async Task Analyze_Should_StillReportTheDataUse_When_StatementsRejectThePlan(
        string expression,
        string first,
        string second)
    {
        // arrange
        var test = Create(
            """
            private Result<int> Find(int n) => Ok(n);
            private IStep<int> Load() => Ok(Id);
            """,
            $"{{ var found = {expression}; return Ok(found ? 1 : 0); }}");

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Equal([first, second], issues.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("", "=> Id > 0 ? Ok(new Run(Id - 1)) : Ok(0);")]
    [InlineData(
        """
            private Result<int> Load() => Load(Id);
            private Result<int> Load(int n) => n > 0 ? Load(n - 1) : Ok(n);
            public Result<int> RunPlainCode() => Load();
            """,
        "=> Load();")]
    public async Task Analyze_Should_AllowRecursion_When_ItIsNotAPrivateCompositionCycle(string members, string body)
    {
        // arrange
        var test = Create(members, body);

        // act
        var issues = await Analyze(test);

        // assert
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("private IStep<int> Load([Requires<Checked>] int id) => Ok(id);")]
    [InlineData("[return: Ensures<Checked>] private IStep<int> Load(int id) => Ok(id);")]
    [InlineData("private Result<int> Load([Proves<Checked>] int id) => Ok(id);")]
    public async Task Analyze_Should_ReportOnlyTheAttribute_When_APrivateMethodDeclaresACondition(string members)
    {
        // arrange
        var test = Create(members, "=> Load(Id);");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM405", "Load"), (issue.Id, issue.Member));
    }

    [Theory]
    [InlineData("public IStep<int> Load() => Ok(Id);", "Load()")]
    [InlineData("public Result<int> Load() => Ok(Id);", "Load()")]
    [InlineData("", "Elsewhere.Load()")]
    public async Task Analyze_Should_ExplainTheAllowedForms_When_AHelperIsNotPrivateToTheOperation(
        string members,
        string expression)
    {
        // arrange
        var test = Create(members, $"=> {expression};");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM212", issue.Id);
        Assert.Contains(
            "Make it a private method of this record, or a '[Step]' record.",
            issue.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_NameTheMethod_When_AnExternResultMethodHasNoBody()
    {
        // arrange
        var test = Create(
            """
            [System.Runtime.InteropServices.DllImport("lookup")]
            private static extern Result<int> Find(int id);
            """,
            "=> Find(Id);");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM206", "Find", "Find"), (issue.Id, issue.Member, issue.Text));
        Assert.Equal(
            "The private result method 'Find' has no body for Foam to read. "
                + "Return 'Ok(value)' for success or 'Error(error)' with the concrete error for failure. "
                + Help("FOAM206"),
            issue.Message);
    }

    [Theory]
    [InlineData("new Write(Id)", "Write")]
    [InlineData("(new Write(Id), 1)", "(Write, int)")]
    public async Task Analyze_Should_NameTheRequiredCondition_When_AResultMethodReturnsAGuardedStep(
        string payload,
        string type)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<{{type}}> Execute() => Find();
                    private Result<{{type}}> Find() => Ok<{{type}}>({{payload}});
                }
                """,
            withImplementationOutput: true);

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM205", "Find", "new Write(Id)"), (issue.Id, issue.Member, issue.Text));
        Assert.Equal(
            "'new Write(Id)' creates an unexecuted step in 'Shop.Run'. The step requires 'Shop.Checked'. "
                + "Foam cannot check a step's conditions inside a value. "
                + "Run the step with 'from' or 'Then' and pass on its returned value instead. "
                + Help("FOAM205"),
            issue.Message);
    }

    [Fact]
    public async Task Analyze_Should_NameTheCallFile_When_AProofIsMissingInAnotherPartialFile()
    {
        // arrange
        var test = Create("", "=> Load();");
        test.Add(
            """
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Approve(int Id)
            {
                [return: Proves<Checked>]
                private int Execute() => Id;
            }
            public sealed partial record Run
            {
                private IStep<int> Load() => new Write(Id);
            }
            """,
            "Helper.cs");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM401", "Load", "Id"), (issue.Id, issue.Member, issue.Text));
        Assert.Contains("Load() at Steps.cs, line", issue.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportTheLimitOnce_When_APlanExpandsTooManyPrivateCalls(bool generic)
    {
        // arrange
        var parameter = generic ? "<T>" : "";
        var left = generic ? "<(T, int)>" : "";
        var right = generic ? "<(T, string)>" : "";
        var members = string.Join(
            '\n',
            Enumerable
                .Range(1, 14)
                .Select(n =>
                    n == 14
                        ? $"private IStep<int> Pass14{parameter}() => Ok(Id);"
                        : $"private IStep<int> Pass{n}{parameter}() => Pass{n + 1}{left}()"
                            + $".Then(_ => Pass{n + 1}{right}());"
                ));
        var test = Create(members, generic ? "=> Pass1<int>();" : "=> Pass1();");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM218", issue.Id);
        Assert.Contains("8192", issue.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_ReportTheLimitOnce_When_APlanWalkStopsInAPrivateMethod()
    {
        // arrange
        var expression =
            string.Concat(Enumerable.Repeat("Id == 0 ? ", 130))
            + "Ok(Id)"
            + string.Concat(Enumerable.Repeat(" : Ok(1)", 130));
        var test = Create($"private IStep<int> Load() => {expression};", "=> Load();");

        // act
        var issues = await Analyze(test);

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM218", "Load"), (issue.Id, issue.Member));
    }

    private static string Help(string id)
        => $"See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} "
        + $"or docs/diagnostics/{id.ToLowerInvariant()}.md in the Foam package.";

    private static CompilationTest Create(string members, string body)
        => new(
            Header
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() {{body}}
                    {{members}}
                }
                """,
            withImplementationOutput: true);

    private static async Task<(string Id, string Member, string Text, string Message)[]> Analyze(
        CompilationTest test,
        bool allowAuthoredErrors = false)
    {
        var run = test.Run(allowAuthoredErrors);
        var token = TestContext.Current.CancellationToken;
        var issues = await run.AnalyzeAsync();
        Assert.Empty(
            run.Output.GetDiagnostics(token)
                .Where(issue =>
                    issue.Severity == DiagnosticSeverity.Error
                    && (
                        !allowAuthoredErrors
                        || issue.Location.SourceTree is not { } tree
                        || !run.Input.SyntaxTrees.Contains(tree))
                ));
        return issues
            .Select(issue =>
            {
                var path = issue.Location.GetLineSpan().Path;
                var tree = run.Input.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == path);
                var span = issue.Location.SourceSpan;
                var node = tree?.GetRoot(token).FindNode(span, getInnermostNodeForTie: true);
                return (
                    issue.Id,
                    node?.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText ?? "",
                    tree?.GetText(token).ToString(span) ?? "",
                    issue.GetMessage());
            })
            .OrderBy(static issue => issue.Id, StringComparer.Ordinal)
            .ToArray();
    }
}
