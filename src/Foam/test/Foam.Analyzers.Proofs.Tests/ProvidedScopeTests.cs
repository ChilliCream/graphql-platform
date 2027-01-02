using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks requirements on the type that a scope provides, in the same project and through a compiled reference.
/// </summary>
public class ProvidedScopeTests
{
    private const string Header = """
        using Foam;
        using static Foam.Flow;

        """;

    private const string Library =
        Header
        + """
            using static Sales.SExtensions;
            namespace Sales;

            public sealed class TransactionScope
            {
                private TransactionScope() { }
                public static TransactionScope Instance { get; } = new();
            }

            public sealed class UnitOfWorkScope
            {
                private UnitOfWorkScope() { }
                public static readonly UnitOfWorkScope Instance = new();
            }

            public sealed record Missing;

            public static partial class S
            {
                [Step] public sealed partial record Transaction<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Provide(Next, TransactionScope.Instance);
                }

                [Step, Requires<TransactionScope>] public sealed partial record UnitOfWork<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Provide(Next.Do(_ => SaveChanges()), UnitOfWorkScope.Instance);
                }

                [Step, Requires<UnitOfWorkScope>] public readonly partial record struct SaveChanges { private void Execute() { } }

                [Step] public sealed partial record Write<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Transaction(UnitOfWork(Next));
                }

                [Step] public sealed partial record Sometimes<T>(IStep<T> Next, bool Open)
                {
                    private IStep<T> Execute() => Open ? Provide(Next, TransactionScope.Instance) : Next;
                }

                [Step] public sealed partial record Either<T>(IStep<T> Next, bool Open)
                {
                    private IStep<T> Execute() => Open
                        ? Provide(Next, TransactionScope.Instance)
                        : Provide(Provide(Next, UnitOfWorkScope.Instance), TransactionScope.Instance);
                }

                [Step] public sealed partial record Audit(IStep<int> Next) { private IStep<int> Execute() => Next; }

                [Step, Requires<Audit>] public readonly partial record struct InAudit { private Result<int> Execute() => Ok(1); }

                [Step, Requires<TransactionScope>] public readonly partial record struct Insert(int Id)
                {
                    private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Missing());
                }

                [Step, Requires<TransactionScope>] public sealed partial record InsertTwice(int Id)
                {
                    private IStep<int> Execute() => Insert(Id).Then(id => Insert(id));
                }

                [Step, Requires<UnitOfWorkScope>] public readonly partial record struct Change(int Id)
                {
                    private Result<int> Execute() => Ok(Id);
                }

                [Step] public readonly partial record struct Load(int Id) { private Result<int> Execute() => Ok(Id); }

                [Step] public readonly partial record struct Begin { private UnitOfWorkScope Execute() => UnitOfWorkScope.Instance; }
            }

            """;

    private const string Use =
        Header
        + """
            using Sales;
            using Foam.Resilience;
            using static Foam.Resilience.Schedule;
            using static Sales.SExtensions;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step, Requires<TransactionScope>] public readonly partial record struct Wait(int Id)
                {
                    private async System.Threading.Tasks.ValueTask<int> Execute() { await System.Threading.Tasks.Task.Yield(); return Id; }
                }
                [Step] public sealed partial record Local<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Provide(Next, TransactionScope.Instance);
                }
                [Step] public sealed partial record Middle(int Id) { private IStep<int> Execute() => Load(Id); }
            }

            """;

