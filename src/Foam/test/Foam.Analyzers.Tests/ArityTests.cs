using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class ArityTests
{
    private const string Header =
        "using Foam; using static App.FirstExtensions; using static App.SecondExtensions; "
        + "using static App.ThirdExtensions; namespace App;\n";

    private const string Source = """
        public sealed record Lost;
        public sealed record DeniedA;
        public sealed record DeniedB;
        public static partial class FirstExtensions;
        public static partial class SecondExtensions;
        public static partial class ThirdExtensions;

        [Step]
        public sealed partial record Source(int Id)
        {
            private Result<int> Execute() => Id == 0 ? Flow.Error(new Lost()) : Flow.Ok(Id);
        }

        [Step]
        public sealed partial record VerifyA
        {
            private Result<Unit> Execute() => Flow.Error(new DeniedA());
        }

        [Step]
        public sealed partial record VerifyB
        {
            private Result<Unit> Execute() => Flow.Error(new DeniedB());
        }
        """;

    private const string Plain = """
        public sealed record DeniedPlain;

        public static partial class First
        {
            [Step]
            public sealed partial record Choose(int Id)
            {
                private Result<int> Execute() => Flow.Error(new DeniedPlain());
            }
        }
        """;

    private const string Single = """
        public static partial class Second
        {
            [Step]
            public sealed partial record Choose<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Do(new VerifyA());
            }
        }
        """;

    private const string Double = """
        public static partial class Third
        {
            [Step]
            public sealed partial record Choose<T, TState>(IStep<T> Child, TState State)
            {
                private IStep<T> Execute() => Child.Do(new VerifyB());
            }
        }
        """;

    private static readonly (string Name, string Body, string Errors, string Failure)[] s_plain =
    [
        ("PlainConstructor", "new First.Choose(Id)", "App.DeniedPlain", "App.DeniedPlain"),
        ("PlainFactory", "Choose(Id)", "App.DeniedPlain", "App.DeniedPlain"),
        ("PlainQualified", "global::App.First.Choose(Id)", "App.DeniedPlain", "App.DeniedPlain"),
        ("PlainMethodGroup", "Flow.Ok(Id).Then(Choose)", "App.DeniedPlain", "App.DeniedPlain"),
        ("PlainExplicitPayload", "Flow.Ok<int>(Id).Then(Choose)", "App.DeniedPlain", "App.DeniedPlain"),
        ("PlainLiteralPayload", "Flow.Ok(42).Then(Choose)", "App.DeniedPlain", "App.DeniedPlain")
    ];

    private static readonly (string Name, string Body, string Errors, string Failure)[] s_single =
    [
        ("SingleConstructor", "new Second.Choose<int>(new Source(Id))", "App.DeniedA, App.Lost", "App.DeniedA"),
        ("SingleExplicit", "Second.Choose<int>(new Source(Id))", "App.DeniedA, App.Lost", "App.DeniedA"),
        ("SingleInferred", "Choose(new Source(Id))", "App.DeniedA, App.Lost", "App.DeniedA"),
        ("SingleExtension", "new Source(Id).Choose()", "App.DeniedA, App.Lost", "App.DeniedA")
    ];

    private static readonly (string Name, string Body, string Errors, string Failure)[] s_double =
    [
        (
            "DoubleConstructor",
            "new Third.Choose<int, string>(new Source(Id), \"state\")",
            "App.DeniedB, App.Lost",
            "App.DeniedB"),
        (
            "DoubleExplicit",
            "Third.Choose<int, string>(new Source(Id), \"state\")",
            "App.DeniedB, App.Lost",
            "App.DeniedB"),
        (
            "DoubleInferred",
            "Third.Choose(state: \"state\", child: new Source(Id))",
            "App.DeniedB, App.Lost",
            "App.DeniedB"),
        ("DoubleExtension", "new Source(Id).Choose(\"state\")", "App.DeniedB, App.Lost", "App.DeniedB"),
        (
            "DoubleExtensionExplicit",
            "new Source(Id).Choose<int, string>(\"state\")",
            "App.DeniedB, App.Lost",
            "App.DeniedB")
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_MatchTheExecutingRecord_When_ThreeAritiesShareAName(bool reverse)
    {
        // arrange
        var test = new CompilationTest(Header + Source);
        if (reverse)
        {
            test.Add(Header + Double, "Double.cs");
            test.Add(Header + Single, "Single.cs");
            test.Add(Header + Plain, "Plain.cs");
        }
        else
        {
            test.Add(Header + Plain, "Plain.cs");
            test.Add(Header + Single, "Single.cs");
            test.Add(Header + Double, "Double.cs");
        }
        var cases = s_plain.Take(1).Concat(s_single.Take(2)).Concat(s_double.Where(static item =>
            item.Name is "DoubleConstructor" or "DoubleExplicit" or "DoubleExtensionExplicit")).ToArray();
        AddCallers(test, cases);

        // act
        var run = test.Run();

        // assert
        await AssertContractsAsync(run, cases);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RestoreContracts_When_SameNameAritiesAreAddedAndRemoved(bool startWithWrapper)
    {
        // arrange
        var test = new CompilationTest(Header + Source);
        var originalCases = startWithWrapper ? s_single : s_plain;
        test.Add(Header + (startWithWrapper ? Single : Plain), "Original.cs");
        AddCallers(test, originalCases);
        var original = test.Run();

        // act
        test.Add(Header + (startWithWrapper ? Plain : Single), "Added.cs");
        test.Add(Header + Double, "Double.cs");
        var added = test.Run();
        var fresh = test.RunFresh();
        test.Remove("Double.cs");
        test.Remove("Added.cs");
        var restored = test.Run();

        // assert
        await AssertContractsAsync(original, originalCases);
        if (startWithWrapper)
        {
            // Only the extension form does not choose between the arities.
            var issue = Assert.Single(added.GeneratorDiagnostics);
            Assert.Equal("FOAM202", issue.Id);
            Assert.Contains("'new Source(Id).Choose()'", issue.GetMessage(), StringComparison.Ordinal);
        }
        else
        {
            await AssertContractsAsync(added, originalCases);
        }
        await AssertContractsAsync(restored, originalCases);
        Assert.Equal(added.GeneratorDiagnostics.Select(issue => issue.ToString()),
            fresh.GeneratorDiagnostics.Select(issue => issue.ToString()));
        Assert.Equal(GetGeneratedFiles(fresh), GetGeneratedFiles(added));
        Assert.Equal(GetGeneratedFiles(original), GetGeneratedFiles(restored));
    }

    [Fact]
    public async Task Link_Should_KeepDependenciesDistinct_When_ARecordCallsAnotherArity()
    {
        // arrange
        const string header = "using Foam; namespace App;\n";
        var test = new CompilationTest(
            header
                + """
                public sealed record Missing;

            [Step]
            public sealed partial record Source
            {
                private Result<int> Execute() => Flow.Error(new Missing());
            }

            [Step]
            public sealed partial record Choose
            {
                private IStep<int> Execute() => new Choose<int>(new Source());
            }

            [Step]
            public sealed partial record Choose<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Map(value => value);
            }
            """);
        var cases = new[] { ("Caller", "new Choose()", "App.Missing", "App.Missing") };
        test.Add(header + CreateCaller("Caller", "new Choose()"), "Caller.cs");

        // act
        var run = test.Run();

        // assert
        await AssertContractsAsync(run, cases);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Choose(new Source(Id), 1, 2)")]
    [InlineData("new Source(Id).Choose(1, 2)")]
    public async Task Link_Should_DiagnoseTheCall_When_GeneratedOverloadsCannotBeDistinguished(string call)
    {
        // arrange
        var test = new CompilationTest(Header + Source);
        test.Add(Header + Single.Replace("IStep<T> Child", "IStep<T> Child, T First, int Second"), "Single.cs");
        test.Add(Header + Double.Replace("TState State", "int First, TState Second"), "Double.cs");
        AddCallers(test, [("Caller", call, "", "")]);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        var source = run.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path);
        Assert.Equal("FOAM202", issue.Id);
        Assert.StartsWith($"'{call}' in 'App.Caller' matches multiple steps.", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(call, source.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Null(run.Output.GetTypeByMetadataName("App.Caller+Error"));
    }

    [Fact]
    public async Task Link_Should_UseTheSelectedArity_When_ContractsComeFromMetadata()
    {
        // arrange
        var producer = new CompilationTest(Header + Source, "Producer");
        producer.Add(Header + Single, "Single.cs");
        producer.Add(Header + Double, "Double.cs");
        producer.Add(Header + Plain, "Plain.cs");
        var reference = producer.Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest("""
            using App;
            using Foam;

            namespace Consumer;

            [Step]
            public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => new First.Choose(Id)
                    .Then(value => global::App.Second.Choose<int>(new Source(value)))
                    .Then(value => new Source(value).Choose<int, string>("state"));
            }
            """, reference: reference);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(["App.DeniedA", "App.DeniedB", "App.DeniedPlain", "App.Lost"],
            GetContractErrors(run, "Consumer.Read"));
    }

    [Fact]
    public async Task Link_Should_KeepTheNearerScope_When_NoLocalOverloadFits()
    {
        // arrange
        var producer = new CompilationTest("""
            using Foam;
            namespace Outside;

            public sealed record Missing;

            public static partial class First
            {
                [Step]
                public sealed partial record Choose(int Id)
                {
                    private Result<int> Execute() => Flow.Error(new Missing());
                }
            }
            """, "Producer").Run();
        var test = new CompilationTest(Header + Source, reference: producer.EmitReference(metadataOnly: true));
        test.Add(Header + Single, "Single.cs");
        test.Add(Header + Double, "Double.cs");
        test.Add(
            """
            global using static Outside.FirstExtensions;
            using Foam;

            namespace App;

            using static App.SecondExtensions;
            using static App.ThirdExtensions;

            [Step]
            public sealed partial record Caller(int Id)
            {
                private IStep<int> Execute() => Choose(Id);
            }
            """, "Caller.cs");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM202", issue.Id);
        Assert.Contains("matches multiple steps", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Null(run.Output.GetTypeByMetadataName("App.Caller+Error"));
    }

    private static void AddCallers(
        CompilationTest test,
        IEnumerable<(string Name, string Body, string Errors, string Failure)> cases)
    {
        foreach (var (name, body, _, _) in cases)
        {
            test.Add(Header + $$"""
                [Step]
                public sealed partial record {{name}}(int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """, name + ".cs");
        }
    }

    private static (string Hint, string Source)[] GetGeneratedFiles(RunResult run)
        => run.Result.GeneratedSources.OrderBy(static item => item.HintName, StringComparer.Ordinal)
            .Select(static item => (item.HintName, item.SourceText.ToString())).ToArray();

    private static string[] GetContractErrors(RunResult run, string name)
        => run
            .Output.GetTypeByMetadataName(name + "+Error")!
            .GetUnionCaseFactories()
            .SelectMany(static ctor => ctor.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .Order(StringComparer.Ordinal).ToArray();

    private static async Task AssertContractsAsync(
        RunResult run,
        IEnumerable<(string Name, string Body, string Errors, string Failure)> cases)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: cancellationToken);
        Assert.Empty(emit.Diagnostics.Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        stream.Position = 0;
        var context = new AssemblyLoadContext("Arity", isCollectible: true);
        try
        {
            var assembly = context.LoadFromStream(stream);
            var expected = new List<(string Name, string Errors, string Failure)>();
            var actual = new List<(string Name, string Errors, string Failure)>();
            foreach (var (name, _, errors, failure) in cases)
            {
                expected.Add((name, errors, failure));
                var declared = string.Join(", ", GetContractErrors(run, "App." + name));
                var type = assembly.GetType("App." + name, throwOnError: true)!;
                var step = (IStep<int>)Activator.CreateInstance(type, 42)!;
                var result = await TestExecutor.ExecuteAsync(
                    step,
                    cancellationToken: TestContext.Current.CancellationToken);
                actual.Add((name, declared, result.IsOk ? "Ok" : result.Error.Type.FullName!));
            }
            Assert.Equal(expected, actual);
        }
        finally
        {
            context.Unload();
        }
    }
}
