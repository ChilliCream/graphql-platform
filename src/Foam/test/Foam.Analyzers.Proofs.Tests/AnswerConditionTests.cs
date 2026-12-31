using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks that a proof counts only while the condition around the answer uses the operators of <c>bool</c>. Another
/// generator can give an operand a type with operators of its own. Each case runs with the checks in the same project
/// and in a referenced one.
/// </summary>
public sealed class AnswerConditionTests
{
    private const string Checks = """
        using Foam;
        using static Foam.Flow;

        namespace Checks;

        public sealed record Item(int Id);
        public sealed record NotFound(int Id);
        public sealed class Readable;

        public static class Rules
        {
            public static bool IsOwnedBy([Proves<Readable>] this Item item, int user) => item.Id == user;
        }

        public static partial class S
        {
            [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
            [Step] public readonly partial record struct IsOk([Proves<Readable>(When = true)] Item Item)
            {
                private bool Execute() => Item.Id == 1;
            }
            [Step] public readonly partial record struct IsHidden([Proves<Readable>(When = false)] Item Item)
            {
                private bool Execute() => Item.Id != 1;
            }
            [Step] public readonly partial record struct Refuse(int Id)
            {
                private Result<string> Execute() => Error(new NotFound(Id));
            }
            [Step] public readonly partial record struct Read([Requires<Readable>] Item Item)
            {
                private string Execute() => $"read {Item.Id}";
            }
        }
        """;

    private const string LoadItem = "from i in Load(Id) ";
    private const string AskMethod = LoadItem + "let ok = i.IsOwnedBy(1) ";
    private const string AskLeaf = LoadItem + "from ok in IsOk(i) ";
    private const string ReadElseRefuse = " ? (IStep<string>)Read(i) : Refuse(1) select r";
    private const string RefuseElseRead = " ? (IStep<string>)Refuse(1) : Read(i) select r";
    private const string PassThenRead = " ? Ok() : Error(new NotFound(1)) from r in Read(i) select r";

    // Every '&&' and '||' of this type is true, whatever the other operand says.
    private const string Yes = """
        public static partial class Flags
        {
            public static Yes Flag(this int id, int value) => new();
            public static Yes No(this int id, int value) => new();
        }
        public sealed class Yes
        {
            public static implicit operator Yes(bool value) => new();
            public static implicit operator bool(Yes value) => true;
            public static Yes operator &(Yes left, Yes right) => new();
            public static Yes operator |(Yes left, Yes right) => new();
            public static bool operator true(Yes value) => true;
            public static bool operator false(Yes value) => false;
        }
        """;

    // This type computes what 'bool' does.
    private const string Truthful = """
        public static partial class Flags { public static Truth Flag(this int id, int value) => true; }
        public sealed record Truth(bool Value)
        {
            public static implicit operator Truth(bool value) => new(value);
            public static implicit operator bool(Truth value) => value.Value;
            public static Truth operator &(Truth left, Truth right) => new(left.Value & right.Value);
            public static Truth operator |(Truth left, Truth right) => new(left.Value | right.Value);
            public static bool operator true(Truth value) => value.Value;
            public static bool operator false(Truth value) => !value.Value;
        }
        """;

    // This type has no operators, so C# converts it and uses the operator of 'bool'.
    private const string Convertible = """
        public static partial class Flags { public static Setting Flag(this int id, int value) => new(); }
        public sealed class Setting { public static implicit operator bool(Setting value) => true; }
        """;

    private const string OtherMethod =
        "public static partial class Flags { public static bool Flag(this int id, int value) => true; }";

    // C# tests this type with its operator true, because it does not convert to 'bool'.
    private const string Extended = """
        public static partial class Flags
        {
            public static Vote Flag(this int id, int value) => new();
            public static Vote No(this int id, int value) => new();
        }
        public sealed class Vote { public static implicit operator Vote(bool value) => new(); }
        public static class VoteOperators
        {
            extension(Vote)
            {
                public static Vote operator &(Vote left, Vote right) => new();
                public static Vote operator |(Vote left, Vote right) => new();
                public static bool operator !(Vote value) => true;
                public static bool operator true(Vote value) => true;
                public static bool operator false(Vote value) => false;
            }
        }
        """;