    [Theory]
    // The target of the request.
    [InlineData("Transaction(UnitOfWork(Load(Id)))")]
    [InlineData("Transaction(UnitOfWork(Change(Id)))")]
    [InlineData("UnitOfWork(Load(Id))", "TransactionScope")]
    [InlineData("Load(Id).Do(_ => SaveChanges())", "UnitOfWorkScope")]
    // A wrapper passes on the scopes that it opens inside.
    [InlineData("Write(Change(Id))")]
    [InlineData("Write(Insert(Id))")]
    [InlineData("Write(Load(Id)).Then(id => Change(id))", "UnitOfWorkScope")]
    // Provide without a wrapper.
    [InlineData("Provide(Change(Id), UnitOfWorkScope.Instance)")]
    [InlineData("Provide(Change(Id), TransactionScope.Instance)", "UnitOfWorkScope")]
    [InlineData("Provide(Provide(UnitOfWork(Change(Id)), TransactionScope.Instance), 1)")]
    // Fluent calls and branches.
    [InlineData("Change(Id).UnitOfWork().Transaction()")]
    [InlineData("Load(Id).Transaction().UnitOfWork()", "TransactionScope")]
    [InlineData("Id > 1 ? Transaction(Insert(Id)) : Insert(Id)", "TransactionScope")]
    // A child that runs on two paths has only the scopes of both.
    [InlineData("Sometimes(Insert(Id), true)", "TransactionScope")]
    [InlineData("Either(Insert(Id), true)")]
    [InlineData("Either(Change(Id), true)", "UnitOfWorkScope")]
    // Operators between the scope and the step.
    [InlineData("Transaction(from a in Insert(Id) from b in Insert(a) select b)")]
    [InlineData("from a in Transaction(Insert(Id)) from b in Insert(a) select b", "TransactionScope")]
    [InlineData("Transaction(WhenAll(Insert(Id), Insert(2)).Map(p => p.Item1))")]
    [InlineData("WhenAll(Transaction(Insert(Id)), Insert(2)).Map(p => p.Item1)", "TransactionScope")]
    [InlineData("Transaction(ForEach(new[] { 1, 2 }, id => Insert(id)).Map(_ => 1))")]
    [InlineData("ForEach(new[] { 1, 2 }, id => Insert(id)).Map(_ => 1)", "TransactionScope")]
    [InlineData("Transaction<int>(ParallelForEach(new[] { 1, 2 }, id => Wait(id)).Map(_ => 1))")]
    [InlineData("Transaction(Insert(Id).Retry(On<Missing>(Recurs(2))))")]
    [InlineData("Transaction(Insert(Id)).Retry(On<Missing>(Recurs(2)))")]
    [InlineData("Transaction(Insert(Id).OrElse(e => e switch { Missing => Insert(2) }))")]
    [InlineData("Transaction(Insert(Id)).OrElse(e => e switch { Missing => Insert(2) })", "TransactionScope")]
    [InlineData("Transaction(Load(Id).Finally(UnitOfWork(SaveChanges())))")]
    [InlineData("Transaction(Load(Id)).Finally(UnitOfWork(SaveChanges()))", "TransactionScope")]
    [InlineData("Transaction(Using(Insert(Id), id => Insert(id), id => UnitOfWork(SaveChanges())))")]
    // A scope that the acquired step opens ends with it. An acquired value is no scope until Provide supplies it.
    [InlineData("Using(Transaction(Insert(Id)), id => Load(id), id => Ok())")]
    [InlineData("Using(Transaction(Insert(Id)), id => Insert(id), id => Ok())", "TransactionScope")]
    [InlineData("Using(Transaction(Load(Id)), id => Load(id), id => UnitOfWork(SaveChanges()))", "TransactionScope")]
    [InlineData("Using(Begin(), scope => Provide(Change(Id), scope), scope => Ok())")]
    [InlineData("Using(Begin(), scope => Change(Id), scope => Ok())", "UnitOfWorkScope")]
    [InlineData("Using(Begin(), scope => Provide(Load(Id), scope), scope => SaveChanges())", "UnitOfWorkScope")]
    // A composition declares the requirement or meets it.
    [InlineData("InsertTwice(Id)", "TransactionScope")]
    [InlineData("Transaction(InsertTwice(Id))")]
    // Steps of the calling project.
    [InlineData("Transaction(Wait(Id))")]
    [InlineData("Local(Wait(Id))")]
    [InlineData("Local(Insert(Id))")]
    [InlineData("Local(Change(Id))", "UnitOfWorkScope")]
    [InlineData("Wait(Id)", "TransactionScope")]
    [InlineData("Transaction(UnitOfWork(Middle(Id)))")]
    // A wrapper that is not generic is still its own scope.
    [InlineData("Audit(InAudit())")]
    [InlineData("Transaction(InAudit())", "Audit")]
    public async Task Link_Should_CheckTheProvidedType_When_AStepRequiresIt(string body, string? missing = null)
    {
        // arrange
        var source =
            Use + $"[Step] public sealed partial record Run(int Id) {{ private IStep<int> Execute() => {body}; }}";
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var runs = new[]
        {
            RunLocal(source),
            new CompilationTest(
                source,
                reference: library.EmitReference(metadataOnly: true),
                withResilience: true).Run()
        };

        // act
        var issues = runs.Select(run => run.GeneratorDiagnostics.Select(d => (d.Id, d.GetMessage())).ToArray())
            .ToArray();

        // assert
        Assert.Equal(issues[0], issues[1]);
        Assert.Equal(missing is null ? [] : ["FOAM501"], issues[0].Select(issue => issue.Id));
        foreach (var run in runs)
        {
            Assert.Empty(Errors(run.Output));
            Assert.Equal(issues[0].Select(issue => issue.Id), (await run.AnalyzeAsync()).Select(d => d.Id));
        }
        if (missing is null)
        {
            return;
        }

        var issue = Assert.Single(runs[0].GeneratorDiagnostics);
        Assert.Contains($"requires enclosing scope '{missing}'", issue.GetMessage(), StringComparison.Ordinal);

        // Every suggested wrapper compiles in place of the reported call and opens the scope.
        foreach (var call in issue.GetMessage().Split("inside the required scope: ")[1].Split(". See")[0].Split(", '"))
        {
            var span = issue.Location.SourceSpan;
            var repaired = RunLocal(source[..span.Start] + call.Trim('\'') + source[span.End..]);
            Assert.Empty(Errors(repaired.Output));
            Assert.DoesNotContain(
                repaired.GeneratorDiagnostics,
                d => d.GetMessage().Contains($"scope '{missing}'", StringComparison.Ordinal));
        }

        static RunResult RunLocal(string source)
        {
            var test = new CompilationTest(source, withResilience: true);
            test.Add(Library, "Library.cs");
            return test.Run();
        }
    }

