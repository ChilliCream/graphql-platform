using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class RecoveringWrapperTests
{
    // The handler of a wrapper that runs its child, by the diagnostics that it gets.
    [Theory]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok(), _ => e })")]
    [InlineData("Next.OrElse(e => e switch { NotFound => Ok(), Denied => Ok(), _ => e })")]
    [InlineData("Next.OrElse(e => e switch { NotFound or Denied => Ok(), _ => e })")]
    [InlineData("Next.OrElse(e => e switch { NotFound n => Check(n.Id), _ => e })")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok(), _ => Error(e) })")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok(), var other => Error(other) })")]
    [InlineData("from a in Check(1) from b in Next.OrElse(e => e switch { IHidden => Ok(), _ => e }) select b")]
    [InlineData("(from a in Check(1) from b in Next select b).OrElse(e => e switch { IHidden => Ok(), _ => e })")]
    [InlineData("Provide(Next, new Session()).OrElse(e => e switch { IHidden => Ok(), _ => e })")]
    // A handler that never passes the error on handles all of them.
    [InlineData("Next.OrElse(_ => Ok())")]
    [InlineData("Next.OrElse(_ => Check(1))")]
    [InlineData("Next.OrElse(_ => Error(new Broken(1)))")]
    [InlineData("Next.OrElse(Check(1))")]
    [InlineData("Next.OrElse(e => e switch { _ => Ok() })")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok(), _ => Ok() })")]
    [InlineData("Next.OrElse(e => e switch { NotFound { Id: 1 } => Ok(), NotFound n => Check(n.Id), _ => Ok() })")]
    [InlineData("Next.OrElse(e => e switch { NotFound n when n.Id == 1 => Error(new Broken(1)), _ => Ok() })")]
    [InlineData("Next.OrElse(e => Active ? Ok() : e switch { NotFound => Check(1), _ => Ok() })")]
    [InlineData("Next.OrElse(e => e switch { IHidden => e switch { NotFound => Check(1), _ => Ok() }, _ => e })")]
    [InlineData("Provide(Next, new Session()).OrElse(_ => Ok())")]
    [InlineData("Validate(Next.OrElse(_ => Ok()), Check(1)).Map((a, b) => a)")]
    [InlineData("Validate(OrSkipAll(Next), Check(1)).Map((a, b) => a)")]
    [InlineData("Active ? OrSkipAll(Next) : Next.OrElse(_ => Ok())")]
    [InlineData("Active ? Next.OrElse(_ => Ok()) : Error(new Broken(1))")]
    [InlineData("from a in Check(1) from b in Next.OrElse(_ => Ok()) select b")]
    // Nothing is left for a second handler.
    [InlineData("Next.OrElse(_ => Ok()).OrElse(_ => Ok())", "FOAM309")]
    [InlineData("OrSkipAll(Next).OrElse(e => e switch { NotFound { Id: 1 } => Ok(), _ => e })", "FOAM309")]
    [InlineData("OrSkipAll(OrSkipAll(Next))", "FOAM309")]
    // Otherwise every arm but the last names a type, and only the last arm passes on.
    [InlineData("Next.OrElse(e => e switch { NotFound { Id: 1 } => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound(1) => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound n when n.Id == 1 => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { not NotFound => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound => e, IHidden => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound => e, _ => Ok() })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => Active ? Ok() : e)", "FOAM506", "FOAM507")]
    [InlineData(
        "Next.OrElse(e => e switch { IHidden => e switch { NotFound => Ok(), _ => e }, _ => e })",
        "FOAM506",
        "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound => Ok() })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { NotFound n => Error(n), IHidden => Ok(), _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Active ? Ok() : e, _ => e })", "FOAM506", "FOAM507")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Check(1).Then(_ => Error(e)), _ => e })", "FOAM302")]
    [InlineData(
        "Next.OrElse(e => e switch { IHidden => Ok(), Broken => Error(new Broken(2)), _ => new Broken(1) })",
        "FOAM308")]
    [InlineData("Next.MapError(e => e switch { NotFound => new Broken(1), _ => e })")]
    [InlineData("Next.MapError(e => e switch { NotFound => (object)new Broken(1), _ => e })")]
    [InlineData("Next.MapError(_ => new Broken(1))")]
    [InlineData("Next.MapError(e => e switch { NotFound => new Broken(1), _ => new Broken(2) })")]
    [InlineData("Next.MapError(e => e switch { NotFound n => (object)n, _ => e })", "FOAM507")]
    // The child runs exactly once, also on the path that recovers.
    [InlineData("Ok()", "FOAM506")]
    [InlineData("Check(1).OrElse(e => e switch { Broken => Ok(), _ => e })", "FOAM506")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Next, _ => e })", "FOAM506")]
    [InlineData("Next.Then(_ => Next).OrElse(e => e switch { IHidden => Ok(), _ => e })", "FOAM506")]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok(), _ => e }).Then(_ => Next)", "FOAM506")]
    [InlineData("(Active ? Next : Ok()).OrElse(e => e switch { IHidden => Ok(), _ => e })", "FOAM506")]
    [InlineData(
        "(from a in SignIn(1) from b in Next select b).OrElse(e => e switch { IHidden => Ok(), _ => e })",
        "FOAM506")]
    [InlineData("OrSkip(from a in SignIn(1) from b in Next select b)", "FOAM506")]
    [InlineData("OrSkip(Check(1))", "FOAM309", "FOAM506")]
    [InlineData("Check(1).OrElse(_ => Ok())", "FOAM506")]
    [InlineData("Next.OrElse(_ => Next)", "FOAM506")]
    [InlineData("Next.Then(_ => Next).OrElse(_ => Ok())", "FOAM506")]
    [InlineData("Next.OrElse(_ => Ok()).Then(_ => Next)", "FOAM506")]
    [InlineData("OrSkipAll(Next).Then(_ => OrSkipAll(Next))", "FOAM506")]
    [InlineData("Active ? Next.OrElse(_ => Ok()) : Ok()", "FOAM506")]
    [InlineData("(Active ? Next : Ok()).OrElse(_ => Ok())", "FOAM506")]
    [InlineData("(from a in SignIn(1) from b in Next select b).OrElse(_ => Ok())", "FOAM506")]
    [InlineData("OrSkipAll(from a in SignIn(1) from b in Next select b)", "FOAM506")]
    public void Inspect_Should_CheckTheHandler_When_AWrapperHandlesItsChild(string body, params string[] expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record OrSkipAll(IStep<Unit> Next)
                {
                    private IStep<Unit> Execute() => Next.OrElse(_ => Ok());
                }
            }
            [Step] public sealed partial record Wrap(bool Active, IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => {{body}};
            }
            """,
            "Wrap.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            string.Join(",", expected),
            string.Join(",", run.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("Next.Timeout(TimeSpan.FromSeconds(1)).OrElse(_ => Ok())", true)]
    [InlineData("Next.Timeout(TimeSpan.FromSeconds(1)).OrElse(e => e switch { TimedOut => Ok(), _ => e })", true)]
    [InlineData("OrSkip(Next.Timeout(TimeSpan.FromSeconds(1)))", true)]
    [InlineData("(from a in Next from b in Check(1) select a).OrElse(_ => Ok())", true)]
    [InlineData("(from a in Check(1) from b in Next select b).OrElse(_ => Ok())", true)]
    [InlineData("Next.MapError(_ => new Broken(1)).OrElse(_ => Ok())", true)]
    // Here the child itself runs twice.
    [InlineData("Next.Then(_ => Next).OrElse(_ => Ok())", false)]
    [InlineData("Next.OrElse(_ => Next)", false)]
    public void Inspect_Should_NameTheOtherErrors_When_TheHandlerCoversMoreThanTheChild(string body, bool isOther)
    {
        // arrange
        var test = new CompilationTest(Domain, withResilience: true);
        test.Add(s_catchAllWrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using System;
            using Foam;
            using Foam.Resilience;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Wrap(IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => {{body}};
            }
            """,
            "Wrap.cs");

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM506", issue.Id);
        Assert.Equal(
            "Wrapper 'Wrap' does not run child 'Next' exactly once on every successful path. "
                + (
                    isOther
                        ? "It handles an error that does not come from 'Next', so Foam cannot tell whether 'Next' ran. "
                            + "Handle only the errors of 'Next'. Move the other step or operator into a wrapper of its "
                            + "own, and pass that wrapper to 'Wrap'."
                        : "Run the original child 'Next' once on each successful path. "
                            + "Do not replace the child with a synthetic Ok.")
                + DiagnosticMessages.Docs("FOAM506"),
            issue.GetMessage());
    }

    // A cleanup runs after every outcome of the work, so a child in it runs a second time.
    [Theory]
    [InlineData("Next.Finally(Next.OrElse(_ => Ok()))", "FOAM506")]
    [InlineData("Next.Finally(OrSkip(Next))", "FOAM506")]
    [InlineData("Using(Open(), r => Next, r => Next.OrElse(_ => Ok()))", "FOAM506")]
    [InlineData("Using(Open(), r => Next, r => OrSkip(Next))", "FOAM506")]
    [InlineData("Next.Finally(Close())")]
    [InlineData("Using(Open(), r => Next, r => Close())")]
    public void Inspect_Should_CountTheChildInACleanup_When_AWrapperHandlesItsErrors(
        string body,
        params string[] expected)
    {
        const string steps = """
            using Foam;
            namespace Shop;
            public static partial class S
            {
                [Step] public readonly partial record struct Open { private Session Execute() => new(); }
                [Step] public readonly partial record struct Close { private void Execute() { } }
            }
            """;
        var wrapper = $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace App;
            [Step] public sealed partial record Wrap(IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => {{body}};
            }
            """;
        foreach (var isImported in new[] { false, true })
        {
            // arrange
            var test = new CompilationTest(Domain, "Shop");
            test.Add(s_catchAllWrappers, "Wrappers.cs");
            test.Add(steps, "Session.cs");
            if (isImported)
            {
                test = new CompilationTest(wrapper, reference: test.Run().EmitReference(metadataOnly: true));
            }
            else
            {
                test.Add(wrapper, "Wrap.cs");
            }

            // act
            var run = test.Run();

            // assert
            Assert.Equal(expected, run.GeneratorDiagnostics.Select(static issue => issue.Id));
        }
    }

    // The handler also runs after an error of another step, when the child has already run.
    [Theory]
    [InlineData("(from a in Next from b in Check(3) select a).OrElse(_ => Next)")]
    [InlineData("Next.Do(_ => Check(3)).OrElse(_ => Next)")]
    public void Inspect_Should_RejectASecondRun_When_TheHandlerRunsTheChildAfterAnotherStepFailed(string body)
    {
        var wrapper = $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace App;
            [Step] public sealed partial record Wrap(IStep<Unit> Next)
            {
                private IStep<Unit> Execute() => {{body}};
            }
            """;
        foreach (var isImported in new[] { false, true })
        {
            // arrange
            var test = new CompilationTest(Domain, "Shop");
            if (isImported)
            {
                test = new CompilationTest(wrapper, reference: test.Run().EmitReference(metadataOnly: true));
            }
            else
            {
                test.Add(wrapper, "Wrap.cs");
            }

            // act
            var run = test.Run();

            // assert
            Assert.Equal(["FOAM506"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        }
    }

    [Theory]
    [InlineData("<T>(IStep<T> Next) where T : class", "T?", true)]
    [InlineData("<T>(IStep<T> Next) where T : class", "T", true)]
    [InlineData("<T>(IStep<T> Next) where T : class?", "T?", true)]
    [InlineData("<T>(IStep<T> Next)", "T", true)]
    [InlineData("<T>(IStep<T> Next)", "T?", false)]
    [InlineData("<T>(IStep<T> Next) where T : notnull", "T?", false)]
    [InlineData("<T>(IStep<T> Next) where T : struct", "T", false)]
    [InlineData("<T>(IStep<T> Next) where T : struct", "T?", false)]
    [InlineData("<T>(IStep<T> Next) where T : class, new()", "T?", false)]
    [InlineData("<T>(IStep<T> Next) where T : class, IHidden", "T?", false)]
    [InlineData("<T>(IStep<T> Next) where T : Entry", "T?", false)]
    public void Inspect_Should_CheckTheResultType_When_AWrapperIsGeneric(string signature, string result, bool isValid)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(
            $$"""
            using Foam;
            namespace Shop;
            [Step] public sealed partial record Wrap{{signature}}
            {
                private IStep<{{result}}> Execute() => Next.Map(x => ({{result}})x);
            }
            """,
            "Wrap.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(isValid ? [] : ["FOAM505"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("from e in GetEntry(Id) where OrSkip(CanWrite(e)) select 1", "NotFound")]
    [InlineData("from e in GetEntry(Id) where Audit(CanWrite(e)) select 1", "Denied, NotFound")]
    [InlineData(
        "OrSkip(from e in GetEntry(Id) where CanWrite(e) where Check(Id) select new Unit()).Map(_ => 1)",
        "Broken")]
    [InlineData(
        "Hide(from e in GetEntry(Id) where CanWrite(e) where Check(Id) select new Unit()).Map(_ => 1)",
        "Broken")]
    [InlineData("Audit(OrSkip(from e in GetEntry(Id) from c in CanWrite(e) select c)).Map(_ => 1)", "")]
    [InlineData(
        "HideWhen(Flag, from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)",
        "Denied, NotFound")]
    [InlineData(
        "HideOneOf(Flag, from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)",
        "Denied, NotFound")]
    [InlineData("OrSkip(HideOneOf(Flag, from e in GetEntry(Id) from c in CanWrite(e) select c)).Map(_ => 1)", "")]
    // The wrapper's own error stays, although it handles that type on its child.
    [InlineData("SkipThenSignIn(1, from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)", "Denied")]
    [InlineData("Rewrite(from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)", "Broken, Denied")]
    [InlineData("OrNull(from e in GetEntry(Id) where Check(Id) select e).Map(e => e == null ? 0 : e.Id)", "Broken")]
    [InlineData("from e in OrNull(GetEntry(Id)) select e == null ? 0 : e.Id", "")]
    public async Task Link_Should_ListTheErrorsThatPass_When_AWrapperHandlesTheOthers(string body, string expected)
    {
        foreach (var isImported in new[] { false, true })
        {
            // act
            var run = RunCase(body, isImported, result: "int");

            // assert
            Assert.Empty(Errors(run));
            Assert.DoesNotContain(await run.AnalyzeAsync(), static issue => issue.Id != "FOAM309");
            Assert.Empty(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                    .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
            var contract = run
                .Output.GetTypeByMetadataName("App.Case")!
                .GetAttributes()
                .Single(static item => item.AttributeClass!.Name == "StepContractAttribute");
            var errors = contract.ConstructorArguments[0].Values.Select(static item => ((ITypeSymbol)item.Value!).Name);
            Assert.Equal(expected, string.Join(", ", errors.Order(StringComparer.Ordinal)));
            Assert.DoesNotContain(contract.NamedArguments, static item => item.Key == "HasOpenErrors");
        }
    }

    // Broken is the one error that the wrappers with a named arm pass on.
    [Theory]
    [InlineData("OrSkip(from e in GetEntry(Id) where CanWrite(e) where Check(Id) select new Unit()).Map(_ => 1)", "")]
    [InlineData("Hide(from e in GetEntry(Id) where CanWrite(e) where Check(Id) select new Unit()).Map(_ => 1)", "")]
    [InlineData("OrNull(from e in GetEntry(Id) where Check(Id) select e).Map(e => e == null ? 0 : e.Id)", "")]
    [InlineData("HideOneOf(Flag, from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)", "")]
    [InlineData("OrNull(Flag ? GetEntry(Id) : GetEntry(1)).Map(e => e == null ? 0 : e.Id)", "")]
    [InlineData("GetEntry(Id).Do(e => CanWrite(e)).OrNull().Map(e => e == null ? 0 : e.Id)", "")]
    // On the other path the child's errors pass.
    [InlineData(
        "HideWhen(Flag, from e in GetEntry(Id) from c in CanWrite(e) select c).Map(_ => 1)",
        "Denied, NotFound")]
    // The wrapper's own error stays.
    [InlineData("SkipThenSignIn(1, Check(Id)).Map(_ => 1)", "Denied")]
    // Foam does not know the errors of a handwritten step, and the wrapper handles them too.
    [InlineData("OrNull(new Unlisted(Id)).Map(e => e == null ? 0 : e.Id)", "")]
    [InlineData("OrNull(from e in new Unlisted(Id) where CanWrite(e) select e).Map(e => e == null ? 0 : e.Id)", "")]
    [InlineData("from e in GetEntry(Id) from n in OrNull(new Unlisted(Id)) select e.Id", "NotFound")]
    public async Task Link_Should_LeaveNoErrorOfTheChild_When_AWrapperHandlesEveryError(string body, string expected)
    {
        foreach (var isImported in new[] { false, true })
        {
            // act
            var run = RunCase(body, isImported, handlesAll: true, result: "int");

            // assert
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
            var contract = run
                .Output.GetTypeByMetadataName("App.Case")!
                .GetAttributes()
                .Single(static item => item.AttributeClass!.Name == "StepContractAttribute");
            var errors = contract.ConstructorArguments[0].Values.Select(static item => ((ITypeSymbol)item.Value!).Name);
            Assert.Equal(expected, string.Join(", ", errors.Order(StringComparer.Ordinal)));
            Assert.DoesNotContain(contract.NamedArguments, static item => item.Key == "HasOpenErrors");
        }
    }

    [Theory]
    [InlineData("OrSkip(Ok()).Map(_ => 1)", false, "The child cannot fail with 'Shop.IHidden'.")]
    [InlineData("OrSkip(Ok()).Map(_ => 1)", true, "The child cannot fail.")]
    public void Link_Should_WarnAtTheCall_When_TheChildHasNoErrorToHandle(string body, bool handlesAll, string found)
    {
        foreach (var isImported in new[] { false, true })
        {
            // act
            var run = RunCase(body, isImported, handlesAll, "int");

            // assert
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM309", issue.Id);
            Assert.StartsWith(
                $"'OrSkip(Ok())' handles errors that its child does not have. {found} "
                    + "Remove the wrapper if it does nothing else. ",
                issue.GetMessage(),
                StringComparison.Ordinal);
        }
    }

    // The generated code of the caller knows that the value can be null, also when a local factory hides its type.
    [Theory]
    [InlineData("from n in OrNull(GetEntry(Id)) select n.Id")]
    [InlineData("from n in OrNull(from e in GetEntry(Id) select e.ToString()) select n.Length")]
    [InlineData("from n in Audit(OrNull(GetEntry(Id).Map(e => e.ToString()))) select n.Length")]
    public void Generate_Should_WarnAboutNull_When_TheCallerReadsTheValueOfAClassWrapper(string body)
    {
        foreach (var isImported in new[] { false, true })
        {
            // act
            var run = RunCase(body, isImported, handlesAll: true, result: "int");

            // assert
            Assert.Empty(run.GeneratorDiagnostics);
            var warning = Assert.Single(
                run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static item => item.Severity >= DiagnosticSeverity.Warning);
            Assert.Equal("CS8602", warning.Id);
        }
    }

    // C# reports the constraint at the call. Foam explains it there and generates no code that breaks it again.
    [Theory]
    [InlineData("OrNull(GetNumber(Id))", "GetNumber(Id)", "int")]
    [InlineData("GetNumber(Id).OrNull()", "GetNumber(Id)", "int")]
    [InlineData("OrNull<int>(GetNumber(Id))", "GetNumber(Id)", "int")]
    [InlineData("new S.OrNull<int>(new S.GetNumber(Id))", "new S.GetNumber(Id)", "int")]
    [InlineData("OrNull(from n in GetNumber(Id) select (long?)n)", "from n in GetNumber(Id) select (long?)n", "long?")]
    [InlineData("OrNull(Check(Id))", "Check(Id)", "Unit")]
    // A local factory hides the type of the value until it exists.
    [InlineData("OrNull(from e in GetEntry(Id) select e.Id)", "from e in GetEntry(Id) select e.Id", "int")]
    [InlineData("OrNull(GetEntry(Id).Map(e => e.Id))", "GetEntry(Id).Map(e => e.Id)", "int")]
    [InlineData("OrNull(from n in GetNumber(Id) select (n, n))", "from n in GetNumber(Id) select (n, n)", "(int, int)")]
    public void Generate_Should_ReportTheCall_When_TheChildOfAClassWrapperReturnsAValueType(
        string call,
        string argument,
        string type)
    {
        foreach (var isImported in new[] { false, true })
        {
            // act
            var run = RunCase(call + ".Map(_ => 1)", isImported, handlesAll: true, result: "int");

            // assert
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM204", issue.Id);
            Assert.StartsWith(
                $"'{call}' cannot bind argument '{argument}'. "
                    + $"The wrapper takes a child that returns a reference type. This one returns '{type}'. "
                    + "Map the child to a reference type, or use a wrapper without 'where T : class'. ",
                issue.GetMessage(),
                StringComparison.Ordinal);
            var compiler = run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static item => item.Severity == DiagnosticSeverity.Error)
                .ToArray();
            Assert.All(compiler, item => Assert.Equal("CS0452", item.Id));
            Assert.All(
                compiler,
                item => Assert.Equal(issue.Location.GetLineSpan().Path, item.Location.GetLineSpan().Path));
        }
    }

    [Theory]
    [InlineData("Entry e => e.Id, null => 0, Broken => -1", false)]
    [InlineData("Entry e => e.Id, null => 0", true)]
    public void Generate_Should_ExcludeHandledErrors_When_TheCallerSwitchesOverTheResult(string arms, bool warns)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Entry?> Execute() => OrNull(from e in GetEntry(Id) where Check(Id) select e);
            }
            public static class Reader
            {
                public static int Read(Case.Result result) => result switch { {{arms}} };
            }
            """,
            "Case.cs");

        // act
        var issues = test.Run()
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.Equal(warns ? ["CS8509"] : [], issues.Select(static issue => issue.Id));
    }

    // A handled base type covers the derived ones, and an error that only may be handled stays.
    [Fact]
    public void Link_Should_KeepAnError_When_TheHandledTypeMayNotCoverIt()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            public interface IHidden;
            public record Problem;
            public record Hidden : Problem, IHidden;
            public static partial class S
            {
                [Step] public sealed partial record Read(int Id)
                {
                    private Result<Unit> Execute() => Id == 1 ? Error(new Problem()) : Error(new Hidden());
                }
                [Step] public sealed partial record OrSkip(IStep<Unit> Next)
                {
                    private IStep<Unit> Execute() => Next.OrElse(e => e switch { Hidden => Ok(), _ => e });
                }
            }
            [Step] public sealed partial record Case(int Id) { private IStep<Unit> Execute() => OrSkip(Read(Id)); }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var errors = Assert.Single(run.Output.GetTypeByMetadataName("Shop.Case")!.GetTypeMembers("Error"));
        Assert.Equal(
            ["Problem"],
            errors.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name));
    }

    // The contract names the handled types in an attribute, so it can only name what that file can name.
    [Theory]
    [InlineData("internal interface IMine;", "IMine", true)]
    [InlineData("file interface IMine;", "IMine", false)]
    [InlineData("", "Wrap.Inner", false)]
    [InlineData("", "T", false)]
    public void Generate_Should_StayValid_When_TheHandledTypeCannotBeNamedEverywhere(
        string declaration,
        string type,
        bool isValid)
    {
        // arrange
        var test = new CompilationTest(Domain);
        var generic = type == "T" ? "<T>" : "";
        var value = type == "T" ? "T" : "Unit";
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            {{declaration}}
            [Step] public sealed partial record Wrap{{generic}}(IStep<{{value}}> Next)
            {
                private sealed record Inner;
                private IStep<{{value}}> Execute()
                    => Next.OrElse(e => e switch { {{type}} => Ok<{{value}}>(default!), _ => e });
            }
            """,
            "Wrap.cs");

        // act
        var run = test.Run();

        // assert
        if (isValid)
        {
            run.AssertValid();
        }
        else
        {
            Assert.Contains(run.GeneratorDiagnostics, static issue => issue.Severity == DiagnosticSeverity.Error);
        }
    }

    // The fact that a wrapper promises must hold on the path that recovers.
    [Theory]
    [InlineData("OrSkip(CanWrite(Entry).Then(_ => Next))", "FOAM402", "FOAM506")]
    [InlineData("CanWrite(Entry).Then(_ => OrSkip(Next))")]
    [InlineData("OrSkip(Next).Then(_ => CanWrite(Entry))")]
    [InlineData("OrSkip(Next.Then(_ => CanWrite(Entry)))", "FOAM402", "FOAM506")]
    [InlineData(
        "Next.Then(_ => CanWrite(Entry)).OrElse(e => e switch { IHidden => Ok(), _ => e })",
        "FOAM402",
        "FOAM506")]
    [InlineData("Next.Then(_ => CanWrite(Entry)).OrElse(e => e switch { NotFound => Ok(), _ => e })", "FOAM402")]
    public void Link_Should_CheckTheDeclaredFact_When_AWrapperEstablishesIt(string body, params string[] expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record Grant([Ensures<Writable>] Entry Entry, IStep<Unit> Next)
                {
                    private IStep<Unit> Execute() => {{body}};
                }
            }
            """,
            "Grant.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected, run.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("[return: Ensures<Writable>] private IStep<Entry?> Execute()", "FOAM402")]
    [InlineData("private IStep<Entry?> Execute()")]
    public void Link_Should_RejectAFactOnTheResult_When_TheWrapperReplacesIt(string signature, params string[] expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record OrNullEntry(IStep<Entry> Next)
                {
                    {{signature}}
                        => Next.Map(x => (Entry?)x).OrElse(e => e switch { IHidden => Ok<Entry?>(null), _ => e });
                }
            }
            """,
            "Wrap.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected, run.GeneratorDiagnostics.Select(static issue => issue.Id));
    }

    // The wrapper rules reject these wrappers. The caller must not count their check as passed either.
    [Theory]
    [InlineData("Next.OrElse(e => e switch { NotFound { Id: 1 } => Ok(), Denied { Id: 2 } => Ok(), _ => e })")]
    [InlineData("Next.OrElse(e => e switch { NotFound => e, _ => Ok() })")]
    [InlineData("Next.OrElse(Check(1))")]
    [InlineData("Validate(Next, Check(1)).Map((a, b) => a).OrElse(e => e switch { _ => Ok() })")]
    [InlineData("OrSkipAll(Validate(Next, Check(1)).Map((a, b) => a))")]
    [InlineData("WhenAll(Next, Check(1)).Map((a, b) => a).OrElse(e => e switch { _ => Ok() })")]
    public void Link_Should_RejectTheWrite_When_TheWrapperBreaksItsRules(string body)
    {
        foreach (var isImported in new[] { false, true })
        {
            // arrange
            var wrapper = $$"""
                #pragma warning disable FOAM304
                using Foam;
                using static Foam.Flow;
                using static Shop.SExtensions;
                namespace Shop;
                public static partial class S
                {
                    [Step] public sealed partial record OrSkipAll(IStep<Unit> Next)
                    {
                        private IStep<Unit> Execute()
                            => Next.OrElse(e => e switch { ValidationFailed => Ok(), IHidden => Ok(), _ => e });
                    }
                }
                [Step] public sealed partial record Wrap(IStep<Unit> Next)
                {
                    private IStep<Unit> Execute() => {{body}};
                }
                """;
            const string step = """
                using Foam;
                using static Shop.SExtensions;
                namespace App;
                [Step] public sealed partial record Case(int Id)
                {
                    private IStep<string> Execute()
                        => from e in GetEntry(Id) where Wrap(CanWrite(e)) from r in Rename(e) select r;
                }
                """;
            var library = new CompilationTest(Domain, "Shop");
            library.Add(wrapper, "Wrap.cs");
            library.SetOptions(
                library.Compilation.Options.WithSpecificDiagnosticOptions([
                    new("FOAM304", ReportDiagnostic.Suppress)
                ]));
            CompilationTest test;
            if (isImported)
            {
                test = new CompilationTest(step, reference: library.Run().EmitReference(metadataOnly: true));
            }
            else
            {
                library.Add(step, "Case.cs");
                test = library;
            }

            // act
            var run = test.Run();

            // assert
            Assert.True(
                run.GeneratorDiagnostics.Any(static issue => issue.Id == "FOAM401"),
                $"imported: {isImported}\n" + string.Join("\n", run.GeneratorDiagnostics));
        }
    }

    [Theory]
    // An endless call stays endless, because it has no failure to handle.
    [InlineData("OrSkip(new Case(Id + 1))", "FOAM203")]
    [InlineData("Id > 9 ? Ok() : OrSkip(new Case(Id + 1))")]
    [InlineData("OrSkip(from e in GetEntry(Id) from c in new Case(Id + 1) select c)")]
    public void Link_Should_FollowTheRecoveredPath_When_TheChildCallsTheStepAgain(string body, params string[] expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Case(int Id) { private IStep<Unit> Execute() => {{body}}; }
            """,
            "Case.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            expected,
            run.GeneratorDiagnostics.Where(static issue => issue.Id != "FOAM309").Select(static issue => issue.Id));
    }

    [Fact]
    public void Link_Should_RejectTheWrite_When_TheSwallowedCheckIsRecursive()
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Case(int Id)
            {
                private IStep<string> Execute()
                    => Id > 5
                        ? Ok("end")
                        : from e in GetEntry(Id)
                          where OrSkip(from c in CanWrite(e) from n in new Case(Id + 1) select c)
                          from r in Rename(e)
                          select r;
            }
            """,
            "Case.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM401"], run.GeneratorDiagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Provide(OrNull(Read()), new Session()).Map(r => r ?? \"\")")]
    [InlineData("OrNull(Provide(Read(), new Session())).Map(r => r ?? \"\")")]
    [InlineData("InSession(OrNull(Read())).Map(r => r ?? \"\")")]
    [InlineData("OrNull(InSession(Read())).Map(r => r ?? \"\")")]
    [InlineData("OrNull(Read()).Map(r => r ?? \"\")", "FOAM501")]
    [InlineData("OrNull(InSession(Read())).Then(_ => Read())", "FOAM501")]
    public void Link_Should_KeepScopesLexical_When_AWrapperRecovers(string body, params string[] expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            public static partial class S
            {
                [Step, Requires<Session>] public sealed partial record Read
                {
                    private Result<string> Execute() => Error(new NotFound(1));
                }
                [Step] public sealed partial record InSession(IStep<string> Next)
                {
                    private IStep<string> Execute() => Provide(Next, new Session());
                }
            }
            [Step] public sealed partial record Case(int Id) { private IStep<string> Execute() => {{body}}; }
            """,
            "Case.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected, run.GeneratorDiagnostics.Select(static issue => issue.Id));
    }

    [Fact]
    public async Task Generate_Should_CloseTheMessageContract_When_AWrapperHandlesTheErrors()
    {
        // arrange
        var test = new CompilationTest(Domain, withMocha: true);
        test.Add(Wrappers, "Wrappers.cs");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record ReadEntry(int Id) : Mocha.Mediator.IQuery<ReadEntry.Result>
            {
                private IStep<Entry?> Execute() => OrNull(from e in GetEntry(Id) where Check(Id) select e);
            }
            """,
            "Case.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.NotNull(run.Output.GetTypeByMetadataName("Shop.ReadEntry+Handler"));
    }

    // Foam accepts the short form. C# warns, because an IStep<T> is not an IStep<T?>.
    [Theory]
    [InlineData("Next.OrElse(e => e switch { IHidden => Ok<T?>(null), _ => e })", "CS8619")]
    [InlineData("Next.Map(x => (T?)x).OrElse(e => e switch { IHidden => Ok<T?>(null), _ => e })", "")]
    [InlineData("Next.Map<T, T?>(x => x).OrElse(e => e switch { IHidden => Ok<T?>(null), _ => e })", "")]
    [InlineData("(from x in Next select (T?)x).OrElse(e => e switch { IHidden => Ok<T?>(null), _ => e })", "")]
    public void Generate_Should_LeaveTheNullabilityToCSharp_When_AWrapperAddsNull(string body, string expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record Wrap<T>(IStep<T> Next) where T : class
                {
                    private IStep<T?> Execute() => {{body}};
                }
            }
            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Entry?> Execute() => Wrap(GetEntry(Id));
            }
            """,
            "Case.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issues = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal(expected, string.Join(",", issues.Select(static issue => issue.Id).Distinct()));
    }

    // A nullable child needs a wrapper that accepts one, as in any C# generic.
    [Theory]
    [InlineData("class", "CS8634")]
    [InlineData("class?", "")]
    public void Generate_Should_FollowTheConstraint_When_TheChildIsAlreadyNullable(string constraint, string expected)
    {
        // arrange
        var test = new CompilationTest(Domain);
        test.Add(Wrappers.Replace("where T : class", "where T : " + constraint), "Wrappers.cs");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Entry?> Execute() => OrNull(OrNull(GetEntry(Id)));
            }
            """,
            "Case.cs");

        // act
        var issues = test.Run()
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.Equal(expected, string.Join(",", issues.Select(static issue => issue.Id).Distinct()));
    }

    [Fact]
    public void Generate_Should_MatchAFreshRun_When_AnArmOfTheWrapperChanges()
    {
        // arrange
        const string wrapper = """
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            public static partial class S
            {
                [Step] public sealed partial record Skip(IStep<Unit> Next)
                {
                    private IStep<Unit> Execute() => #;
                }
            }
            """;
        const string caller = """
            using Foam;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Inner(int Id)
            {
                private IStep<Unit> Execute()
                    => Skip(from e in GetEntry(Id) from c in CanWrite(e) from b in Check(Id) select b);
            }
            """;
        const string writer = """
            using Foam;
            using static Shop.SExtensions;
            namespace Shop;
            [Step] public sealed partial record Write(int Id)
            {
                private IStep<string> Execute()
                    => from e in GetEntry(Id) where Skip(CanWrite(e)) from r in Rename(e) select r;
            }
            """;
        var test = new CompilationTest(Domain);
        test.Add(wrapper.Replace("#", "Next"), "Skip.cs");
        test.Add(caller, "Inner.cs");
        test.Add(writer, "Write.cs");

        (string Body, string Errors, string[] Issues)[] states =
        [
            ("Next", "Broken, Denied, NotFound", []),
            ("Next.OrElse(e => e switch { NotFound => Ok(), _ => e })", "Broken, Denied", ["FOAM309", "FOAM401"]),
            ("Next.OrElse(e => e switch { NotFound => Ok(), Denied => Ok(), _ => e })", "Broken", ["FOAM401"]),
            ("Next.OrElse(_ => Ok())", "", ["FOAM401"]),
            ("Next.OrElse(e => e switch { IHidden => Ok(), _ => e })", "Broken", ["FOAM401"]),
            ("Next.MapError(_ => new NotFound(1))", "NotFound", []),
            ("Next.OrElse(e => e switch { Denied => Ok(), _ => e })", "Broken, NotFound", ["FOAM401"]),
            ("Next.OrElse(e => e switch { Denied => Error(new Broken(1)), _ => e })", "Broken, NotFound", []),
            ("Next", "Broken, Denied, NotFound", [])
        ];
        foreach (var (body, errors, issues) in states)
        {
            // act
            test.Replace("Skip.cs", wrapper.Replace("#", body));
            var run = test.Run();
            var fresh = test.RunFresh();

            // assert
            Assert.Equal(
                issues,
                run.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));
            Assert.Equal(Describe(fresh), Describe(run));
            var contract = run
                .Output.GetTypeByMetadataName("Shop.Inner")!
                .GetAttributes()
                .Single(static item => item.AttributeClass!.Name == "StepContractAttribute");
            Assert.Equal(
                errors,
                string.Join(
                    ", ",
                    contract
                        .ConstructorArguments[0]
                        .Values.Select(static item => ((ITypeSymbol)item.Value!).Name)
                        .Order(StringComparer.Ordinal)));
        }

        static string Describe(RunResult run)
            => string.Join(
                "\n",
                run.Result.GeneratedSources.OrderBy(static file => file.HintName, StringComparer.Ordinal)
                    .Select(static file => file.HintName + "\n" + file.SourceText)
                    .Concat(
                        run.GeneratorDiagnostics.Select(static issue => issue.ToString())
                            .Order(StringComparer.Ordinal)));
    }
}