    [Theory]
    [InlineData(LoadItem + "from r in i.IsOwnedBy(1) && Id.Flag(1)" + ReadElseRefuse, "i.IsOwnedBy(1)", "&&")]
    [InlineData(LoadItem + "from r in Id.Flag(1) && i.IsOwnedBy(1)" + ReadElseRefuse, "i.IsOwnedBy(1)", "&&")]
    [InlineData(LoadItem + "from r in !(!i.IsOwnedBy(1) || Id.No(1))" + ReadElseRefuse, "i.IsOwnedBy(1)", "||")]
    [InlineData(LoadItem + "from r in !i.IsOwnedBy(1) || Id.No(1)" + RefuseElseRead, "i.IsOwnedBy(1)", "||")]
    [InlineData(LoadItem + "where i.IsOwnedBy(1) && Id.Flag(1)" + PassThenRead, "i.IsOwnedBy(1)", "&&")]
    [InlineData(AskMethod + "from r in ok && Id.Flag(1)" + ReadElseRefuse, "ok", "&&")]
    [InlineData(AskMethod + "from r in Id.Flag(1) && ok" + ReadElseRefuse, "ok", "&&")]
    [InlineData(AskMethod + "from r in !(!ok || Id.No(1))" + ReadElseRefuse, "ok", "||")]
    [InlineData(AskMethod + "where ok && Id.Flag(1)" + PassThenRead, "ok", "&&")]
    [InlineData(AskMethod + "let b = ok where (b) && !Strict && Id.Flag(1)" + PassThenRead, "b", "&&")]
    [InlineData(AskLeaf + "from r in ok && Id.Flag(1)" + ReadElseRefuse, "ok", "&&")]
    [InlineData(AskLeaf + "from r in Id.Flag(1) && ok" + ReadElseRefuse, "ok", "&&")]
    [InlineData(AskLeaf + "from r in !(!ok || Id.No(1))" + ReadElseRefuse, "ok", "||")]
    [InlineData(AskLeaf + "let b = ok from r in b && Id.Flag(1)" + ReadElseRefuse, "b", "&&")]
    [InlineData(AskLeaf + "where ok && Id.Flag(1)" + PassThenRead, "ok", "&&")]
    [InlineData(LoadItem + "from no in IsHidden(i) from r in no || Id.No(1)" + RefuseElseRead, "no", "||")]
    [InlineData(
        "Load(Id).Then(i => IsOk(i).Then(ok => ok && Id.Flag(1) ? (IStep<string>)Read(i) : Refuse(1)))",
        "ok",
        "&&")]
    public Task Analyze_Should_RejectTheCondition_When_AnotherGeneratorChangesAnOperand(
        string plan,
        string answer,
        string sign)
        => AssertRejects(plan, Yes, answer, $"the '{sign}' of 'App.Yes'");

