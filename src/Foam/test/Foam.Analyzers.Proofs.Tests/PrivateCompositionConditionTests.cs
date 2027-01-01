using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class PrivateCompositionConditionTests
{
    private const string Steps = """
        using Foam;
        using static Foam.Flow;

        namespace Example;

        public sealed record Item(int Id);
        public sealed record Denied;
        public sealed record Rejected;
        public sealed class Allowed;
        public sealed class Scope;

        public static partial class Items
        {
            [Step]
            public sealed partial record Check([Ensures<Allowed>] Item Item)
            {
                private IStep<Unit> Execute() => MayWrite(Item) ? Ok() : Error(new Denied());
                private static bool MayWrite([Proves<Allowed>] Item item) => item.Id > 0;
            }

            [Step]
            public sealed partial record Answer([Proves<Allowed>(When = true)] Item Item)
            {
                private bool Execute() => Item.Id > 0;
            }

            [Step]
            public sealed partial record Load(int Id)
            {
                [return: Proves<Allowed>]
                private Item Execute() => new(Id);
            }

            [Step]
            public sealed partial record Write([Requires<Allowed>] Item Item)
            {
                private int Execute() => Item.Id;
            }

            [Step, Requires<Scope>]
            public sealed partial record ScopedWrite(int Id)
            {
                private int Execute() => Id;
            }

            [Step]
            public sealed partial record ReadScope(int Id)
            {
                private async System.Threading.Tasks.ValueTask<int> Execute([Scoped] Scope scope)
                {
                    await System.Threading.Tasks.Task.Yield();
                    return Id;
                }
            }
        }

        """;

    [Theory]
    [InlineData(
        "Items.Check(Input).Then(_ => Save(Input))",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => Items.Write(Input))")]
    [InlineData(
        "Mark(Input).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark(Item item) => Items.Check(item);",
        "Items.Check(Input).Then(_ => Items.Write(Input))")]
    [InlineData(
        "Load().Then(item => Items.Write(item))",
        "private IStep<Item> Load() => Items.Load(1);",
        "Items.Load(1).Then(item => Items.Write(item))")]
    [InlineData(
        "Items.Check(Session).Then(_ => Save())",
        "private IStep<int> Save() => Items.Write(Session);",
        "Items.Check(Session).Then(_ => Items.Write(Session))")]
    [InlineData(
        "Mark().Then(_ => Items.Write(Session))",
        "private IStep<Unit> Mark() => Items.Check(Session);",
        "Items.Check(Session).Then(_ => Items.Write(Session))")]
    [InlineData(
        "Items.Check(Input).Then(_ => Save(Input))",
        "private IStep<int> Save(Item item) => Write(item); private IStep<int> Write(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => Items.Write(Input))")]
    [InlineData(
        "Items.Load(1).Then(Save)",
        "private static IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Load(1).Then(item => Items.Write(item))")]
    [InlineData(
        "Load().Then(ok => ok ? Ok(Items.Write(Input)) : Ok(0))",
        "private IStep<bool> Load() => Items.Answer(Input);",
        "Items.Answer(Input).Then(ok => ok ? Ok(Items.Write(Input)) : Ok(0))")]
    [InlineData(
        "Load().Then(ok => ok ? Ok(Items.Write(Input)) : Ok(0))",
        "private IStep<bool> Load() => from x in Ok(0) let ok = AllowedToWrite(Input) select ok;",
        "(from x in Ok(0) let ok = AllowedToWrite(Input) select ok)"
            + ".Then(ok => ok ? Ok(Items.Write(Input)) : Ok(0))")]
    [InlineData(
        "from x in Ok(0) let ok = AllowedToWrite(Input) select WriteIfAllowed(ok)",
        "private IStep<int> WriteIfAllowed(bool yes) => yes ? Ok(Items.Write(Input)) : Ok(0);",
        "from x in Ok(0) let ok = AllowedToWrite(Input) select ok ? Ok(Items.Write(Input)) : Ok(0)")]
    [InlineData(
        "Mark().MapError(_ => new Rejected()).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark() => Items.Check(Input);",
        "Items.Check(Input).MapError(_ => new Rejected()).Then(_ => Items.Write(Input))")]
    [InlineData(
        "Mark().OrElse(_ => Ok()).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark() => Items.Check(Input);",
        "Items.Check(Input).OrElse(_ => Ok()).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "(Flag ? Ok(Mark()) : Ok()).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark() => Items.Check(Input);",
        "(Flag ? Ok(Items.Check(Input)) : Ok()).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "(Flag switch { true => Ok(Mark()), _ => Ok() }).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark() => Items.Check(Input);",
        "(Flag switch { true => Ok(Items.Check(Input)), _ => Ok() }).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "Mark(Other).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark(Item item) => Items.Check(item);",
        "Items.Check(Other).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "Items.Check(Input).Then(_ => Save(Pick(Input)))",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => Items.Write(Pick(Input)))",
        "FOAM401")]
    [InlineData(
        "Items.Check(Input).Then(_ => Save(Input with { }))",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => Items.Write(Input with { }))",
        "FOAM401")]
    [InlineData(
        "WhenAll(Mark(Input), Ok(1)).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark(Item item) => Items.Check(item);",
        "WhenAll(Items.Check(Input), Ok(1)).Then(_ => Items.Write(Input))")]
    [InlineData(
        "WhenAll(Mark(Input), Items.Write(Input)).Map((_, value) => value)",
        "private IStep<Unit> Mark(Item item) => Items.Check(item);",
        "WhenAll(Items.Check(Input), Items.Write(Input)).Map((_, value) => value)",
        "FOAM401")]
    [InlineData(
        "Items.Check(Input).Then(_ => ForEach(new[] { 1 }, id => Save(Input))).Map(values => values[0])",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => ForEach(new[] { 1 }, id => Items.Write(Input))).Map(values => values[0])")]
    [InlineData(
        "ForEach(new[] { 1 }, id => Mark(Input)).Then(_ => Items.Write(Input))",
        "private IStep<Unit> Mark(Item item) => Items.Check(item);",
        "ForEach(new[] { 1 }, id => Items.Check(Input)).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "Items.Check(Input).Then(_ => Save(Input)).Then(_ => Save(Other))",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Items.Check(Input).Then(_ => Items.Write(Input)).Then(_ => Items.Write(Other))",
        "FOAM401",
        "Save(Other)")]
    [InlineData(
        "Provide(Save(Input), new Scope())",
        "private IStep<int> Save(Item item) => Items.ScopedWrite(item.Id);",
        "Provide(Items.ScopedWrite(Input.Id), new Scope())")]
    [InlineData(
        "Save(Input)",
        "private IStep<int> Save(Item item) => Items.ScopedWrite(item.Id);",
        "Items.ScopedWrite(Input.Id)",
        "FOAM501")]
    [InlineData(
        "Provide(Save(Input), new Scope())",
        "private IStep<int> Save(Item item) => Items.ReadScope(item.Id);",
        "Provide(Items.ReadScope(Input.Id), new Scope())")]
    [InlineData(
        "Provide(WhenAll(Save(Input), Save(Other)).Map((left, right) => left + right), new Scope())",
        "private IStep<int> Save(Item item) => Items.ReadScope(item.Id);",
        "Provide(WhenAll(Items.ReadScope(Input.Id), Items.ReadScope(Other.Id))"
            + ".Map((left, right) => left + right), new Scope())",
        "FOAM512")]
    [InlineData(
        "Provide(Save(Input), new Scope()).Then(_ => Save(Other))",
        "private IStep<int> Save(Item item) => Items.ScopedWrite(item.Id);",
        "Provide(Items.ScopedWrite(Input.Id), new Scope()).Then(_ => Items.ScopedWrite(Other.Id))",
        "FOAM501")]
    [InlineData(
        "MarkThenFail().OrElse(_ => Ok()).Then(_ => Items.Write(Input))",
        "private IStep<Unit> MarkThenFail() => Items.Check(Input).Then(_ => Flag ? Ok() : Error(new Rejected()));",
        "Items.Check(Input).Then(_ => Flag ? Ok() : Error(new Rejected()))"
            + ".OrElse(_ => Ok()).Then(_ => Items.Write(Input))",
        "FOAM401")]
    [InlineData(
        "Ok(1).OrElse(_ => Save(Input))",
        "private IStep<int> Save(Item item) => Items.Write(item);",
        "Ok(1).OrElse(_ => Items.Write(Input))",
        "FOAM401,FOAM309")]
    public async Task Analyze_Should_MatchInlineDiagnostics_When_ThePlanRunsAPrivateMethod(
        string call,
        string members,
        string inline,
        string? expected = null,
        string? uncheckedCall = null)
    {
        // arrange
        var direct = Create(inline);
        var throughMethod = Create(call, members);
        var expectedIds = expected?.Split(',') ?? [];
        Array.Sort(expectedIds, StringComparer.Ordinal);

        // act
        var directRun = direct.Run();
        var methodRun = throughMethod.Run();
        var directDiagnostics = await directRun.AnalyzeAsync();
        var methodDiagnostics = await methodRun.AnalyzeAsync();

        // assert
        Assert.Equal(expectedIds, Ids(directDiagnostics));
        if (expected is null)
        {
            Assert.Empty(methodDiagnostics);
            directRun.AssertValid();
            methodRun.AssertValid();
        }
        else
        {
            Assert.Equal(Ids(directDiagnostics), Ids(methodDiagnostics));
        }
        if (uncheckedCall is not null)
        {
            var diagnostic = Assert.Single(methodDiagnostics);
            Assert.Equal("item", SourceText(methodRun, diagnostic.Location));
            Assert.Equal(uncheckedCall, SourceText(methodRun, Assert.Single(diagnostic.AdditionalLocations)));
        }
    }

    [Fact]
    public async Task Analyze_Should_RejectTheProof_When_TheFinalBindingOfAPrivateAnswerLosesIt()
    {
        // arrange
        const string proof = "private static bool Permit([Proves<Allowed>] Item item, object mode) => item.Id > 0;";
        const string answer = "from x in Ok(0) let ok = Permit(Input, 1) select ok";
        const string check = ".Then(ok => ok ? Ok(Items.Write(Input)) : Ok(0))";
        var direct = Create($"({answer}){check}", proof).Run();
        var called = Create($"Load(){check}", $"private IStep<bool> Load() => {answer}; {proof}").Run();
        var generated = CSharpSyntaxTree.ParseText(
            "namespace Example; public sealed partial record Operation"
                + " { private static bool Permit(Item item, int mode) => false; }",
            (CSharpParseOptions)called.Input.SyntaxTrees.Single().Options,
            "Final.g.cs",
            cancellationToken: TestContext.Current.CancellationToken);

        // act
        var directDiagnostics = await (direct with { Output = direct.Output.AddSyntaxTrees(generated) }).AnalyzeAsync();
        var calledDiagnostics = await (called with { Output = called.Output.AddSyntaxTrees(generated) }).AnalyzeAsync();

        // assert
        Assert.Empty(called.GeneratorDiagnostics);
        Assert.Equal(["FOAM206"], Ids(directDiagnostics));
        Assert.Equal(Ids(directDiagnostics), Ids(calledDiagnostics));
    }

    [Theory]
    [InlineData("Ok(0).Map(_ => Items.Write(Input)).Map(_ => 0)", "FOAM205")]
    [InlineData("Ok(new IStep<int>[] { Items.Write(Input) }).Map(_ => 0)", "FOAM205")]
    [InlineData("Items.Check(Input).MapError(_ => Items.Write(Input)).Map(_ => 0)", "FOAM307")]
    public async Task Analyze_Should_RejectTheGuardedStep_When_APrivateBodyUsesItAsData(string body, string expected)
    {
        // arrange
        var inline = Create(body);
        var called = Create("Save()", $"private IStep<int> Save() => {body};");

        // act
        var inlineDiagnostics = await inline.Run().AnalyzeAsync();
        var calledDiagnostics = await called.Run().AnalyzeAsync();

        // assert
        Assert.Contains(inlineDiagnostics, diagnostic => diagnostic.Id == expected);
        Assert.Equal(Ids(inlineDiagnostics), Ids(calledDiagnostics));
    }

    [Fact]
    public async Task Analyze_Should_RejectAGuardedValue_When_APrivateMethodIsNotPartOfAnyPlan()
    {
        // arrange
        var direct = Create("Ok(0)", "internal IStep<int> OutsideThePlan() => Items.Write(Input);");
        var called = Create("Ok(0)", "private IStep<int> OutsideThePlan() => Items.Write(Input);");

        // act
        var inlineDiagnostics = await direct.Run().AnalyzeAsync();
        var methodDiagnostics = await called.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM410"], Ids(inlineDiagnostics));
        Assert.Equal(Ids(inlineDiagnostics), Ids(methodDiagnostics));
    }

    [Fact]
    public async Task Analyze_Should_ReportOneDiagnostic_When_TwoCallsMissTheSameBodyRequirement()
    {
        // arrange
        const string step = "private IStep<int> Save(Item item) => Items.Write(item);";
        var direct = Create("Items.Write(Input).Then(_ => Items.Write(Other))");
        var called = Create("Save(Input).Then(_ => Save(Other))", step);

        // act
        var inlineDiagnostics = await direct.Run().AnalyzeAsync();
        var calledDiagnostics = await called.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM401", "FOAM401"], Ids(inlineDiagnostics));
        Assert.Equal(["FOAM401"], Ids(calledDiagnostics));
    }

    [Fact]
    public async Task Analyze_Should_KeepTheUnverifiedRequirement_When_LoweringRejectsTheOnlyCaller()
    {
        // arrange
        const string invalid = ".Then(_ => Ok(Other).Then(item => Ok(0).Map(_ => (item = Input).Id)))";
        var inline = Create("Items.Check(Input).Then(_ => Items.Write(Input))" + invalid);
        var called = Create(
            "Items.Check(Input).Then(_ => Save(Input))" + invalid,
            "private IStep<int> Save(Item item) => Items.Write(item);");

        // act
        var directDiagnostics = await inline.Run().AnalyzeAsync();
        var calledDiagnostics = await called.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM201"], Ids(directDiagnostics));
        Assert.Equal(["FOAM201", "FOAM401"], Ids(calledDiagnostics));
    }

    [Theory]
    [InlineData("[Requires<Allowed>] Item item", "", "Requires")]
    [InlineData("[Proves<Allowed>] Item item", "", "Proves")]
    [InlineData("[Ensures<Allowed>] Item item", "", "Ensures")]
    [InlineData("Item item", "[return: Proves<Allowed>]", "Proves")]
    [InlineData("Item item", "[return: Ensures<Allowed>]", "Ensures")]
    public async Task Analyze_Should_RejectTheAttribute_When_APrivateCompositionDeclaresACondition(
        string parameter,
        string attribute,
        string name)
    {
        // arrange
        var test = Create("Load(Input)", $"{attribute} private IStep<int> Load({parameter}) => Ok(item.Id);");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM405", diagnostic.Id);
        Assert.Equal(
            $"'{name}' has no effect on the private method 'Load'. Foam checks its body at each call. "
                + "Remove the attribute."
                + DiagnosticMessages.Docs("FOAM405"),
            diagnostic.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_RejectTheWrite_When_AProjectionWritesAPrivateParameter()
    {
        // arrange
        var throughMethod = Create(
            "Save(Input)",
            "private IStep<int> Save(Item item) => Ok(0).Map(_ => (item = Other).Id);");
        var direct = Create("Ok(Input).Then(item => Ok(0).Map(_ => (item = Other).Id))");

        // act
        var directDiagnostics = await direct.Run().AnalyzeAsync();
        var methodDiagnostics = await throughMethod.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM201"], Ids(directDiagnostics));
        Assert.Equal(Ids(directDiagnostics), Ids(methodDiagnostics));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Analyze_Should_MatchInlineDiagnostics_When_AStepGroupDefinesAPrivateCondition(
        bool check,
        bool referenced)
    {
        // arrange
        const string group = """
            using Foam;
            using static Foam.Flow;
            namespace Library;
            public sealed record Item(int Id);
            public static partial class Items
            {
                private sealed class Allowed;
                [Step]
                public sealed partial record Check([Ensures<Allowed>] Item Item)
                {
                    private IStep<Unit> Execute() => IsAllowed(Item) ? Ok() : Error(new Denied());
                    private static bool IsAllowed([Proves<Allowed>] Item item) => item.Id > 0;
                }
                [Step]
                public sealed partial record Write([Requires<Allowed>] Item Item)
                {
                    private int Execute() => Item.Id;
                }
            }
            public sealed record Denied;
            """;
        var reference = referenced ? new CompilationTest(group, name: "Library").Run().EmitReference() : null;
        var called = check ? "Items.Check(Input).Then(_ => Save())" : "Save()";
        var inline = check ? "Items.Check(Input).Then(_ => Items.Write(Input))" : "Items.Write(Input)";

        // act
        var methodRun = Caller(called, "private IStep<int> Save() => Items.Write(Input);").Run();
        var directRun = Caller(inline, "").Run();
        var methodDiagnostics = await methodRun.AnalyzeAsync();
        var directDiagnostics = await directRun.AnalyzeAsync();

        // assert
        Assert.Equal(check ? [] : ["FOAM401"], Ids(directDiagnostics));
        Assert.Equal(Ids(directDiagnostics), Ids(methodDiagnostics));
        if (check)
        {
            directRun.AssertValid();
            methodRun.AssertValid();
        }

        CompilationTest Caller(string body, string methods)
        {
            var test = new CompilationTest(
                $$"""
                using Foam;
                using Library;
                [Step] public sealed partial record Operation(Item Input)
                {
                    private IStep<int> Execute() => {{body}};
                    {{methods}}
                }
                """,
                reference: reference);
            if (!referenced)
            {
                test.Add(group, "Group.cs");
            }
            return test;
        }
    }

    [Theory]
    [InlineData("public IStep<int> Leak() => Save(Input);", "Save(Input)")]
    [InlineData("public IStep<int> Leak => Save(Input);", "Save(Input)")]
    [InlineData(
        "public static IStep<int> Leak(Operation operation) => operation.Save(operation.Input);",
        "operation.Save(operation.Input)")]
    [InlineData(
        "public sealed class Nested(Operation operation) { public IStep<int> Leak() => operation.Save(item); }"
            + " private static Item item = new(1);",
        "operation.Save(item)")]
    [InlineData("public IStep<int> Leak(Operation other) => other.Save(Input);", "other.Save(Input)")]
    [InlineData("public IStep<int>? Leak(Operation? other) => other?.Save(Input);", ".Save(Input)")]
    [InlineData("public System.Func<IStep<int>> Leak() => () => Save(Input);", "Save(Input)")]
    [InlineData("public System.Func<Item, IStep<int>> Leak() => Save;", "Save")]
    [InlineData("public object Leak() { var step = Save(Input); return step; }", "Save(Input)")]
    [InlineData("public IStep<int>[] Leak() => [Save(Input)];", "Save(Input)")]
    [InlineData("private IStep<int> Unused() => Save(Input);", "Save(Input)")]
    [InlineData(
        "public void Leak(IStepExecutor executor) => _ = executor.ExecuteAsync<int>(Save(Input), default);",
        "Save(Input)")]
    [InlineData("public Result<object> Leak() => Ok<object>(Save(Input));", "Save(Input)")]
    public async Task Analyze_Should_RejectTheUse_When_APlanMethodIsUsedOutsideAPlan(string member, string site)
    {
        // arrange
        var test = Create(
            "Items.Check(Input).Then(_ => Save(Input))",
            $"private IStep<int> Save(Item item) => Items.Write(item); {member}");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", diagnostic.Id);
        Assert.Equal(site, SourceText(run, diagnostic.Location));
        Assert.StartsWith(
            "'Example.Operation.Save' runs only as part of a plan. "
                + "Call it in 'Execute' or in another private method that returns 'IStep<T>'.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Analyze_Should_RejectTheUse_When_APrivateMethodWouldEscapeItsScope()
    {
        // arrange
        var test = Create(
            "Provide(Work(), new Scope())",
            "private IStep<int> Work() => Items.ScopedWrite(4); public IStep<int> Leak() => Work();");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", diagnostic.Id);
        Assert.Equal("Work()", SourceText(run, diagnostic.Location));
    }

    [Fact]
    public async Task Analyze_Should_RejectTheUse_When_AFieldInitializerCallsTheMethodInAnotherPartialFile()
    {
        // arrange
        var test = Create(
            "Items.Check(Input).Then(_ => Save(Input))",
            "private static IStep<int> Save(Item item) => Items.Write(item);");
        test.Add(
            """
            using Foam;
            namespace Example;
            public sealed partial record Operation
            {
                private static readonly IStep<int> s_leak = Save(new Item(1));
            }
            """,
            "OtherPart.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", diagnostic.Id);
        Assert.Equal("OtherPart.cs", diagnostic.Location.GetLineSpan().Path);
        Assert.Equal("Save(new Item(1))", SourceText(run, diagnostic.Location));
    }

    [Fact]
    public async Task Analyze_Should_AllowTheReference_When_NameofOnlyNamesAPrivatePlanMethod()
    {
        // arrange
        var test = Create(
            "Items.Check(Input).Then(_ => Save(Input))",
            "private IStep<int> Save(Item item) => Items.Write(item); public string Name => nameof(Save);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(".Map(_ => Save(Other)).Map(_ => 0)", "FOAM205")]
    [InlineData(".Map(_ => Save(Other) is null ? 0 : 1)", "FOAM231")]
    [InlineData(".MapError(_ => Save(Other))", "FOAM307")]
    public async Task Analyze_Should_UseTheSpecificDiagnostic_When_ThePlanMisusesTheMethod(string suffix, string id)
    {
        // arrange
        var test = Create(
            "Items.Check(Input).Then(_ => Save(Input))" + suffix,
            "private IStep<int> Save(Item item) => Items.Write(item);");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal([id], Ids(diagnostics));
    }

    [Theory]
    [InlineData("private", ".MapError(_ => new Rejected())", null)]
    [InlineData("internal", ".MapError(_ => new Rejected())", null)]
    [InlineData("private", ".OrElse(_ => Ok(0))", null)]
    [InlineData("private", "", "FOAM222")]
    [InlineData("internal", "", "FOAM222")]
    public async Task Analyze_Should_MatchInlineExposure_When_APrivateMethodReturnsAnError(
        string visibility,
        string handler,
        string? id)
    {
        // arrange
        const string body = "Flag ? Ok(1) : Error(new Hidden())";
        var error = $"{visibility} sealed record Hidden;";
        var direct = Create($"({body}){handler}", error);
        var called = Create($"Part(){handler}", $"{error} private IStep<int> Part() => {body};");

        // act
        var directRun = direct.Run();
        var calledRun = called.Run();
        var directDiagnostics = await directRun.AnalyzeAsync();
        var calledDiagnostics = await calledRun.AnalyzeAsync();

        // assert
        Assert.Equal(id is null ? [] : [id], Ids(directDiagnostics));
        Assert.Equal(Ids(directDiagnostics), Ids(calledDiagnostics));
        if (id is null)
        {
            directRun.AssertValid();
            calledRun.AssertValid();
        }
    }

    [Fact]
    public async Task Analyze_Should_AcceptAHiddenError_When_AnotherPrivateMethodMapsIt()
    {
        // arrange
        var test = Create(
            "Render()",
            """
            private sealed record Hidden;
            private IStep<int> Part() => Flag ? Ok(1) : Error(new Hidden());
            private IStep<int> Render() => Part().MapError(_ => new Rejected());
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("Part()", "Ok(1).OrElse(_ => Ok(0))", "FOAM309")]
    [InlineData("Part().Then(_ => Part())", "Ok(1).OrElse(_ => Ok(0))", "FOAM309")]
    [InlineData("Part()", "Error(new { Value = 1 })", "FOAM302")]
    [InlineData("Part().Then(_ => checked(Items.Write(Input)))", "Ok(1).OrElse(_ => Ok(0))", "FOAM309")]
    public async Task Analyze_Should_ReportABodyDiagnosticOnce_When_APlanReferencesTheBody(
        string plan,
        string body,
        string id)
    {
        // arrange
        var test = Create(plan, $"private IStep<int> Part() => {body};");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Single(diagnostics, diagnostic => diagnostic.Id == id);
    }

    [Theory]
    [InlineData("OrElse(error => error switch { Denied => Ok(0) })", false)]
    [InlineData("OrElse(error => error switch { Denied => Ok(0) })", true)]
    [InlineData("MapError(error => error switch { Denied => new Rejected() })", false)]
    [InlineData("MapError(error => error switch { Denied => new Rejected() })", true)]
    public async Task Analyze_Should_ReportEachMissingArmOnce_When_TheHandlerIsInAPrivateBody(
        string handler,
        bool twoCalls)
    {
        // arrange
        const string error = "public sealed record Offline;";
        const string source =
            "(Flag ? Error(new Denied()) : Input.Id > 0 ? Error(new Rejected()) "
            + ": Input.Id < 0 ? Error(new Offline()) : Ok(1))";
        var body = $"{source}.{handler}";
        var direct = Create(body, error);
        var called = Create(
            twoCalls ? "Part().Then(_ => Part())" : "Part()",
            $"{error} private IStep<int> Part() => {body};");

        // act
        var directDiagnostics = await direct.Run().AnalyzeAsync();
        var calledDiagnostics = await called.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM310", "FOAM310"], Ids(directDiagnostics));
        Assert.Equal(Ids(directDiagnostics), Ids(calledDiagnostics));
        Assert.Single(
            calledDiagnostics,
            diagnostic => diagnostic.GetMessage().Contains("no arm for 'Example.Rejected'", StringComparison.Ordinal));
        Assert.Single(
            calledDiagnostics,
            diagnostic =>
                diagnostic.GetMessage().Contains("no arm for 'Example.Operation.Offline'", StringComparison.Ordinal));
    }

    private static string[] Ids(IEnumerable<Diagnostic> diagnostics)
        => diagnostics
            .Select(static diagnostic => diagnostic.Id)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToArray();

    private static string SourceText(RunResult run, Location location)
    {
        var path = location.GetLineSpan().Path;
        var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == path);
        return tree.GetText().ToString(location.SourceSpan);
    }

    private static CompilationTest Create(string body, string members = "")
        => new(
            Steps
                + $$"""
                [Step]
                public sealed partial record Operation(Item Input, Item Session, Item Other, bool Flag)
                {
                    private IStep<int> Execute() => {{body}};
                    private static Item Pick(Item item) => item;
                    private static bool AllowedToWrite([Proves<Allowed>] Item item) => item.Id > 0;
                    {{members}}
                }
                """);
}
