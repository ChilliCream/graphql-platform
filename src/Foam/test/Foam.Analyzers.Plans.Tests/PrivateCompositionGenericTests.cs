using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class PrivateCompositionGenericTests
{
    private const string Types = """
        public sealed record Workspace(int Id);
        public interface IPermission;
        public sealed class Permissions
        {
            public sealed class Create : IPermission;
            public sealed class Delete : IPermission;
        }
        public sealed record Denied<T>();
        public sealed record Scope<T>();
        public static partial class Workspaces
        {
            [Step] public sealed partial record Tenant(Workspace Workspace)
            {
                private Unit Execute() => default;
            }
            [Step] public sealed partial record Read(int Id)
            {
                private Workspace Execute() => new(Id);
            }
            [Step] public sealed partial record Check<TPermission>(
                [Proves(nameof(TPermission), When = true)] Workspace Workspace)
                where TPermission : IPermission
            {
                private bool Execute() => Workspace.Id > 0;
            }
            [Step] public sealed partial record Save<TPermission>(
                [Requires(nameof(TPermission))] Workspace Workspace)
                where TPermission : IPermission
            {
                private int Execute() => Workspace.Id;
            }
        }
        """;

    private const string Check = """
        private IStep<Unit> CanUse<TPermission>(Workspace workspace) where TPermission : IPermission
            => Workspaces.Tenant(workspace)
                .Then(_ => Workspaces.Check<TPermission>(workspace))
                .Then(allowed => allowed ? Ok() : Error(new Denied<TPermission>()));
        """;

    [Theory]
    [InlineData("Create", false, null)]
    [InlineData("Delete", false, "FOAM401")]
    [InlineData("Delete", true, null)]
    public async Task Analyze_Should_MatchTheInlinePermissionCheck_When_ThePrivateMethodHasTypeArguments(
        string permission,
        bool checkBoth,
        string? issue)
    {
        // arrange
        var source = "from workspace in Workspaces.Read(1)";
        var save = $"select Workspaces.Save<Permissions.{permission}>(workspace)";
        var local = Create(
            $"{source} where CanUse<Permissions.Create>(workspace) "
                + (checkBoth ? "where CanUse<Permissions.Delete>(workspace) " : "")
                + save,
            Check);
        var inline = Create(
            $"{source} where {InlineCheck("Create")} " + (checkBoth ? $"where {InlineCheck("Delete")} " : "") + save);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(issue is null ? [] : [issue], expected);
        Assert.Equal(expected, actual);

        static string InlineCheck(string name)
            => "Workspaces.Tenant(workspace)"
            + $".Then(_ => Workspaces.Check<Permissions.{name}>(workspace))"
            + $".Then(allowed => allowed ? Ok() : Error(new Denied<Permissions.{name}>()))";
    }

    [Theory]
    [InlineData("Echo(Id)", "Ok(Id)", "private IStep<T> Echo<T>(T value) => Ok(value);")]
    [InlineData("Echo<int>(Id)", "Ok(Id)", "private static IStep<T> Echo<T>(T value) where T : struct => Ok(value);")]
    [InlineData(
        "Workspaces.Read(Id).Then(Echo).Map(w => w.Id)",
        "Workspaces.Read(Id).Then(w => Ok(w)).Map(w => w.Id)",
        "private IStep<T> Echo<T>(T value) => Ok(value);")]
    [InlineData("Ok(Id).Then(Echo)", "Ok(Id)", "private IStep<T> Echo<T>(T value) => Ok(value);")]
    [InlineData(
        "Workspaces.Read(Id).Then(w => Echo(w)).Map(w => w.Id)",
        "Workspaces.Read(Id).Map(w => w.Id)",
        "private IStep<T> Echo<T>(T value) => Ok(value);")]
    [InlineData(
        "Read<Workspace>(Id).Map(w => w.Id)",
        "Ok(new Workspace(Id)).Map(w => w.Id)",
        "private IStep<T> Read<T>(int id) where T : class => Ok((T)(object)new Workspace(id));")]
    [InlineData(
        "New<Permissions.Create>().Map(_ => Id)",
        "Ok(new Permissions.Create()).Map(_ => Id)",
        "private IStep<T> New<T>() where T : IPermission, new() => Ok(new T());")]
    [InlineData(
        "Outer(Id)",
        "Ok(Id)",
        "private IStep<T> Outer<T>(T value) => Inner<T>(value); private IStep<T> Inner<T>(T value) => Ok(value);")]
    public async Task Run_Should_MatchInlineValue_When_PrivateMethodUsesItsTypeParameter(
        string call,
        string equivalent,
        string methods)
    {
        // arrange
        var inline = Create(equivalent);
        var local = Create(call, methods);

        // act
        var expected = await Invoke(inline);
        var actual = await Invoke(local);

        // assert
        Assert.Equal(["1", "1"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Bad", "Ok()")]
    [InlineData("Forward", "Fail<Permissions.Create>()")]
    public async Task Run_Should_MatchConcreteError_When_TheErrorUsesThePrivateTypeArgument(string method, string other)
    {
        // arrange
        var inline = Create(
            method == "Bad"
                ? "(Id < 2 ? Error(new Denied<Permissions.Create>()) : Ok()).Then(_ => Ok(Id))"
                : $"{other}.Then(_ => Ok(Id))",
            method == "Forward" ? "private Result<Unit> Fail<T>() => Error(new Denied<T>());" : "");
        var local = Create(
            $"{method}<Permissions.Create>().Then(_ => Ok(Id))",
            "private IStep<Unit> Bad<T>() => Id < 2 ? Error(new Denied<T>()) : Ok();"
                + "private IStep<Unit> Forward<T>() => Fail<T>();"
                + "private Result<Unit> Fail<T>() => Error(new Denied<T>());");

        // act
        var expected = await Invoke(inline);
        var actual = await Invoke(local);

        // assert
        Assert.Equal(["Denied`1:Create", "Denied`1:Create"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Create", null)]
    [InlineData("Delete", "FOAM501")]
    public async Task Analyze_Should_MatchInlineScope_When_ThePrivateMethodSuppliesAGenericResource(
        string permission,
        string? issue)
    {
        // arrange
        const string scoped = """
            public static partial class Scoped
            {
                [Step, Requires<Scope<Permissions.Create>>] public sealed partial record Read(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """;
        var inline = Create($"Provide(Scoped.Read(Id), new Scope<Permissions.{permission}>())", extra: scoped);
        var local = Create(
            $"ReadInScope<Permissions.{permission}>()",
            "private IStep<int> ReadInScope<T>() => Provide(Scoped.Read(Id), new Scope<T>());",
            extra: scoped);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(issue is null ? [] : [issue], expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Analyze_Should_RejectOutsidePlan_When_ThePrivateMethodIsGeneric()
    {
        // arrange
        var test = Create(
            "Load(Id)",
            """
            private IStep<T> Load<T>(T value) => Ok(value);
            public IStep<int> OutsidePlan() => Load(Id);
            """);

        // act
        var diagnostics = await Issues(test);

        // assert
        Assert.Equal(["FOAM231"], diagnostics);
    }

    [Theory]
    [InlineData("Left", null)]
    [InlineData("Right", "FOAM501")]
    public async Task Analyze_Should_MatchInlineScope_When_TypesHaveTheSameNameInDifferentAssemblies(
        string alias,
        string? issue)
    {
        // arrange
        const string library = "namespace Permissions; public sealed class Write;";
        var left = new CompilationTest(library, name: "First").Run().EmitReference().WithAliases(["Left"]);
        var right = new CompilationTest(library, name: "Second").Run().EmitReference().WithAliases(["Right"]);
        const string scoped = """
            public static partial class Scoped
            {
                [Step, Requires<Scope<Left::Permissions.Write>>] public sealed partial record Read(int Id)
                {
                    private int Execute() => Id;
                }
            }
            """;
        var inline = Create(
            $"Provide(Scoped.Read(Id), new Scope<{alias}::Permissions.Write>())",
            extra: scoped,
            aliases: "extern alias Left; extern alias Right;");
        var local = Create(
            $"ReadInScope<{alias}::Permissions.Write>()",
            "private IStep<int> ReadInScope<T>() => Provide(Scoped.Read(Id), new Scope<T>());",
            scoped,
            "extern alias Left; extern alias Right;");
        foreach (var test in new[] { inline, local })
        {
            test.AddReference(left);
            test.AddReference(right);
        }

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(issue is null ? [] : [issue], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Create", null)]
    [InlineData("Delete", "FOAM310")]
    public async Task Analyze_Should_MatchInlineRecovery_When_AHelperReturnsAGenericError(
        string permission,
        string? issue)
    {
        // arrange
        const string recover = ".OrElse(error => error switch { Denied<Permissions.Create> => Ok(2) })";
        // Foam checks the error union. The authored C# switch still receives an object.
        const string disableCompilerWarning = "#pragma warning disable CS8509";
        var inline = Create(
            $"(Id < 2 ? Error(new Denied<Permissions.{permission}>()) : Ok(Id)){recover}",
            aliases: disableCompilerWarning);
        var local = Create(
            $"Check<Permissions.{permission}>(){recover}",
            "private IStep<int> Check<T>() => Id < 2 ? Error(new Denied<T>()) : Ok(Id);",
            aliases: disableCompilerWarning);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(issue is null ? [] : [issue], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Create", null)]
    [InlineData("Delete", "FOAM401")]
    public async Task Analyze_Should_MatchInlineAnswer_When_ATypeArgumentPassesThroughTwoPrivateMethods(
        string permission,
        string? issue)
    {
        // arrange
        const string check = """
            private static bool Allowed<T>([Proves(nameof(T))] Workspace workspace) => workspace.Id > 0;
            """;
        var save = $"select Workspaces.Save<Permissions.{permission}>(workspace)";
        var inline = Create(
            "from workspace in Workspaces.Read(Id) "
                + "where Allowed<Permissions.Create>(workspace) ? Ok() : Error(new Denied<Permissions.Create>()) "
                + save,
            check);
        var local = Create(
            $"from workspace in Workspaces.Read(Id) where Outer<Permissions.Create>(workspace) {save}",
            check
                + """
                private IStep<Unit> Outer<T>(Workspace workspace) => Inner<T>(workspace);
                private IStep<Unit> Inner<T>(Workspace workspace)
                    => Allowed<T>(workspace) ? Ok() : Error(new Denied<T>());
                """);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(issue is null ? [] : [issue], expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Generate_Should_ExposeBothConstructedErrors_When_AHelperIsUsedWithDifferentTypeArguments()
    {
        // arrange
        var test = Create(
            "Try<Permissions.Create>().Then(_ => Try<Permissions.Delete>()).Then(_ => Ok(Id))",
            "private IStep<Unit> Try<T>() => Id < 2 ? Error(new Denied<T>()) : Ok();");

        // act
        var run = test.Run();
        var error = run.Output.GetTypeByMetadataName("Shop.Operation+Error")!;

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(
            ["Shop.Denied<Shop.Permissions.Create>", "Shop.Denied<Shop.Permissions.Delete>"],
            error.GetUnionCaseFactories().Select(static factory => factory.Parameters[0].Type.ToDisplayString()));
    }

    [Theory]
    [InlineData(
        "Choose<Permissions.Create>(1)",
        "Choose<T>(int n) => n == 0 ? Error(new Denied<T>()) : Choose<Permissions.Delete>(n - 1);")]
    [InlineData(
        "Choose<Permissions.Create>(1).OrElse(e => e switch { Denied<Permissions.Create> => Ok(5) })",
        "Choose<T>(int n) => n == 0 ? Error(new Denied<T>()) : Choose<Permissions.Delete>(n - 1);")]
    [InlineData(
        "Choose<Permissions.Create>(1)",
        "Choose<T>(int n) => n == 0 ? Error(new Denied<T>()) : Choose<System.Collections.Generic.List<T>>(n - 1);")]
    [InlineData(
        "Choose<Permissions.Create>(1)",
        "Choose<T>(int n) => Again<Permissions.Delete>(n); private Result<int> Again<T>(int n) => Choose<T>(n);")]
    [InlineData(
        "Forward<Permissions.Create>()",
        "Choose<T>(int n) => n == 0 ? Error(new Denied<T>()) : Choose<Permissions.Delete>(n - 1); "
            + "private IStep<int> Forward<T>() => Choose<T>(1);")]
    public async Task Analyze_Should_RejectChangingTypeArguments_When_AResultMethodRecurs(string call, string method)
    {
        // arrange
        var twin = Create(
            "Choose(1)",
            "private Result<int> Choose(int n) => n == 0 ? Error(new Denied<Permissions.Create>()) : Choose(n - 1);");
        var test = Create(call, "private Result<int> " + method);

        // act
        var expected = await Issues(twin);
        var run = test.Run();
        var actual = await run.AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        var issue = Assert.Single(actual);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Contains("Choose", issue.GetMessage());
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.PlanNodes.Shop.Operation.0.g.cs");
        Assert.Contains(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.RejectedPlan.Shop.Operation.0.g.cs");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_RejectChangedRecursion_When_TheRecursiveArgumentUsesAGeneratedFactory(
        bool throughPrivateStep)
    {
        // arrange
        const string template = "(CALL).OrElse(e => e switch { Denied<Permissions.Create> => Ok(5) })";
        var twin = Create(
            template.Replace("CALL", "Choose(1)"),
            "private Result<int> Choose(int n) => n == 0 ? Error(new Denied<Permissions.Create>()) : Choose(n - 1);",
            aliases: "#pragma warning disable CS8509");
        var call = throughPrivateStep ? "Forward<Permissions.Create>()" : "Choose(new Permissions.Create(), Id)";
        var local = Create(
            template.Replace("CALL", call),
            """
            private IStep<int> Forward<T>() => Choose(default(T)!, Id);
            private Result<int> Choose<T>(T value, int n)
                => n == 0 ? Error(new Denied<T>()) : Choose(Workspaces.Read(Id), n - 1);
            """,
            aliases: "#pragma warning disable CS8509");

        // act
        var expected = await Issues(twin);
        var run = local.Run();
        var actual = await run.AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        var issue = Assert.Single(actual);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Equal(
            "'Shop.Operation.Choose' recurses with different type arguments. "
                + "Use the same type arguments at each recursive call or move the work to a '[Step]' record. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam231 or "
                + "docs/diagnostics/foam231.md in the Foam package.",
            issue.GetMessage());
        Assert.Equal(
            ["Foam.RejectedPlan.Shop.Operation.0.g.cs"],
            run.Result.GeneratedSources.Select(static source => source.HintName)
                .Where(static hint =>
                    hint is "Foam.PlanNodes.Shop.Operation.0.g.cs" or "Foam.RejectedPlan.Shop.Operation.0.g.cs"
                ));
    }

    [Fact]
    public async Task Analyze_Should_RejectRecursion_When_TheFactoryDoesNotResolveTheRecursiveCall()
    {
        // arrange
        var twin = Create("Choose(1)", "private Result<int> Choose(int n) => n == 0 ? Ok(Id) : Choose(n - 1);");
        var local = Create(
            "Choose(new Permissions.Create(), Id)",
            """
            private Result<int> Choose<T>(T value, int n)
                => n == 0 ? Ok(Id) : Choose(Workspaces.Read(Id), "wrong");
            """);

        // act
        var expected = await Issues(twin);
        var actual = await local.Run(allowAuthoredErrors: true).AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        Assert.Equal("FOAM231", Assert.Single(actual).Id);
    }

    [Theory]
    [InlineData("Choose(Workspaces.Read(Id), 1)")]
    [InlineData("Choose<Workspaces.Read>(new Workspaces.Read(Id), 1)")]
    public async Task Analyze_Should_MatchInlineError_When_InferredRecursionKeepsTheFactoryType(string call)
    {
        // arrange
        var twin = Create(
            "Choose(1)",
            "private Result<int> Choose(int n) => n == 0 ? Error(new Denied<Workspaces.Read>()) : Choose(n - 1);");
        var local = Create(
            call,
            """
            private Result<int> Choose<T>(T value, int n)
                => n == 0 ? Error(new Denied<T>()) : Choose(Workspaces.Read(Id), n - 1);
            """);

        // act
        var expected = await Invoke(twin);
        var actual = await Invoke(local);

        // assert
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_MatchNonGenericError_When_TheSameResultConstructionRecurs(bool throughPrivateStep)
    {
        // arrange
        var inline = Create(
            "Choose(2)",
            """
            private Result<int> Choose(int n) => n == 0 ? Error(new Denied<Permissions.Create>()) : Choose(n - 1);
            """);
        var local = Create(
            throughPrivateStep ? "Forward<Permissions.Create>()" : "Choose<Permissions.Create>(2)",
            """
            private Result<int> Choose<T>(int n) => n == 0 ? Error(new Denied<T>()) : Choose<Permissions.Create>(n - 1);
            private IStep<int> Forward<T>() => Choose<T>(2);
            """);

        // act
        var expected = await Invoke(inline);
        var actual = await Invoke(local);

        // assert
        Assert.Equal(["Denied`1:Create", "Denied`1:Create"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".OrElse(e => e switch { Denied<Permissions.Create> => Ok(5) })")]
    public async Task Analyze_Should_MatchBothErrors_When_AResultMethodCallsTwoConstructions(string recovery)
    {
        // arrange
        var preamble = recovery.Length == 0 ? "" : "#pragma warning disable CS8509";
        var inline = Create(
            "(Id > 0 ? Error(new Denied<Permissions.Create>()) : Ok(0))"
                + ".Then(_ => Id > 0 ? Ok(0) : Error(new Denied<Permissions.Delete>()))"
                + recovery,
            aliases: preamble);
        var local = Create(
            "Choose()" + recovery,
            """
            private Result<int> Choose() => Id > 0 ? Fail<Permissions.Create>() : Fail<Permissions.Delete>();
            private Result<int> Fail<T>() => Error(new Denied<T>());
            """,
            aliases: preamble);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Equal(recovery.Length == 0 ? [] : ["FOAM310"], expected);
        Assert.Equal(expected, actual);
        if (recovery.Length == 0)
        {
            Assert.Equal(ReadErrors(inline), ReadErrors(local));
        }
    }

    [Fact]
    public async Task Run_Should_MatchInlineError_When_AResultMethodForwardsItsTypeArgument()
    {
        // arrange
        var inline = Create("Id > 0 ? Error(new Denied<Permissions.Create>()) : Ok(0)");
        var local = Create(
            "First<Permissions.Create>()",
            """
            private IStep<int> First<T>() => Second<T>();
            private Result<int> Second<T>() => Third<T>();
            private Result<int> Third<T>() => Error(new Denied<T>());
            """);

        // act
        var expected = await Invoke(inline);
        var actual = await Invoke(local);

        // assert
        Assert.Equal(["Denied`1:Create", "Denied`1:Create"], expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_MatchInlineProof_When_AProofMethodReadsAStepValue(bool query)
    {
        // arrange
        const string declaration = "private static bool Allowed<T>([Proves(nameof(T))] Workspace item) => item.Id > 0;";
        const string failure = "Error(new Denied<Permissions.Create>())";
        var body = query
            ? $"from item in Workspaces.Read(Id) where Allowed<MARK>(item) ? Ok() : {failure} "
                + "select Workspaces.Save<MARK>(item)"
            : "Workspaces.Read(Id).Then(item => Allowed<MARK>(item) ? Ok(Workspaces.Save<MARK>(item)) : Ok(3))";
        var inline = Create(body.Replace("MARK", "Permissions.Create"), declaration);
        var local = Create(
            "Ask<Permissions.Create>()",
            declaration + "private IStep<int> Ask<T>() where T : IPermission => " + body.Replace("MARK", "T") + ";");

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Good<T>(item)")]
    [InlineData("Good(item)")]
    public async Task Analyze_Should_MatchInlineProof_When_AProofArgumentHasThePrivateType(string check)
    {
        // arrange
        const string declarations = """
            private static bool Good<T>([Proves(nameof(T))] T item) => true;
            """;
        const string steps = """
            public static partial class Values
            {
                [Step] public sealed partial record Save<T>([Requires(nameof(T))] T Value)
                {
                    private int Execute() => 1;
                }
            }
            """;
        var inline = Create(
            "Ok(new Workspace(Id)).Then(item => Good(item) ? Ok(Values.Save(item)) : Ok(0))",
            declarations,
            steps);
        var local = Create(
            "Run(new Workspace(Id))",
            declarations + $"private IStep<int> Run<T>(T item) => {check} ? Ok(Values.Save(item)) : Ok(0);",
            steps);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Analyze_Should_MatchInlineProof_When_AnInferredRequirementUsesAPrivateResultType()
    {
        // arrange
        const string declarations = """
            private static Result<T> Cast<T>(Workspace item) => Ok((T)(object)item);
            private static bool Good<T>([Proves(nameof(T))] T item) => true;
            """;
        const string steps = """
            public static partial class Values
            {
                [Step] public sealed partial record Save<T>([Requires(nameof(T))] T Value)
                {
                    private int Execute() => 1;
                }
            }
            """;
        const string body =
            "Workspaces.Read(Id).Then(item => Cast<MARK>(item))"
            + ".Then(item => Good(item) ? Ok(Values.Save(item)) : Ok(0))";
        var inline = Create(body.Replace("MARK", "Workspace"), declarations, steps);
        var local = Create(
            "Run<Workspace>()",
            declarations + "private IStep<int> Run<T>() => " + body.Replace("MARK", "T") + ";",
            steps);

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("Operation")]
    [InlineData("Plan")]
    [InlineData("__FoamOwner")]
    public async Task Analyze_Should_RejectAtTypeParameter_When_ItsNameCollidesWithTheOperation(string name)
    {
        // arrange
        var inline = Create("Ok(Id)");
        var local = Create("Echo(Id)", $"private IStep<{name}> Echo<{name}>({name} value) => Ok(value);");

        // act
        var expected = await Issues(inline);
        var run = local.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Equal(
            name,
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public async Task Analyze_Should_RejectAtTypeParameter_When_ItShadowsAnOperationTypeParameter()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Operation<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => Echo(1).Then(_ => Child);
                private IStep<ARGUMENT> Echo<ARGUMENT>(ARGUMENT value) => Ok(value);
            }
            """;
        var inline = new CompilationTest(
            source.Replace("<ARGUMENT>(ARGUMENT value)", "(int value)").Replace("IStep<ARGUMENT>", "IStep<int>"),
            withImplementationOutput: true);
        var local = new CompilationTest(source.Replace("ARGUMENT", "T"), withImplementationOutput: true);

        // act
        var expected = await Issues(inline);
        var actual = await local.Run().AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        var issue = Assert.Single(actual);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Contains("has a type parameter named 'T', which the operation already uses", issue.GetMessage());
        Assert.Equal(
            "T",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyUnnameableType_When_AHelperInfersAnAnonymousType()
    {
        // arrange
        var inline = Create(
            "Workspaces.Read(Id).Then(x => Echo(new Workspace(x.Id))).Map(x => x.Id)",
            "private IStep<Workspace> Echo(Workspace value) => Ok(value);");
        var local = Create(
            "Workspaces.Read(Id).Then(x => Echo(new { x.Id })).Map(x => x.Id)",
            "private IStep<T> Echo<T>(T value) => Ok(value);");

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(["FOAM222"], actual);
    }

    [Theory]
    [InlineData("Echo(x)")]
    [InlineData("Echo<Workspace?>(x)")]
    public async Task Generate_Should_MatchNonGenericWarnings_When_TheArgumentIsNullable(string call)
    {
        // arrange
        const string leaf = """
            [Step] public sealed partial record Find(int Id)
            {
                private Workspace? Execute() => Id == 0 ? null : new(Id);
            }
            """;
        var inline = Create(
            "new Find(Id).Then(x => Echo(x)).Map(x => x?.Id ?? 0)",
            "private IStep<Workspace?> Echo(Workspace? x) => Ok(x);",
            leaf,
            "#nullable enable");
        var local = Create(
            $"new Find(Id).Then(x => {call}).Map(x => x?.Id ?? 0)",
            "private IStep<T> Echo<T>(T x) => Ok(x);",
            leaf,
            "#nullable enable");

        // act
        var expected = await Issues(inline);
        var actual = await Issues(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("MARK", "{ Number: 7 }", false)]
    [InlineData("Permissions.Create", "{ Number: 7 }", false)]
    [InlineData("Permissions.Create", "(7)", false)]
    [InlineData("Permissions.Create", "when Id == 7", false)]
    [InlineData("Permissions.Create", "{ Number: 7 }", true)]
    [InlineData("Permissions.Create", "when Id == 7", true)]
    public async Task Generate_Should_MatchNonGenericWarning_When_AnErrorArmCoversOnlySomeValues(
        string patternType,
        string condition,
        bool hasFallback)
    {
        // arrange
        var arms = $"Bad<{patternType}> {condition} => Ok(5)";
        if (hasFallback)
        {
            arms += $", Bad<{patternType}> => Ok(6)";
        }
        var body = "(Id > 0 ? Ok(1) : Error(new Bad<MARK>(Id)))" + $".OrElse(error => error switch {{ {arms} }})";
        const string types = "public sealed record Bad<T>(int Number);";
        var twin = Create(
            "Recover()",
            "private IStep<int> Recover() => "
                + body.Replace("MARK", "Permissions.Create", StringComparison.Ordinal)
                + ";",
            types);
        var local = Create(
            "Recover<Permissions.Create>()",
            "private IStep<int> Recover<T>() => " + body.Replace("MARK", "T", StringComparison.Ordinal) + ";",
            types);

        // act
        var expected = await HasWarning(twin);
        var actual = await HasWarning(local);

        // assert
        Assert.Equal(!hasFallback, expected);
        Assert.Equal(expected, actual);

        static async Task<bool> HasWarning(CompilationTest test)
        {
            var run = test.Run();
            var diagnostics = await run
                .Output.WithAnalyzers(FoamAnalyzerSet.All)
                .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain(diagnostics, static issue => issue.Severity == DiagnosticSeverity.Error);
            return diagnostics.Any(static issue =>
                !issue.IsSuppressed
                && issue.Id is "CS8509" or "CS8846"
                && issue.Location.SourceTree!.FilePath.Contains("Foam.PlanNodes.", StringComparison.Ordinal)
            );
        }
    }

    [Fact]
    public async Task Generate_Should_MatchNonGenericWarnings_When_AClosedCallCoversTheError()
    {
        // arrange
        const string body =
            "(Id > 0 ? Ok(1) : Error(new Denied<MARK>()))"
            + ".OrElse(error => error switch { Denied<Permissions.Create> => Ok(5) })";
        const string authored = "private static int Incomplete(int value) => value switch { 1 => 2 };";
        var inline = Create(body.Replace("MARK", "Permissions.Create", StringComparison.Ordinal), authored);
        var local = Create(
            "Read<Permissions.Create>()",
            "private IStep<int> Read<T>() => " + body.Replace("MARK", "T", StringComparison.Ordinal) + ";" + authored);

        // act
        var expected = await Warnings(inline);
        var actual = await Warnings(local);

        // assert
        Assert.Empty(expected);
        Assert.Equal(expected, actual);

        static async Task<string[]> Warnings(CompilationTest test)
        {
            var run = test.Run();
            Assert.Empty(await run.AnalyzeAsync());
            var diagnostics = await run
                .Output.WithAnalyzers(FoamAnalyzerSet.All)
                .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
            Assert.Contains(
                diagnostics,
                static diagnostic =>
                    diagnostic.Id == "CS8509"
                    && diagnostic.Location.SourceTree?.FilePath == "Steps.cs"
                    && diagnostic
                        .Location.SourceTree.GetText(TestContext.Current.CancellationToken)
                        .Lines.GetLineFromPosition(diagnostic.Location.SourceSpan.Start)
                        .ToString()
                        .Contains("Incomplete"));
            return diagnostics
                .Where(static diagnostic =>
                    diagnostic.Location.SourceTree?.FilePath != "Steps.cs"
                    && diagnostic.Severity >= DiagnosticSeverity.Warning
                )
                .Select(static diagnostic => diagnostic.Id)
                .ToArray();
        }
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyMissingTypeArguments_When_TheInferredTypeNeedsAnAlias()
    {
        // arrange
        var library = new CompilationTest("namespace Other; public sealed class Type;", name: "Aliased")
            .Run()
            .EmitReference()
            .WithAliases(["Right"]);
        const string steps = """
            public static partial class Values
            {
                [Step] public sealed partial record Save<T>([Requires(nameof(T))] Workspace Value)
                {
                    private int Execute() => Value.Id;
                }
            }
            """;
        const string helper = """
            extern alias Right;
            using Foam;
            namespace Shop;
            public static partial class Foreign
            {
                [Step] public sealed partial record Get()
                {
                    private Right::Other.Type Execute() => new();
                }
            }
            """;
        var inline = Create("Ok(Id)");
        var local = Create(
            "Foreign.Get().Then(x => Read(x))",
            "private IStep<int> Read<T>(T value) => Values.Save<T>(new Workspace(Id));",
            steps);
        foreach (var test in new[] { inline, local })
        {
            test.AddReference(library);
            test.Add(helper, "Foreign.cs");
        }

        // act
        var expected = await Issues(inline);
        var run = local.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(expected);
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM231", issue.Id);
        Assert.Contains("Write the type arguments at the call", issue.GetMessage());
    }

    private static string[] ReadErrors(CompilationTest test)
        => test.Run()
            .Output.GetTypeByMetadataName("Shop.Operation+Error")!
            .GetUnionCaseFactories()
            .Select(static factory => factory.Parameters[0].Type.ToDisplayString())
            .ToArray();

    private static CompilationTest Create(string body, string methods = "", string extra = "", string aliases = "")
        => new(
            $$"""
            {{aliases}}
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace Shop;
            {{Types}}
            {{extra}}
            [Step] public sealed partial record Operation(int Id)
            {
                private IStep<int> Execute() => {{body}};
                {{methods}}
                public static async Task<string[]> Probe()
                {
                    var compiled = await StepRuntime.Default.RunAsync(Plan, new Operation(1), default);
                    var walked = await StepRuntime.Default.RunAsync(
                        Plan.RewriteWithoutCompiledMethods(), new Operation(1), default);
                    return [Show(compiled), Show(walked)];
                }
                private static string Show(Result<int> value)
                {
                    if (value.IsOk)
                    {
                        return value.Value.ToString();
                    }
                    var error = value.Error.Value.GetType();
                    return error.Name + ":" + error.GenericTypeArguments[0].Name;
                }
            }
            """,
            withImplementationOutput: true);

    private static async Task<string[]> Issues(CompilationTest test)
    {
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        if (diagnostics.Length == 0)
        {
            run.AssertValid();
        }
        return diagnostics.Select(static diagnostic => diagnostic.Id).ToArray();
    }

    private static async Task<string[]> Invoke(CompilationTest test)
    {
        var run = test.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var result = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        stream.Position = 0;
        var loader = new AssemblyLoadContext(nameof(PrivateCompositionGenericTests), isCollectible: true);
        try
        {
            var type = loader.LoadFromStream(stream).GetType("Shop.Operation")!;
            return await (Task<string[]>)type.GetMethod("Probe")!.Invoke(null, null)!;
        }
        finally
        {
            loader.Unload();
        }
    }
}