    [Fact]
    public async Task Analyze_Should_RejectOnlyTheValue_When_TheConditionReadsAChangedValue()
    {
        // act
        var run = Run(
            LoadItem + "let f = Id.Flag(1) from r in i.IsOwnedBy(1) && f" + ReadElseRefuse,
            Yes,
            fromReference: false);

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM206", issue.Id);
        Assert.Contains(
            "The value has the type 'App.Yes', but Foam read it as 'bool' before",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    // Foam cannot tell whether an operator keeps the answer, so it rejects this one too.
    [InlineData(LoadItem + "from r in i.IsOwnedBy(1) && Id.Flag(1)" + ReadElseRefuse, "i.IsOwnedBy(1)")]
    [InlineData(AskLeaf + "from r in ok && Id.Flag(1)" + ReadElseRefuse, "ok")]
    public Task Analyze_Should_RejectTheCondition_When_TheOperatorKeepsTheAnswer(string plan, string answer)
        => AssertRejects(plan, Truthful, answer, "the '&&' of 'App.Truth'");

    [Theory]
    [InlineData(LoadItem + "from r in i.IsOwnedBy(1) && Id.Flag(1)" + ReadElseRefuse, "i.IsOwnedBy(1)")]
    [InlineData(AskLeaf + "from r in ok && Id.Flag(1)" + ReadElseRefuse, "ok")]
    public Task Analyze_Should_RejectTheCondition_When_AnOperandBecomesDynamic(string plan, string answer)
        => AssertRejects(
            plan,
            "public static partial class Flags { public static dynamic Flag(this int id, int value) => true; }",
            answer,
            "the '&&' of 'dynamic'");

    [Theory]
    [InlineData(LoadItem + "from r in i.IsOwnedBy(1) && Id.Flag(1)" + ReadElseRefuse, "i.IsOwnedBy(1)", "&&")]
    [InlineData(AskLeaf + "from r in ok && Id.Flag(1)" + ReadElseRefuse, "ok", "&&")]
    [InlineData(AskLeaf + "from r in !(!ok || Id.No(1))" + ReadElseRefuse, "ok", "||")]
    public Task Analyze_Should_NameTheTypeOfTheOperand_When_AnExtensionBlockDeclaresTheOperator(
        string plan,
        string answer,
        string sign)
        => AssertRejects(
            plan,
            Extended,
            answer,
            $"the '{sign}' of 'App.Vote'",
            "'App.Vote' has no conversion to 'bool', so write '(x ? true : false)' for an operand 'x' of that type.");

    [Fact]
    public async Task Analyze_Should_ReportAnOperatorOnce_When_ItDecidesOnTwoAnswers()
    {
        // act
        var run = Run(
            AskLeaf + "from r in ok && i.IsOwnedBy(1) && Id.Flag(1)" + ReadElseRefuse,
            Yes,
            fromReference: false);

        // assert
        Assert.Equal("FOAM206", Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Fact]
    public async Task Analyze_Should_StaySilent_When_CSharpReportsAnErrorBeforeTheCondition()
    {
        // act
        var run = Run(
            "from i in Load(Missing) from ok in IsOk(i) from r in ok && Id.Flag(1)" + ReadElseRefuse,
            Yes,
            fromReference: false,
            allowAuthoredErrors: true);

        // assert
        Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Run.0"));
        // The copy in the plan repeats the error.
        Assert.Equal(
            ["CS0103"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
                .Select(static issue => issue.Id)
                .Distinct());
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("i.IsOwnedBy(1) && Id.Flag(1)", OtherMethod)]
    [InlineData("i.IsOwnedBy(1) && Id.Flag(1)", Convertible)]
    [InlineData("i.IsOwnedBy(1) && (bool)Id.Flag(1)", Yes)]
    [InlineData("i.IsOwnedBy(1) && (Id.Flag(1) ? true : false)", Extended)]
    // The operator of the other type decides on no answer.
    [InlineData("i.IsOwnedBy(1) && (bool)(Id.Flag(1) || Strict)", Yes)]
    [InlineData("Id.Flag(1) || Strict ? (IStep<string>)Refuse(1) : i.IsOwnedBy(1)", Yes)]
    public async Task Analyze_Should_AcceptTheCondition_When_TheOperatorsOfBoolDecide(string condition, string generated)
    {
        foreach (var fromReference in new[] { false, true })
        {
            foreach (var plan in new[]
            {
                LoadItem + "from r in " + condition,
                AskMethod + "from r in " + condition.Replace("i.IsOwnedBy(1)", "ok", StringComparison.Ordinal),
                AskLeaf + "from r in " + condition.Replace("i.IsOwnedBy(1)", "ok", StringComparison.Ordinal)
            })
            {
                // act
                var run = Run(plan + ReadElseRefuse, generated, fromReference);

                // assert
                run.AssertValid();
                Assert.Empty(await run.AnalyzeAsync());
                Assert.Contains("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Run.0"));
            }
        }
    }

    [Theory]
    [InlineData("from r in ok || Id.Flag(1) ? (IStep<string>)Refuse(1) : Refuse(2) select r")]
    [InlineData("from r in Id.Flag(1) ? (IStep<string>)Refuse(1) : Refuse(2) select r")]
    [InlineData("select \"\"")]
    public async Task Generate_Should_RecordNothing_When_NoTestedAnswerProvesACondition(string rest)
    {
        // act
        var run = Run(AskLeaf + rest, Yes, fromReference: false);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.DoesNotContain("__FoamCountedAnswers", run.GetSource("Foam.PlanNodes.App.Run.0"));
    }

    private static async Task AssertRejects(
        string plan,
        string generated,
        string answer,
        string selected,
        string? advice = null)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var run = Run(plan, generated, fromReference);

            // assert
            Assert.Empty(run.GeneratorDiagnostics);
            Assert.DoesNotContain(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                // The plan cannot test a type without a conversion to 'bool'.
                issue =>
                    issue.Severity == DiagnosticSeverity.Error
                    && (advice is null || run.Input.ContainsSyntaxTree(issue.Location.SourceTree)));
            var issue = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal(("FOAM206", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
            Assert.Contains(
                $"' in 'global::App.Run' binds to the wrong operation. C# selects {selected}, but Foam "
                    + "read it as the one of 'bool' before the generated code existed. The condition can therefore "
                    + $"ignore the answer of '{answer}'. {advice ?? "Cast the operands to 'bool'."}",
                issue.GetMessage(),
                StringComparison.Ordinal);
        }
    }

    private static RunResult Run(
        string plan,
        string generated,
        bool fromReference,
        bool allowAuthoredErrors = false)
    {
        var dynamic = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location);
        var binder = MetadataReference.CreateFromFile(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location);
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Checks;
            using static Foam.Flow;
            using static Checks.SExtensions;

            namespace App;

            [Step] public sealed partial record Run(int Id, bool Strict)
            {
                private IStep<string> Execute() => {{plan}};
            }
            public static partial class Flags
            {
                public static bool Flag(this int id, object value) => true;
                public static bool No(this int id, object value) => false;
            }
            """,
            reference: fromReference ? new CompilationTest(Checks, "Checks").Run().EmitReference() : null);
        test.AddReference(dynamic);
        test.AddReference(binder);
        if (!fromReference)
        {
            test.Add(Checks, "Checks.cs");
        }

        var run = test.Run(allowAuthoredErrors: allowAuthoredErrors);
        // Foam does not see what another generator adds.
        return run with
        {
            Output = run.Output.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    "namespace App;\n" + generated,
                    (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
                    "Generated.cs",
                    cancellationToken: TestContext.Current.CancellationToken))
        };
    }
}
