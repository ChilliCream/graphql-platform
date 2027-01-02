using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A wrapper cannot list the errors of its child. Its result carries them as a Failure, and the contract that its
/// callers read stays closed.
/// </summary>
public sealed class WrapperResultTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        using static Lib.SExtensions;

        namespace Lib;

        public sealed record Blank;
        public sealed record Tenant(string Name);

        public static partial class S
        {
            [Step]
            public readonly partial record struct CheckName(string Name)
            {
                private Result<Unit> Execute() => Name.Length != 0 ? Ok() : Error(new Blank());
            }

            [Step]
            public sealed partial record Audited<T>(IStep<T> Next, string Name)
            {
                private IStep<T> Execute() => Provide(Next, new Tenant(Name));
            }

            [Step]
            public sealed partial record AuditedByName<T>(IStep<T> Next, string Name)
            {
                private IStep<T> Execute() => CheckName(Name).Then(Next);
            }

            [Step]
            public sealed partial record InTenant(IStep<string> Next, string Name)
            {
                private IStep<string> Execute() => Provide(Next, new Tenant(Name));
            }

            [Step]
            public sealed partial record InNamedTenant(IStep<string> Next, string Name)
            {
                private IStep<string> Execute() => CheckName(Name).Then(Provide(Next, new Tenant(Name)));
            }
        }
        """;

    private const string Application = """
        using System.Threading.Tasks;
        using Foam;
        using Lib;
        using static Foam.Flow;
        using static App.SExtensions;
        using static Lib.SExtensions;

        namespace App;

        public sealed record Missing(int Id);

        public static partial class S
        {
            [Step]
            public readonly partial record struct FindName(int Id)
            {
                private Result<string> Execute() => Id == 1 ? Ok("Ada") : Error(new Missing(Id));
            }
        }

        [Step]
        public sealed partial record FindAudited(int Id)
        {
            private IStep<string> Execute() => Audited(FindName(Id), "find");
        }

        [Step]
        public sealed partial record FindInTenant(int Id)
        {
            private IStep<string> Execute() => InNamedTenant(FindName(Id), "north");
        }

        """;

    [Theory]
    [InlineData("Lib.S+Audited`1", new string[0])]
    [InlineData("Lib.S+AuditedByName`1", new[] { "Lib.Blank" })]
    public void Generate_Should_LeaveOutTheTypedResult_When_TheWrapperIsGeneric(string wrapper, string[] errors)
    {
        // act
        var run = new CompilationTest(Library, "Library").Run();

        // assert
        run.AssertValid();
        var type = run.Output.GetTypeByMetadataName(wrapper)!;
        Assert.Empty(type.GetTypeMembers("Result"));
        Assert.DoesNotContain(type.AllInterfaces, item => item.Name == "ITypedStep");
        Assert.Equal(errors, type.GetTypeMembers("Error").SelectMany(ReadCases));
        var replacement =
            Assert.IsType<INamedTypeSymbol>(
                Assert
                    .IsType<IMethodSymbol>(Assert.Single(type.GetMembers("Replace")), exactMatch: false)
                    .Parameters[0]
                    .Type,
                exactMatch: false);
        Assert.Equal(
            "System.Threading.Tasks.ValueTask<Foam.Result<T>>",
            replacement.TypeArguments[^1].ToDisplayString());
    }

    [Theory]
    [InlineData("Lib.S+InTenant", new[] { "Foam.Failure" })]
    [InlineData("Lib.S+InNamedTenant", new[] { "Lib.Blank", "Foam.Failure" })]
    public void Generate_Should_AddTheFailureCase_When_TheWrapperIsNotGeneric(string wrapper, string[] errors)
    {
        // act
        var run = new CompilationTest(Library, "Library").Run();

        // assert
        run.AssertValid();
        var type = run.Output.GetTypeByMetadataName(wrapper)!;
        Assert.Equal(errors, ReadCases(Assert.Single(type.GetTypeMembers("Error"))));
        Assert.Equal(["string", .. errors], ReadCases(Assert.Single(type.GetTypeMembers("Result"))));
        Assert.Contains(type.AllInterfaces, item => item.Name == "ITypedStep");
    }

    // No failure of the child leaves such a wrapper, so its result lists only its own errors.
    [Theory]
    [InlineData("Next.OrElse(_ => Ok(\"\"))", new string[0])]
    [InlineData(
        "Next.OrElse(error => error switch { Blank => Ok(\"\"), _ => Error(new Blank()) })",
        new[] { "Lib.Blank" })]
    [InlineData("Next.MapError(_ => new Blank())", new[] { "Lib.Blank" })]
    [InlineData("OrEmpty(Next)", new string[0])]
    [InlineData("Next.OrElse(error => error switch { Blank => Ok(\"\"), _ => error })", new[] { "Foam.Failure" })]
    [InlineData("Flag ? OrEmpty(Next) : Next", new[] { "Foam.Failure" })]
    // The handler runs a step whose errors Foam cannot list.
    [InlineData("Next.OrElse(_ => new Unlisted())", new[] { "Foam.Failure" })]
    public void Generate_Should_LeaveOutTheFailureCase_When_TheWrapperHandlesEveryError(string body, string[] errors)
    {
        // arrange
        var test = new CompilationTest(Library, "Library");
        test.Add(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Lib.SExtensions;

            namespace Lib;

            public sealed class Unlisted : IStep<string>
            {
                private static readonly Plan<Unlisted, string> s_plan = new(
                    PlanNode.LeafAsync<Unlisted, string>(
                        static (ref _, _) => ValueTask.FromResult<Result<string>>(Error(new Blank())),
                        CallContract.Empty,
                        []));

                IPlan<string> IStep<string>.Plan => s_plan;
            }

            public static partial class S
            {
                [Step]
                public sealed partial record OrEmpty(IStep<string> Next)
                {
                    // The name is free, because the step has no errors.
                    public string Error => "";

                    private IStep<string> Execute() => Next.OrElse(_ => Ok(""));
                }
            }

            [Step]
            public sealed partial record Around(IStep<string> Next, bool Flag)
            {
                private IStep<string> Execute() => {{body}};
            }
            """,
            "Around.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var type = run.Output.GetTypeByMetadataName("Lib.Around")!;
        Assert.Equal(["string", .. errors], ReadCases(Assert.Single(type.GetTypeMembers("Result"))));
        Assert.Equal(errors, type.GetTypeMembers("Error").SelectMany(ReadCases));
    }

    [Theory]
    [InlineData("Failure", false)]
    [InlineData("object", true)]
    [InlineData("string?", true)]
    [InlineData("int?", true)]
    [InlineData("Unit", true)]
    [InlineData("(int, string)", true)]
    public async Task Generate_Should_Compile_When_TheWrapperHasAnUnusualValueType(string value, bool hasTypedResult)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            #nullable enable
            using Foam;

            namespace Lib;

            [Step]
            public sealed partial record Around(IStep<{{value}}> Next)
            {
                private IStep<{{value}}> Execute() => Next;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var type = run.Output.GetTypeByMetadataName("Lib.Around")!;
        Assert.Equal(hasTypedResult ? 1 : 0, type.GetTypeMembers("Result").Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepTheContractClosed_When_ACompositionCallsAWrapper(bool isReferenced)
    {
        // act
        var run = Create(Application, isReferenced).Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        AssertClosed("Lib.S+Audited`1", []);
        AssertClosed("Lib.S+AuditedByName`1", ["Lib.Blank"]);
        AssertClosed("Lib.S+InTenant", []);
        AssertClosed("Lib.S+InNamedTenant", ["Lib.Blank"]);
        AssertClosed("App.FindAudited", ["App.Missing"]);
        AssertClosed("App.FindInTenant", ["App.Missing", "Lib.Blank"]);
        Assert.Equal(["string", "App.Missing"], ReadCases(Read("App.FindAudited+Result")));
        Assert.Equal(["string", "App.Missing", "Lib.Blank"], ReadCases(Read("App.FindInTenant+Result")));

        INamedTypeSymbol Read(string name) => run.Output.GetTypeByMetadataName(name)!;

        void AssertClosed(string name, string[] errors)
        {
            var contract = Assert.Single(
                Read(name).GetAttributes(),
                attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute));
            Assert.DoesNotContain(contract.NamedArguments, argument => argument.Key == "HasOpenErrors");
            Assert.Equal(errors, contract.ConstructorArguments[0].Values.Select(value => value.Value!.ToString()));
        }
    }

    [Theory]
    [InlineData("InTenant(FindName(1), \"north\")", "string name => name", "CS8509", "Foam.Failure")]
    [InlineData("InTenant(FindName(1), \"north\")", "string name => name, Failure => \"\"", null, null)]
    [InlineData(
        "InNamedTenant(FindName(1), \"north\")",
        "string name => name, Blank => \"\"",
        "CS8509",
        "Foam.Failure")]
    [InlineData("Audited(FindName(1), \"find\")", "string name => name", "CS8121", "Result<string>")]
    [InlineData("new FindAudited(1)", "string name => name, Missing => \"\"", null, null)]
    [InlineData("new FindInTenant(1)", "string name => name, Missing => \"\", Blank => \"\"", null, null)]
    public void Switch_Should_RequireAnArmForTheFailure_When_AWrapperIsExecuted(
        string step,
        string arms,
        string? expected,
        string? text)
    {
        // act
        var run = Create(
                Application
                    + $$"""
                    public static class Caller
                    {
                        public static async Task<string> ReadAsync(IStepExecutor executor)
                            => await executor.ExecuteAsync({{step}}) switch { {{arms}} };
                    }
                    """,
                isReferenced: false)
            .Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issues = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning)
            .ToArray();
        if (expected is null)
        {
            Assert.Empty(issues);
        }
        else
        {
            var issue = Assert.Single(issues);
            Assert.Equal(expected, issue.Id);
            Assert.Contains(text!, issue.GetMessage());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_Should_ReturnTheErrorOfTheChild_When_TheWrapperIsInAnotherProject(bool isReferenced)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = Create(
            Application
                + """
                public static class Host
                {
                    public static async Task<string[]> RunAsync()
                    {
                        var executor = new StepExecutor();
                        Result<string> generic = await executor.ExecuteAsync(Audited(FindName(2), "find"));
                        Result<string> method = await executor.ExecuteAsync(FindName(2).Audited("find"));
                        Result<string> nested = await executor.ExecuteAsync(Audited(InTenant(FindName(2), "north"), "find"));
                        Result<string> own = await executor.ExecuteAsync(AuditedByName(FindName(1), ""));
                        return
                        [
                            $"generic {generic.Error.Value}",
                            $"method {method.Error.Value}",
                            $"nested {nested.Error.Value}",
                            $"own {own.Error.Value}",
                            "tenant " + Describe(await executor.ExecuteAsync(InTenant(FindName(2), "north"))),
                            "tenant " + Describe(await executor.ExecuteAsync(InTenant(FindName(1), "north"))),
                            "named " + Describe(await executor.ExecuteAsync(InNamedTenant(FindName(2), "north"))),
                            "named " + Describe(await executor.ExecuteAsync(InNamedTenant(FindName(1), "")))
                        ];
                    }

                    private static string Describe(Lib.S.InTenant.Result result)
                        => result switch { string name => name, Failure failure => $"failure {failure.Value}" };

                    private static string Describe(Lib.S.InNamedTenant.Result result)
                        => result switch
                        {
                            string name => name,
                            Blank blank => $"case {blank}",
                            Failure failure => $"failure {failure.Value}"
                        };
                }
                """,
            isReferenced);

        // act
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(WrapperResultTests), isCollectible: true);
        try
        {
            if (isReferenced)
            {
                Load(context, library);
            }
            var execute = Load(context, run).GetType("App.Host", throwOnError: true)!.GetMethod("RunAsync")!;
            var lines = await (Task<string[]>)execute.Invoke(null, [])!;

            // assert
            Assert.Equal(
                [
                    "generic Missing { Id = 2 }",
                    "method Missing { Id = 2 }",
                    "nested Missing { Id = 2 }",
                    "own Blank { }",
                    "tenant failure Missing { Id = 2 }",
                    "tenant Ada",
                    "named failure Missing { Id = 2 }",
                    "named case Blank { }"
                ],
                lines);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Generate_Should_Compile_When_TheWrapperQualifiesAUserTypeNamedError()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            namespace Lib;

            public sealed record Error(string Text);

            [Step]
            public sealed partial record Around(IStep<Error> Next, Error Fallback)
            {
                private IStep<Lib.Error> Execute() => Next.Map(error => new Lib.Error(error.Text + Fallback.Text));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static System.Reflection.Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static IEnumerable<string> ReadCases(INamedTypeSymbol union)
        => union.GetUnionCaseFactories().Select(factory => factory.Parameters[0].Type.ToDisplayString());

    private static CompilationTest Create(string source, bool isReferenced)
    {
        if (isReferenced)
        {
            return new CompilationTest(
                source,
                reference: new CompilationTest(Library, "Library").Run().EmitReference());
        }

        var test = new CompilationTest(source);
        test.Add(Library, "Library.cs");
        return test;
    }
}