    [Theory]
    // The type of the expression counts, as for [Scoped].
    [InlineData("Shared.Instance", "Shared")]
    [InlineData("Holder.Current", "Shared")]
    [InlineData("Holder.Base", "SharedBase")]
    [InlineData("Holder.Contract", "IShared")]
    [InlineData("(IShared)Shared.Instance", "IShared")]
    [InlineData("Holder.Create()", "Shared")]
    // Types whose name is written in more than one way.
    [InlineData("new Box<int>()", "Box<int>")]
    [InlineData("new Box<string?>()", "Box<string>")]
    [InlineData("new Box<dynamic>()", "Box<object>")]
    [InlineData("new Box<(int Left, int Right)>()", "Box<(int, int)>")]
    [InlineData("System.ValueTuple.Create(1, \"\")", "System.ValueTuple<int, string>")]
    [InlineData("new Holder.Nested()", "Holder.Nested")]
    [InlineData("new @event()", "@event")]
    [InlineData("new Box<int>()", "Renamed")]
    [InlineData("new[] { 1 }", "int[]")]
    [InlineData("(nint)1", "System.IntPtr")]
    public async Task Run_Should_SeeTheSameScope_When_TheTypeIsRequiredOrScoped(string value, string type)
    {
        // arrange
        var test = new CompilationTest(
            "using Renamed = App.Box<int>;\n"
                + Header
                + $$"""
                using static App.SExtensions;
                namespace App;
                public interface IShared;
                public class SharedBase : IShared;
                public sealed class Shared : SharedBase { public static Shared Instance { get; } = new(); }
                public sealed class Box<T>;
                public sealed class @event;
                public static class Holder
                {
                    public static readonly Shared Current = Shared.Instance;
                    public static SharedBase Base => Shared.Instance;
                    public static IShared Contract => Shared.Instance;
                    public static Shared Create() => new();
                    public sealed class Nested;
                }
                public static partial class S
                {
                    [Step] public sealed partial record Open<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Provide(Next, {{value}});
                    }
                    [Step, Requires<{{type}}>] public readonly partial record struct Read
                    {
                        private Result<int> Execute([Scoped] {{type}} scope) => Ok(scope.Equals(null) ? 0 : 1);
                    }
                }
                [Step] public sealed partial record Good { private IStep<int> Execute() => Open(Read()); }
                [Step] public sealed partial record Direct { private IStep<int> Execute() => Provide(Read(), {{value}}); }
                """);
        test.AddReference(
            MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        var context = new AssemblyLoadContext("ProvidedScope", isCollectible: true);
        try
        {
            // act
            var run = test.Run();
            run.AssertValid();
            using var stream = new MemoryStream();
            Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
            stream.Position = 0;
            var assembly = context.LoadFromStream(stream);
            var values = new List<int>();
            foreach (var name in new[] { "App.Good", "App.Direct", "App.Good" })
            {
                var step = (IStep<int>)Activator.CreateInstance(assembly.GetType(name)!)!;
                var result = await TestExecutor.ExecuteAsync(
                    step,
                    cancellationToken: TestContext.Current.CancellationToken);
                values.Add(result.Value);
            }

            // assert
            Assert.Equal([1, 1, 1], values);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("(int, int)", "new Box<(int Left, int Right)>()")]
    [InlineData("string", "new Box<string?>()")]
    public void Link_Should_MatchTheProvidedType_When_AReferencedStepWritesItDifferently(string argument, string value)
    {
        // arrange
        var library = new CompilationTest(
            Header
                + $$"""
                namespace Lib;
                public sealed class Box<T>;
                public static partial class S
                {
                    [Step, Requires<Box<{{argument}}>>] public readonly partial record struct Read { private Result<int> Execute() => Ok(1); }
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            Header
                + $$"""
                using Lib;
                namespace App;
                [Step] public sealed partial record Run { private IStep<int> Execute() => Provide(Lib.S.Read(), {{value}}); }
                """,
            reference: library.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Provide(Next.Do(_ => Commit()), Unit.Instance)", null)]
    [InlineData("Provide(Next, Unit.Instance).Do(_ => Commit())", "FOAM501")]
    [InlineData("Next.Do(_ => Commit())", "FOAM501")]
    [InlineData("Provide(Next, Unit.Instance).Finally(Commit())", "FOAM501")]
    [InlineData("Provide(Next.Finally(Commit()), Unit.Instance)", null)]
    public void Link_Should_CheckTheOwnScope_When_AWrapperCallsAStepThatRequiresIt(string body, string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                using static App.SExtensions;
                namespace App;
                public sealed class Unit { public static Unit Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, Requires<Unit>] public readonly partial record struct Commit { private void Execute() { } }
                    [Step] public sealed partial record Work<T>(IStep<T> Next) { private IStep<T> Execute() => {{body}}; }
                    [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Work(Next); }
                    [Step] public readonly partial record struct Load { private Result<int> Execute() => Ok(1); }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => Other(Load()); }
                """);

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(expected is null ? [] : [expected], issues.Select(d => d.Id));
    }

    [Theory]
    // The wrapper calls the caller, directly, through another step, or without being called itself.
    [InlineData(
        "Work",
        "public static partial class S { [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Work(Next); } }")]
    [InlineData(
        "Work",
        "public static partial class S { [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Work(Next); } }"
            + "[Step] public sealed partial record Run { private IStep<int> Execute() => Other(Load()); }")]
    [InlineData(
        "Prepare",
        "public static partial class S { [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Prepare().Then(_ => Provide(Next, Scope.Instance)); } }")]
    [InlineData(
        "Prepare",
        "public static partial class S { [Step] public sealed partial record Between { private IStep<int> Execute() => Prepare(); } }"
            + "public static partial class S { [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Between().Then(_ => Provide(Next, Scope.Instance)); } }")]
    // Another wrapper is still suggested, also when a step calls the caller inside it.
    [InlineData(
        "Prepare",
        "public static partial class S { [Step] public sealed partial record Other<T>(IStep<T> Next) { private IStep<T> Execute() => Prepare().Then(_ => Provide(Next, Scope.Instance)); } }"
            + "public static partial class S { [Step] public sealed partial record Open<T>(IStep<T> Next) { private IStep<T> Execute() => Provide(Next, Scope.Instance); } }"
            + "[Step] public sealed partial record Run { private IStep<int> Execute() => Open(Prepare()); }",
        "global::App.S.Open(Commit())")]
    public void Report_Should_NotSuggestAWrapper_When_ItCallsTheReportedStep(
        string caller,
        string others,
        string suggestion = "")
    {
        // arrange
        var source =
            Header
            + """
                using static App.SExtensions;
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, Requires<Scope>] public readonly partial record struct Commit { private void Execute() { } }
                    [Step] public readonly partial record struct Load { private Result<int> Execute() => Ok(1); }
                }

                """
            + (
                caller == "Work"
                    ? "public static partial class S { [Step] public sealed partial record Work<T>(IStep<T> Next) { private IStep<T> Execute() => Provide(Next, Scope.Instance).Do(_ => Commit()); } }\n"
                    : "public static partial class S { [Step] public sealed partial record Prepare { private IStep<int> Execute() => Load().Do(_ => Commit()); } }\n")
            + others;

        // act
        var issue = Assert.Single(new CompilationTest(source).Run().GeneratorDiagnostics);

        // assert
        var repair = suggestion.Length == 0 ? "Provide(Commit(), Scope.Instance)" : suggestion;
        Assert.Equal("FOAM501", issue.Id);
        Assert.Equal(suggestion, issue.Properties["foam.fix"]);
        Assert.DoesNotContain("Other", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Contains(
            suggestion.Length == 0 ? "'Flow.Provide' opens the scope with a value of that type." : $"'{suggestion}'",
            issue.GetMessage(),
            StringComparison.Ordinal);
        var span = issue.Location.SourceSpan;
        new CompilationTest(source[..span.Start] + repair + source[span.End..]).Run().AssertValid();
    }

    [Fact]
    public void Report_Should_NotSuggestAWrapperThatIsNotGeneric_When_ItCallsTheReportedStep()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                using static App.SExtensions;
                namespace App;
                public static partial class S
                {
                    [Step] public sealed partial record Audit(IStep<int> Next) { private IStep<int> Execute() => Prepare().Then(_ => Next); }
                    [Step, Requires<Audit>] public readonly partial record struct Read { private Result<int> Execute() => Ok(1); }
                    [Step] public sealed partial record Prepare { private IStep<int> Execute() => Read(); }
                }
                """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM501", issue.Id);
        Assert.Equal("", issue.Properties["foam.fix"]);
        Assert.Contains(
            "Place 'Read()' inside the required 'Audit' scope.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Report_Should_UpdateTheSuggestion_When_AnotherFileMakesTheWrapperCallTheStep()
    {
        // arrange
        const string file = Header + "using static App.SExtensions;\nnamespace App;\n";
        const string wrapper =
            file
            + "public static partial class S { [Step] public sealed partial record Open<T>(IStep<T> Next) { private IStep<T> Execute() => Provide(Next, Scope.Instance); } }";
        var test = new CompilationTest(
            file
                + """
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, Requires<Scope>] public readonly partial record struct Read { private Result<int> Execute() => Ok(1); }
                    [Step] public sealed partial record Prepare { private IStep<int> Execute() => Read(); }
                }
                """);
        test.Add(wrapper, "Open.cs");
        var fixes = new List<string?> { ReadFix() };

        // act
        test.Replace(
            "Open.cs",
            wrapper
                .Replace("=> Provide(", "=> Prepare().Then(_ => Provide(", StringComparison.Ordinal)
                .Replace("Instance);", "Instance));", StringComparison.Ordinal));
        fixes.Add(ReadFix());
        test.Replace("Open.cs", wrapper);
        fixes.Add(ReadFix());

        // assert
        Assert.Equal(["global::App.S.Open(Read())", "", "global::App.S.Open(Read())"], fixes);

        string? ReadFix() => Assert.Single(test.Run().GeneratorDiagnostics).Properties["foam.fix"];
    }

    [Fact]
    public async Task Link_Should_FindTheScope_When_TheCallerIsRecursive()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                using static App.SExtensions;
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }

                public static partial class S
                {
                    [Step, Requires<Scope>]
                    public readonly partial record struct Read(int Id)
                    {
                        private Result<int> Execute() => Ok(Id);
                    }

                    [Step]
                    public sealed partial record Open<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Provide(Next, Scope.Instance);
                    }
                }

                [Step] public sealed partial record Count(int Left)
                {
                    private IStep<int> Execute() => Left == 0
                        ? Ok(0)
                        : Open(Read(Left)).Then(left => new App.Count(left - 1));
                }
                [Step] public sealed partial record Descend(int Left)
                {
                    private IStep<int> Execute() => Left == 0
                        ? Provide(Read(Left), Scope.Instance)
                        : Provide(Read(Left).Then(left => new Descend(left - 1)), Scope.Instance);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("Read(1)", "Read(2)", 0)]
    [InlineData("Use(1)", "Use(2)", 1)]
    public void Link_Should_WarnAboutSharedUse_When_BranchesReadTheScope(string left, string right, int warnings)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                using static App.SExtensions;
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, Requires<Scope>] public readonly partial record struct Read(int Id)
                    {
                        private async System.Threading.Tasks.ValueTask<int> Execute() { await System.Threading.Tasks.Task.Yield(); return Id; }
                    }
                    [Step, Requires<Scope>] public readonly partial record struct Use(int Id)
                    {
                        private async System.Threading.Tasks.ValueTask<int> Execute([Scoped] Scope scope) { await System.Threading.Tasks.Task.Yield(); return Id; }
                    }
                }
                [Step] public sealed partial record Run
                {
                    private IStep<(int, int)> Execute() => Provide(WhenAll({{left}}, {{right}}), Scope.Instance);
                }
                """);

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM512", warnings), issues.Select(d => d.Id));
    }

    [Theory]
    [InlineData("", "Transaction(Insert(Id))")]
    [InlineData("", "Insert(Id)", "FOAM501")]
    [InlineData("", "Outer(Id)", "FOAM501")]
    [InlineData("", "Transaction(Outer(Id))")]
    [InlineData(", Requires<TransactionScope>", "Insert(Id)", "FOAM603")]
    public void Link_Should_CheckAMessage_When_ItNeedsAScope(string attribute, string body, params string[] expected)
    {
        // arrange
        var source =
            Header
            + $$"""
                using Sales;
                using static Sales.SExtensions;
                using static App.SExtensions;
                namespace App;
                public static partial class S
                {
                    [Step, Requires<TransactionScope>] public sealed partial record Outer(int Id) { private IStep<int> Execute() => Insert(Id); }
                }
                [Step{{attribute}}] public sealed partial record Rename(int Id) : Mocha.Mediator.ICommand<Rename.Result>
                {
                    private IStep<int> Execute() => {{body}};
                }
                """;
        var local = new CompilationTest(source, withMocha: true);
        local.Add(Library, "Library.cs");
        var library = new CompilationTest(Library, "Library").Run().EmitReference(metadataOnly: true);
        var referenced = new CompilationTest(source, reference: library, withMocha: true);

        // act
        var issues = new[] { local.Run(), referenced.Run() }.Select(run => run.GeneratorDiagnostics).ToArray();

        // assert
        Assert.All(issues, run => Assert.Equal(expected, run.Select(d => d.Id)));
    }

    [Theory]
    [InlineData("internal", false)]
    [InlineData("internal", true)]
    [InlineData("public", false)]
    [InlineData("public", true)]
    public void Link_Should_ReadTheWrapper_When_TheReferencedScopeTypeIsNotVisible(string access, bool isGeneric)
    {
        // arrange
        var (signature, result) = isGeneric
            ? ("Open<T>(IStep<T> Next)", "IStep<T>")
            : ("Open(IStep<int> Next)", "IStep<int>");
        var library = new CompilationTest(
            Header
                + $$"""
                namespace Lib;
                {{access}} sealed class Hidden { public static Hidden Instance { get; } = new(); }
                public static partial class S
                {
                    [Step] public sealed partial record {{signature}} { private {{result}} Execute() => Provide(Next, Hidden.Instance); }
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            Header
                + """
                using Lib;
                using static App.SExtensions;
                namespace App;
                public static partial class S
                {
                    [Step] public readonly partial record struct Load(int Id) { private Result<int> Execute() => Ok(Id); }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => Lib.S.Open(Load(1)); }
                """,
            reference: library.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Transaction(Insert())")]
    [InlineData("Insert()", "global::Lib.S.Transaction(Insert())")]
    [InlineData(
        "Insert().Do(_ => Lib.S.Save())",
        "global::Lib.S.Transaction(Insert())",
        "global::Lib.S.Transaction(Lib.S.Save())")]
    public void Link_Should_RequireTheReferencedWrapper_When_TheInstanceOfAPublicScopeTypeIsInternal(
        string body,
        params string[] fixes)
    {
        // arrange
        var library = new CompilationTest(
            Header
                + """
                namespace Lib;
                public sealed class TransactionScope
                {
                    private TransactionScope() { }
                    internal static TransactionScope Instance { get; } = new();
                }
                public static partial class S
                {
                    [Step] public sealed partial record Transaction<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Provide(Next, TransactionScope.Instance);
                    }
                    [Step, Requires<TransactionScope>] public readonly partial record struct Save { private void Execute() { } }
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            Header
                + $$"""
                using static App.SExtensions;
                using static Lib.SExtensions;
                namespace App;
                public static partial class S
                {
                    [Step, Requires<Lib.TransactionScope>] public readonly partial record struct Insert { private Result<int> Execute() => Ok(1); }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => {{body}}; }
                """,
            reference: library.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(Errors(run.Output));
        Assert.All(run.GeneratorDiagnostics, issue => Assert.Equal("FOAM501", issue.Id));
        Assert.Equal(fixes, run.GeneratorDiagnostics.Select(issue => issue.Properties["foam.fix"]));
    }

    [Fact]
    public void Link_Should_FindTheScope_When_TheReferenceHasOnlyAnAlias()
    {
        // arrange
        var reference = (
            (PortableExecutableReference)
                new CompilationTest(Library, "Library").Run().EmitReference(metadataOnly: true)).WithAliases(["lib"]);
        var test = new CompilationTest(
            """
            extern alias lib;
            using Foam;
            using static Foam.Flow;
            using static lib::Sales.SExtensions;
            namespace Sales
            {
                public sealed class TransactionScope { public static TransactionScope Instance { get; } = new(); }
            }
            namespace App
            {
                public static partial class S
                {
                    [Step, Requires<lib::Sales.TransactionScope>] public readonly partial record struct Inside { private Result<int> Execute() => Ok(1); }
                }
                [Step] public sealed partial record Wrapped { private IStep<int> Execute() => Transaction(S.Inside()); }
                [Step] public sealed partial record Imported { private IStep<int> Execute() => Transaction(Insert(1)); }
                [Step] public sealed partial record Direct { private IStep<int> Execute() => Provide(S.Inside(), lib::Sales.TransactionScope.Instance); }
                [Step] public sealed partial record Other { private IStep<int> Execute() => Provide(S.Inside(), Sales.TransactionScope.Instance); }
            }
            """,
            reference: reference);

        // act
        var issues = test.Run(allowAuthoredErrors: true).GeneratorDiagnostics;

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM501", issue.Id);
        var line = issue.Location.GetLineSpan().StartLinePosition.Line;
        Assert.Contains(
            "record Other",
            test.Compilation.SyntaxTrees[0].GetText(TestContext.Current.CancellationToken).Lines[line].ToString(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData(
        "[Step] public sealed partial record Broken<T>(IStep<T> Next) { private IStep<T> Execute() => Provide(Next, Scope.Instance).Do(_ => S.Inside()); }")]
    public void Report_Should_SuggestProvide_When_NoWrapperOpensTheScope(string other)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, Requires<Scope>] public readonly partial record struct Inside { private Result<int> Execute() => Ok(1); }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => S.Inside(); }

                """
                + other);

        // act
        var issue = Assert.Single(
            test.Run().GeneratorDiagnostics,
            issue =>
                test.Compilation.SyntaxTrees[0]
                    .GetText(TestContext.Current.CancellationToken)
                    .Lines[issue.Location.GetLineSpan().StartLinePosition.Line]
                    .ToString()
                    .Contains("record Run", StringComparison.Ordinal));

        // assert
        Assert.Equal(
            "'S.Inside()' requires enclosing scope 'Scope'. The path 'around S.Inside()' does not enter that scope. "
                + "Place 'S.Inside()' inside the required 'Scope' scope. "
                + "Unless 'Scope' is a wrapper, 'Flow.Provide' opens the scope with a value of that type."
                + DiagnosticMessages.Docs("FOAM501"),
            issue.GetMessage());
    }

    [Theory]
    [InlineData("Requires<Scope>")]
    [InlineData("Requires<Open>")]
    public void Report_Should_NameOnlyTheWrapper_When_TheWrapperHasItsOwnError(string attribute)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                using static App.SExtensions;
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step, {{attribute}}] public readonly partial record struct Inside { private Result<int> Execute() => Ok(1); }
                    [Step] public sealed partial record Open(IStep<int> Next)
                    {
                        private IStep<int> Execute() => Provide(Next.Do(_ => (IStep<int>)null!), Scope.Instance);
                    }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => Open(Inside()); }
                """);

        // act
        var issues = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(["FOAM201"], issues.Select(d => d.Id));
    }

    [Fact]
    public void Link_Should_ReportNothing_When_NothingProvidesTheTypeAndNothingCallsTheStep()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                namespace App;
                public sealed class Scope;
                [Step, Requires<Scope>] public readonly partial record struct Inside { private Result<int> Execute() => Ok(1); }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_UpdateCallers_When_TheProvidedTypeChangesInAnotherFile()
    {
        // arrange
        const string file = Header + "using static App.SExtensions;\nnamespace App;\n";
        const string wrapper =
            file
            + "public static partial class S { [Step] public sealed partial record Open<T>(IStep<T> Next) { private IStep<T> Execute() => Provide(Next, A.Instance); } }";
        const string inside =
            file
            + "public static partial class S { [Step, Requires<A>] public readonly partial record struct Inside { private Result<int> Execute() => Ok(1); } }";
        var test = new CompilationTest(
            file
                + """
                public sealed class A { public static A Instance { get; } = new(); }
                public sealed class B { public static B Instance { get; } = new(); }
                """);
        test.Add(
            file + "[Step] public sealed partial record Good { private IStep<int> Execute() => Open(Inside()); }",
            "Good.cs");
        test.Add(
            file + "[Step] public sealed partial record Bad { private IStep<int> Execute() => Inside(); }",
            "Bad.cs");
        test.Add(wrapper, "Open.cs");
        test.Add(inside, "Inside.cs");
        var log = new List<string>();

        // act
        Record();
        Edit("Open.cs", wrapper.Replace("A.Instance", "B.Instance", StringComparison.Ordinal));
        Edit("Inside.cs", inside.Replace("Requires<A>", "Requires<B>", StringComparison.Ordinal));
        Edit("Open.cs", wrapper.Replace("Provide(Next, A.Instance)", "Next", StringComparison.Ordinal));
        Edit("Inside.cs", inside.Replace(", Requires<A>", "", StringComparison.Ordinal));
        Edit("Inside.cs", inside);
        Edit("Open.cs", wrapper);

        // assert
        Assert.Equal(["Bad", "Bad,Good", "Bad", "Bad,Good", "", "Bad,Good", "Bad"], log);

        void Edit(string path, string source)
        {
            test.Replace(path, source);
            Record();
        }

        void Record()
        {
            var run = test.Run();
            var fresh = test.RunFresh();
            Assert.Equal(
                fresh.GeneratorDiagnostics.Select(d => d.ToString()),
                run.GeneratorDiagnostics.Select(d => d.ToString()));
            Assert.Equal(
                fresh.Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString())),
                run.Result.GeneratedSources.Select(source => (source.HintName, source.SourceText.ToString())));
            Assert.All(run.GeneratorDiagnostics, d => Assert.Equal("FOAM501", d.Id));
            log.Add(
                string.Join(
                    ",",
                    run.GeneratorDiagnostics.Select(d => d.Location.GetLineSpan().Path[..^3])
                        .Order(StringComparer.Ordinal)));
        }
    }

    [Fact]
    public async Task Run_Should_NotCheckTheScope_When_AnExecutorRunsTheStep()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                namespace App;
                public sealed class Scope;
                [Step, Requires<Scope>] public sealed partial record Inside { private Result<int> Execute() => Ok(1); }
                [Step] public sealed partial record Read { private Result<int> Execute([Scoped] Scope scope) => Ok(1); }
                """);
        var context = new AssemblyLoadContext("ProvidedScopeEntry", isCollectible: true);
        try
        {
            // act
            var run = test.Run();
            run.AssertValid();
            using var stream = new MemoryStream();
            Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
            stream.Position = 0;
            var assembly = context.LoadFromStream(stream);
            var inside = await TestExecutor.ExecuteAsync(
                (IStep<int>)Activator.CreateInstance(assembly.GetType("App.Inside")!)!,
                cancellationToken: TestContext.Current.CancellationToken);
            var scoped = await Record.ExceptionAsync(async () =>
                await TestExecutor.ExecuteAsync(
                    (IStep<int>)Activator.CreateInstance(assembly.GetType("App.Read")!)!,
                    cancellationToken: TestContext.Current.CancellationToken)
            );

            // assert
            Assert.Equal(1, inside.Value);
            Assert.Contains("FOAM905", scoped?.ToString() ?? "", StringComparison.Ordinal);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Run_Should_UseTheReplacement_When_AStepOrItsScopeIsReplaced()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                using System.Threading.Tasks;
                using static App.SExtensions;
                namespace App;
                public sealed class Scope { public static Scope Instance { get; } = new(); }
                public static partial class S
                {
                    [Step] public sealed partial record Open<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Provide(Next, Scope.Instance);
                    }
                    [Step, Requires<Scope>] public readonly partial record struct Inside(int Id) { private int Execute() => Id; }
                    [Step, Requires<Scope>] public readonly partial record struct Read
                    {
                        private int Execute([Scoped] Scope scope) => ReferenceEquals(scope, Scope.Instance) ? 1 : 0;
                    }
                }
                [Step] public sealed partial record CallInside { private IStep<int> Execute() => Open(Inside(1)); }
                [Step] public sealed partial record CallRead { private IStep<int> Execute() => Open(Read()); }

                public static class Runs
                {
                    private static readonly StepReplacement s_inside = App.S.Inside.Replace((step, context) => new(step.Id + 10));
                    // Runs the child without the scope.
                    private static readonly StepReplacement s_open =
                        App.S.Open<int>.Replace((step, context) => context.InvokeAsync(step.Next));

                    public static Task<int> Original() => Run(new CallInside());
                    public static Task<int> Replaced() => Run(new CallInside(), s_inside);
                    public static Task<int> WithoutScope() => Run(new CallInside(), s_open);
                    public static Task<int> Scoped() => Run(new CallRead());
                    public static Task<int> ScopedWithoutScope() => Run(new CallRead(), s_open);

                    private static async Task<int> Run(IStep<int> step, params StepReplacement[] replacements)
                        => (await new StepExecutor(new StepRuntime([], replacements)).ExecuteAsync(step)).Value;
                }
                """);
        var context = new AssemblyLoadContext("ProvidedScopeReplacement", isCollectible: true);
        try
        {
            var run = test.Run();
            run.AssertValid();
            using var stream = new MemoryStream();
            Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
            stream.Position = 0;
            var runs = context.LoadFromStream(stream).GetType("App.Runs")!;

            // act
            var original = await RunAsync("Original");
            var replaced = await RunAsync("Replaced");
            var withoutScope = await RunAsync("WithoutScope");
            var scoped = await RunAsync("Scoped");
            var missing = await Record.ExceptionAsync(() => RunAsync("ScopedWithoutScope"));

            // assert
            Assert.Equal([1, 11, 1, 1], [original, replaced, withoutScope, scoped]);
            Assert.Contains("FOAM905", missing?.ToString() ?? "", StringComparison.Ordinal);

            Task<int> RunAsync(string name) => (Task<int>)runs.GetMethod(name)!.Invoke(null, [])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static IEnumerable<Diagnostic> Errors(Compilation compilation)
        => compilation
            .GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error);
}
