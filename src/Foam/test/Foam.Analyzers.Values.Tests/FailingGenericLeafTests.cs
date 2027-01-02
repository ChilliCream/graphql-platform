using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks a generic leaf that can fail: one check for many conditions, with an error of its own.
/// Each call runs with the leaf in the same project and in a referenced one.
/// </summary>
public sealed class FailingGenericLeafTests
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        """;

    private const string Checks = Usings + """
        namespace Checks;

        public interface ISession { string User { get; } }
        public interface IAuthorizationService
        {
            Task<bool> HasPermissionAsync(ISession session, object resource, string permission, CancellationToken token);
        }
        public interface IPermissionProof { static abstract string Permission { get; } }
        public sealed class Readable : IPermissionProof { public static string Permission => "read"; }
        public sealed class Writable : IPermissionProof { public static string Permission => "write"; }
        public sealed record Entry(int Id);
        public sealed record UnauthorizedOperation;
        public sealed record DeniedFor<T>(T Value);

        public static partial class S
        {
            [Step] public readonly partial record struct Load(int Id) { private Entry Execute() => new(Id); }
            [Step] public readonly partial record struct Read([Requires<Readable>] Entry Entry)
            {
                private string Execute() => $"read {Entry.Id}";
            }
            [Step] public readonly partial record struct Write([Requires<Writable>] Entry Entry)
            {
                private string Execute() => $"wrote {Entry.Id}";
            }
            [Step]
            public readonly partial record struct RequirePermission<TProof>(
                ISession Session,
                [Proves(nameof(TProof))] object Resource)
                where TProof : IPermissionProof
            {
                private async Task<Result<Unit>> Execute(
                    IAuthorizationService authorization,
                    CancellationToken cancellationToken)
                {
                    if (!await authorization.HasPermissionAsync(Session, Resource, TProof.Permission, cancellationToken))
                    {
                        return Error(new UnauthorizedOperation());
                    }

                    return Ok();
                }
            }
        }

        """;

    // A user has the one permission that is the name of the user.
    private const string Application = """
        public sealed record Session(string User) : ISession;
        public sealed class Services : IServiceProvider, IAuthorizationService
        {
            public object? GetService(Type type) => type == typeof(IAuthorizationService) ? this : null;

            public async Task<bool> HasPermissionAsync(
                ISession session, object resource, string permission, CancellationToken token)
            {
                await Task.Yield();
                return session.User == permission && resource is Entry;
            }
        }

        """;

    [Theory]
    [InlineData("from e in Load(Id) where RequirePermission<Readable>(Session, e) from t in Read(e) select t")]
    [InlineData("from e in Load(Id) where new S.RequirePermission<Readable>(Session, e) from t in Read(e) select t")]
    [InlineData("Load(Id).Do(e => RequirePermission<Readable>(Session, e)).Then(e => Read(e))")]
    [InlineData(
        "Load(Id).Do(e => RequirePermission<Readable>(Session, e).MapError(_ => new Hidden())).Then(e => Read(e))")]
    [InlineData(
        "from e in Load(Id) where RequirePermission<Readable>(Session, e) "
            + "where RequirePermission<Writable>(Session, e) from r in Read(e) from w in Write(e) select r + w")]
    public void Link_Should_AcceptTheValue_When_TheCheckProvesTheTypeArgument(string plan)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(Caller(plan), fromReference).Run();

            // assert
            result.AssertValid();
        }
    }

    [Theory]
    // The check proves another condition.
    [InlineData("from e in Load(Id) where RequirePermission<Writable>(Session, e) from t in Read(e) select t")]
    [InlineData("from e in Load(Id) where new S.RequirePermission<Writable>(Session, e) from t in Read(e) select t")]
    [InlineData("Load(Id).Do(e => RequirePermission<Writable>(Session, e)).Then(e => Read(e))")]
    [InlineData("from e in Load(Id) where RequirePermission<Readable>(Session, e) from t in Write(e) select t")]
    [InlineData(
        "Load(Id).Do(e => RequirePermission<Writable>(Session, e).MapError(_ => new Hidden())).Then(e => Read(e))")]
    // Nothing checks the entry.
    [InlineData("Load(Id).Then(e => Read(e))")]
    // The check covers another entry.
    [InlineData(
        "from e in Load(Id) from o in Load(2) where RequirePermission<Readable>(Session, o) from t in Read(e) select t")]
    // The denial turns into a success.
    [InlineData("Load(Id).Do(e => RequirePermission<Readable>(Session, e).OrElse(_ => Ok())).Then(e => Read(e))")]
    [InlineData(
        "from e in Load(Id) where RequirePermission<Readable>(Session, e).OrElse(_ => Ok()) from t in Read(e) select t")]
    public void Link_Should_RequireTheCheck_When_TheDenialOrTheTypeArgumentDoesNotFit(string plan)
        => AssertDiagnostics(Caller(plan), "FOAM401");

    [Theory]
    [InlineData("RequirePermission<Readable>(Session, Entry)", "")]
    [InlineData("RequirePermission<Writable>(Session, Entry)", "FOAM402")]
    [InlineData("RequirePermission<Readable>(Session, Entry).OrElse(_ => Ok())", "FOAM402")]
    public void Link_Should_VerifyTheGuarantee_When_ACompositionDeclaresEnsures(string plan, string expected)
        => AssertDiagnostics(
            $$"""
            [Step] public sealed partial record CanRead(ISession Session, [Ensures<Readable>] Entry Entry)
            {
                private IStep<Unit> Execute() => {{plan}};
            }
            """,
            expected);

    [Theory]
    [InlineData("read", "read 1, read 1, ok")]
    [InlineData("write", "unauthorized, hidden, unauthorized")]
    public async Task Execute_Should_ReturnTheErrorOfTheCheck_When_ThePermissionIsMissing(string user, string expected)
    {
        const string source = Application + """
            [Step] public sealed partial record ReadEntry(ISession Session, int Id)
            {
                private IStep<string> Execute()
                    => from entry in Load(Id)
                       where RequirePermission<Readable>(Session, entry)
                       from text in Checks.S.Read(entry)
                       select text;
            }
            [Step] public sealed partial record ReadHidden(ISession Session, int Id)
            {
                private IStep<string> Execute()
                    => from entry in Load(Id)
                       where RequirePermission<Readable>(Session, entry).MapError(_ => new Hidden())
                       from text in Checks.S.Read(entry)
                       select text;
            }
            public static class Probe
            {
                public static async Task<string> Run(string user)
                {
                    var executor = new StepExecutor(new Services());
                    var session = new Session(user);
                    var plain = await executor.ExecuteAsync(new App.ReadEntry(session, 1)) switch
                    {
                        string text => text,
                        UnauthorizedOperation => "unauthorized"
                    };
                    var mapped = await executor.ExecuteAsync(new App.ReadHidden(session, 1)) switch
                    {
                        string text => text,
                        Hidden => "hidden"
                    };
                    S.RequirePermission<Readable>.Result result =
                        await executor.ExecuteAsync(RequirePermission<Readable>(session, new Entry(1)));
                    var direct = result switch
                    {
                        Unit => "ok",
                        UnauthorizedOperation => "unauthorized"
                    };
                    return $"{plain}, {mapped}, {direct}";
                }
            }
            """;

        await AssertOutputAsync(source, leaf: "", user, expected);
    }

    [Theory]
    [InlineData(
        "Measure<T>(T Value) { private Task<Result<int>> Execute() "
            + "=> Task.FromResult<Result<int>>(Value is null ? Error(new Missing()) : Ok(Value.ToString()!.Length)); }",
        "Measure(\"four\")",
        "4")]
    [InlineData(
        "Measure<T>(T Value) { private async ValueTask<Result<int>> Execute() { await Task.Yield(); "
            + "return Value is null ? Error(new Missing()) : Ok(Value.ToString()!.Length); } }",
        "Measure<string?>(null)",
        "Missing { }")]
    [InlineData(
        "Measure<T>(T Value) where T : class { private Result<int> Execute() => Error(new DeniedFor<int>(7)); }",
        "Measure(\"four\")",
        "DeniedFor { Value = 7 }")]
    [InlineData(
        "Measure<T>(T Value) where T : notnull { private Result<List<int>> Execute() => Ok(new List<int> { 1, 2 }); }",
        "Measure(5).Map(list => list.Count)",
        "2")]
    [InlineData(
        "Check<T, TProof>([Proves(nameof(TProof))] T Value) where T : notnull where TProof : IPermissionProof "
            + "{ private Result<Unit> Execute() => TProof.Permission == \"read\" ? Ok() : Error(new Missing()); }",
        "Load(1).Do(e => Check<Entry, Readable>(e)).Then(e => Read(e)).Map(text => text.Length)",
        "6")]
    [InlineData(
        "Check<T, TProof>([Proves(nameof(TProof))] T Value) where T : notnull where TProof : IPermissionProof "
            + "{ private Result<Unit> Execute() => TProof.Permission == \"read\" ? Ok() : Error(new Missing()); }",
        "Load(1).Do(e => Check<Entry, Writable>(e)).Then(e => Write(e)).Map(text => text.Length)",
        "Missing { }")]
    [InlineData(
        "Describe<T, TProof>(T Value) where TProof : IPermissionProof "
            + "{ private int Execute() => TProof.Permission.Length; }",
        "Describe<string, Writable>(\"\")",
        "5")]
    public async Task Generate_Should_RunTheLeaf_When_TheResultNamesNoTypeParameter(
        string leaf,
        string plan,
        string expected)
    {
        var source = $$"""
            [Step] public sealed partial record Compute
            {
                private IStep<int> Execute() => {{plan}};
            }
            public static class Probe
            {
                public static async Task<string> Run(string user)
                {
                    IStep<int> step = new App.Compute();
                    var result = await new StepExecutor().ExecuteAsync<int>(step);
                    return result.IsOk ? result.Value.ToString() : result.Error.Value.ToString()!;
                }
            }
            """;

        await AssertOutputAsync(
            source,
            "public sealed record Missing;\npublic static partial class S { [Step] public sealed partial record "
                + leaf
                + " }",
            user: "",
            expected);
    }

    [Theory]
    [InlineData("T", "Foam.Result<T>", "Ok(Value)")]
    [InlineData("List<T>", "Foam.Result<System.Collections.Generic.List<T>>", "Ok(new List<T> { Value })")]
    [InlineData("T[]", "Foam.Result<T[]>", "Ok(new[] { Value })")]
    [InlineData("Outer<T>.Inner", "Foam.Result<Outer<T>.Inner>", "Ok(new Outer<T>.Inner())")]
    [InlineData("T*[]", "Foam.Result<T*[]>", "Ok(new T*[0])")]
    public async Task Inspect_Should_NameTheValueType_When_ItDependsOnATypeParameter(
        string value,
        string result,
        string body)
    {
        await AssertRejectedAsync(
            $"A<T>(T Value) where T : unmanaged {{ private unsafe Result<{value}> Execute() => {body}; }}",
            $"Found '{result} Execute()'. Its value type '{value}' depends on a type parameter. " + ClosedResult);
        await AssertRejectedAsync(
            $"A<T>(T Value) where T : unmanaged {{ private unsafe Task<Result<{value}>> Execute() "
                + $"=> Task.FromResult<Result<{value}>>({body}); }}",
            $"Found 'System.Threading.Tasks.Task<{result}> Execute()'. Its value type '{value}' depends on a type "
                + "parameter. "
                + ClosedResult);
    }

    [Theory]
    [InlineData("T", "Error(Value)")]
    [InlineData("DeniedFor<T>", "Error(new DeniedFor<T>(Value))")]
    [InlineData("DeniedFor<T>", "Value is null ? Error(new Missing()) : Error(new DeniedFor<T>(Value))")]
    [InlineData("DeniedFor<T>", "Value is null ? Error(new DeniedFor<T>(Value)) : Error(new Missing())")]
    [InlineData("DeniedFor<T>", "Value is null ? Ok(1) : Error(new DeniedFor<T>(Value))")]
    [InlineData("DeniedFor<T>", "Value is null ? Error(new DeniedFor<T>(Value)) : Error(new Outer<T>.Inner())")]
    [InlineData("Outer<T>.Inner", "Error(new Outer<T>.Inner())")]
    public Task Inspect_Should_NameTheErrorType_When_ItDependsOnATypeParameter(string error, string body)
        => AssertRejectedAsync(
            $"A<T>(T Value) {{ private Result<int> Execute() => {body}; }}",
            $"Found 'Foam.Result<int> Execute()'. Its error type '{error}' depends on a type parameter. "
                + ClosedResult);

    [Theory]
    [InlineData("int", "1")]
    [InlineData("Foam.Result<int>", "Ok(1)")]
    public Task Inspect_Should_CountTheTypeParameters_When_AGenericLeafHasMoreThanTwo(string result, string body)
        => AssertRejectedAsync(
            $"A<T, TLabel, TKind> {{ private {result} Execute() => {body}; }}",
            $"Found '{result} Execute()'. It has 3 type parameters. Use at most two type parameters.");

    [Theory]
    [InlineData("Compose<T>(T Value) { private IStep<T> Execute() => Ok(Value); }")]
    [InlineData("Compose<T>(int Id) { private IStep<Entry> Execute() => Load(Id); }")]
    [InlineData("Compose<T, TProof>(IStep<T> Next) where TProof : IPermissionProof { private IStep<T> Execute() => Next; }")]
    [InlineData("Compose<T>(IStep<T> Next) { private Result<int> Execute() => Ok(1); }")]
    public async Task Inspect_Should_RejectTheWrapper_When_AGenericStepIsNotALeaf(string step)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest("[Step] public sealed partial record " + step, fromReference).Run();

            // assert
            var issue = Assert.Single(await result.AnalyzeAsync());
            Assert.Equal("FOAM505", issue.Id);
            Assert.StartsWith("'Compose' has an invalid wrapper signature.", issue.GetMessage());
        }
    }

    private const string ClosedResult =
        "In a generic leaf that can fail, use a value type and error types without type parameters, such as "
            + "'Result<Unit>'. A generic leaf that cannot fail can return any value.";

    private static async Task AssertRejectedAsync(string leaf, string message)
    {
        // arrange
        var source = Usings
            + "public sealed record Missing;\npublic sealed record DeniedFor<T>(T Value);\n"
            + "public static class Outer<T> { public sealed record Inner; }\n"
            + "[Step] public sealed partial record "
            + leaf;
        var test = new CompilationTest(source);
        test.SetOptions(test.Compilation.Options.WithAllowUnsafe(true));

        // act
        var result = test.Run();

        // assert
        var issue = Assert.Single(await result.AnalyzeAsync());
        Assert.Equal(source.Length - leaf.Length, issue.Location.SourceSpan.Start);
        Assert.Equal(
            ("FOAM505", "Invalid wrapper signature", DiagnosticSeverity.Error),
            (issue.Id, issue.Descriptor.Title.ToString(), issue.Severity));
        Assert.Equal(
            $"The generic leaf 'A' has an unsupported signature. {message} "
                + "See https://chillicream.com/docs/foam/diagnostics/foam505 or docs/diagnostics/foam505.md in the "
                + "Foam package.",
            issue.GetMessage());
        Assert.DoesNotContain(
            result.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static error => error.Severity == DiagnosticSeverity.Error);
    }

    private static async Task AssertOutputAsync(string source, string leaf, string user, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // arrange
            var producer = fromReference ? new CompilationTest(Checks + leaf, "Checks").Run() : null;

            // act
            var result = CreateTest(source, producer, leaf).Run();

            // assert
            result.AssertValid();
            Assert.Empty(await result.AnalyzeAsync());
            Assert.Equal(expected, await ExecuteAsync(result, producer, user));
        }
    }

    private static void AssertDiagnostics(string source, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = CreateTest(source, fromReference).Run();

            // assert
            Assert.Equal(
                expected,
                string.Join(
                    ", ",
                    result.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal)));
            Assert.DoesNotContain(
                result.Output.GetDiagnostics(TestContext.Current.CancellationToken),
                static issue => issue.Severity == DiagnosticSeverity.Error);
        }
    }

    private static string Caller(string plan)
        => $$"""
        [Step] public sealed partial record Run(ISession Session, int Id)
        {
            private IStep<string> Execute() => {{plan}};
        }
        """;

    private static async Task<string> ExecuteAsync(RunResult consumer, RunResult? producer, string user)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            if (producer is not null)
            {
                Load(context, producer);
            }

            var run = Load(context, consumer).GetType("App.Probe")!.GetMethod("Run")!;
            return await (Task<string>)run.Invoke(null, [user])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static CompilationTest CreateTest(string source, bool fromReference)
        => CreateTest(source, fromReference ? new CompilationTest(Checks, "Checks").Run() : null, leaf: "");

    private static CompilationTest CreateTest(string source, RunResult? producer, string leaf)
    {
        var test = new CompilationTest(
            Usings
                + """
                using Checks;
                using static Checks.SExtensions;

                namespace App;

                public sealed record Hidden;

                """
                + source,
            reference: producer?.EmitReference());
        if (producer is null)
        {
            test.Add(Checks + leaf, "Checks.cs");
        }
        return test;
    }
}
