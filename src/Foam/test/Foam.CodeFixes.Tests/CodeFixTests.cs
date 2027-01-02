using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.Loader;
using Foam.Testing.Compilation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

namespace Foam.CodeFixes.Tests;

/// <summary>
/// Checks edits against diagnostics from the real Foam generator and analyzers.
/// </summary>
public sealed class CodeFixTests
{
    private static readonly Lazy<ImmutableArray<MetadataReference>> s_references = new(() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(static path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray());

    private const string ImportSource = """
        using Foam;

        namespace App
        {
            [Step]
            public sealed partial record Read
            {
                private IStep<int> Execute() => Load(Flow.Ok(1));
            }
        }

        namespace Storage
        {
            public static partial class S
            {
                [Step]
                public sealed partial record Load(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next;
                }
            }
        }
        """;

    private const string ImportCollisionSource = """
        using Foam;

        namespace App
        {
            using static Other.SExtensions;

            [Step] public sealed partial record Write
            {
                private IStep<int> Execute() => Save();
            }

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Load(Flow.Ok(1));
            }

            [Step] public sealed partial record Reload
            {
                private IStep<int> Execute() => Load(Flow.Ok(1));
            }
        }

        namespace Other
        {
            public static partial class S
            {
                [Step] public sealed partial record Save
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }
        }

        namespace Storage
        {
            public static partial class S
            {
                [Step] public sealed partial record Load(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next;
                }

                [Step] public sealed partial record Save
                {
                    private Result<int> Execute() => Flow.Ok(3);
                }
            }
        }
        """;

    [Theory]
    [InlineData("private Result<Unit> Execute() => default;")]
    [InlineData("private void Execute() => Write();")]
    public async Task RegisterCodeFixes_Should_OfferNoEdit_When_AnOutcomeNeedsFOAM301(string execute)
    {
        // arrange
        const string id = "FOAM301";
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(
            workspace,
            $$"""
            using Foam;
            using static Foam.Flow;

            [Step] public sealed partial record SaveRecord
            {
                {{execute}}
                private static Result<Unit> Write() => Ok();
            }
            """);
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, id));

        // act
        var fixes = await GetFixesAsync(document, diagnostic);

        // assert
        Assert.DoesNotContain(id, new StepCodeFixProvider().FixableDiagnosticIds);
        Assert.DoesNotContain(id, new StaticImportCodeFixProvider().FixableDiagnosticIds);
        Assert.Empty(fixes);
    }

    [Theory]
    [InlineData("sealed record", "sealed partial record")]
    [InlineData("readonly record struct", "readonly partial record struct")]
    [InlineData("record", "partial record")]
    public async Task RegisterCodeFixes_Should_AddPartial_When_TheStepRecordOnlyLacksThatModifier(
        string beforeModifier, string afterModifier)
    {
        // arrange
        var before = $$"""
            using Foam;

            // Keep this comment with the record.
            [Step]
            {{beforeModifier}} Load
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            """;
        var expected = before.Replace($"{beforeModifier} Load", $"{afterModifier} Load", StringComparison.Ordinal);

        // act
        var actual = await ApplyAsync(before, "FOAM101");

        // assert
        Assert.Equal(expected, actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("S.Load().Map(x => S.Load()).Then(x => S.Load())", "S.Load().Then(x => S.Load()).Then(x => S.Load())")]
    public async Task RegisterCodeFixes_Should_ComposeProjection_When_AFactoryIsUsedAsData(
        string beforePlan, string afterPlan)
    {
        // arrange
        var before = Composition(beforePlan);

        // act
        var actual = await ApplyAsync(before, "FOAM205");

        // assert
        Assert.Equal(Composition(afterPlan), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("S.Load().Do(x => S.Load())", "S.Load().Then(x => S.Load())")]
    [InlineData("S.Load() /* keep */ .Do(S.Load())", "S.Load() /* keep */ .Then(S.Load())")]
    [InlineData("S.Load().Do(x => S.Load().Map(y => x + y))", "S.Load().Then(x => S.Load().Map(y => x + y))")]
    public async Task RegisterCodeFixes_Should_KeepValue_When_TheSuccessTypeStaysTheSame(
        string beforePlan, string afterPlan)
    {
        // arrange
        var before = Composition(beforePlan);

        // act
        var actual = await ApplyAsync(before, "FOAM208");

        // assert
        Assert.Equal(Composition(afterPlan), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("public async", "private async")]
    [InlineData("protected internal async", "private async")]
    [InlineData("private protected async", "private async")]
    [InlineData("protected internal /* keep */ async", "private /* keep */ async")]
    public async Task RegisterCodeFixes_Should_MakeExecutePrivate(string modifiers, string replacement)
    {
        var source = $$"""
            using Foam;
            using System.Threading.Tasks;

            [Step]
            public partial record Load
            {
                {{modifiers}} ValueTask<Result<int>> Execute() => Flow.Ok(await Task.FromResult(1));
            }
            """;

        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, "FOAM209"));

        var action = Assert.Single(await GetFixesAsync(document, diagnostic));
        var actual = await ApplyAsync(document, action);

        Assert.Equal("Make Execute private", action.Title);
        Assert.Equal(source.Replace(modifiers, replacement, StringComparison.Ordinal), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    private const string VirtualExecute =
        "[Step] public partial record VirtualStep { public virtual int Execute() => 1; }";
    private const string AbstractExecute =
        "[Step] public abstract partial record AbstractStep { protected abstract int Execute(); }";
    private const string OverrideExecute =
        "[Step] public partial record OverrideStep : BaseStep { public override int Execute() => 2; }";
    private const string SealedOverrideExecute =
        "[Step] public partial record SealedStep : BaseStep { public sealed override int Execute() => 2; }";
    private const string InheritanceSource = """
        using Foam;
        public record BaseStep { public virtual int Execute() => 0; }
        """;

    [Theory]
    [InlineData(VirtualExecute)]
    [InlineData(AbstractExecute)]
    [InlineData(OverrideExecute)]
    [InlineData(SealedOverrideExecute)]
    public async Task RegisterCodeFixes_Should_DeclinePrivateExecute_When_ExecuteIsPolymorphic(string declaration)
    {
        var source = InheritanceSource + "\n" + declaration;
        AssertNoCompilerErrors(source);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, "FOAM209"));

        Assert.Empty(await GetFixesAsync(document, diagnostic));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixAll_Should_SkipPolymorphicExecute_When_MakingExecutePrivate(bool includeOrdinary)
    {
        const string id = "FOAM209";
        var unsupported = string.Join('\n', InheritanceSource, VirtualExecute, AbstractExecute, OverrideExecute);
        const string ordinary = """

            [Step] public partial record One { public int Execute() => 3; }
            [Step] public partial record Two { protected internal /* keep */ int Execute() => 4; }
            """;
        var before = includeOrdinary ? unsupported + ordinary : unsupported;
        AssertNoCompilerErrors(before);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, before);
        var diagnostics = await GetDiagnosticsAsync(document, id);
        Assert.Equal(includeOrdinary ? 5 : 3, diagnostics.Length);
        var context = new FixAllContext(
            document,
            Provider(id),
            FixAllScope.Document,
            id,
            [id],
            new DocumentDiagnostics(diagnostics),
            TestContext.Current.CancellationToken);

        var action = await context.CodeFixProvider.GetFixAllProvider()!.GetFixAsync(context);

        if (!includeOrdinary)
        {
            Assert.Null(action);
            return;
        }

        Assert.NotNull(action);
        var actual = await ApplyAsync(document, action);
        var expected =
            unsupported
            + ordinary
                .Replace("public int Execute", "private int Execute", StringComparison.Ordinal)
                .Replace("protected internal /* keep */", "private /* keep */", StringComparison.Ordinal);
        Assert.Equal(expected, actual);
        AssertNoCompilerErrors(actual);
        Assert.Equal(3, FoamCompilation.Verify(actual).Diagnostics.Count(d => d.Id == id));
    }

    private const string DirectInterfaceExecute = """
        public interface IDirect { int Execute(); }
        [Step] public partial record DirectStep : IDirect { public int Execute() => 1; }
        """;

    private const string InheritedInterfaceExecute = """
        public interface IExecute<T> { T Execute(); }
        public interface IInherited : IExecute<int> { }
        [Step] public partial record InheritedStep : IInherited { public int Execute() => 2; }
        """;

    private const string DefaultInterfaceExecute = """
        public interface IWithDefault { int Execute() => 0; }
        [Step] public partial record DefaultStep : IWithDefault { public int Execute() => 3; }
        public static class Caller { public static int Run(IWithDefault step) => step.Execute(); }
        """;

    [Theory]
    [InlineData(DirectInterfaceExecute)]
    [InlineData(InheritedInterfaceExecute)]
    [InlineData(DefaultInterfaceExecute)]
    public async Task RegisterCodeFixes_Should_DeclinePrivateExecute_When_ExecuteImplementsAnInterface(
        string declaration)
    {
        var source = "using Foam;\n" + declaration;
        AssertNoCompilerErrors(source);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, "FOAM209"));

        Assert.Empty(await GetFixesAsync(document, diagnostic));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FixAll_Should_SkipInterfaceImplementations_When_MakingExecutePrivate(bool includeOrdinary)
    {
        const string id = "FOAM209";
        var unsupported = string.Join(
            '\n',
            "using Foam;",
            DirectInterfaceExecute,
            InheritedInterfaceExecute,
            DefaultInterfaceExecute);
        const string ordinary = """

            public interface IOverload { int Execute(int input) => input; }
            [Step] public partial record OrdinaryStep : IOverload { public int Execute() => 4; }
            """;
        var before = includeOrdinary ? unsupported + ordinary : unsupported;
        AssertNoCompilerErrors(before);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, before);
        var diagnostics = await GetDiagnosticsAsync(document, id);
        Assert.Equal(includeOrdinary ? 4 : 3, diagnostics.Length);
        var context = new FixAllContext(
            document,
            Provider(id),
            FixAllScope.Document,
            id,
            [id],
            new DocumentDiagnostics(diagnostics),
            TestContext.Current.CancellationToken);

        var action = await context.CodeFixProvider.GetFixAllProvider()!.GetFixAsync(context);

        if (!includeOrdinary)
        {
            Assert.Null(action);
            return;
        }

        Assert.NotNull(action);
        var actual = await ApplyAsync(document, action);
        Assert.Equal(
            unsupported + ordinary.Replace("public int Execute()", "private int Execute()", StringComparison.Ordinal),
            actual);
        AssertNoCompilerErrors(actual);
        Assert.Equal(3, FoamCompilation.Verify(actual).Diagnostics.Count(d => d.Id == id));
    }

    [Theory]
    [InlineData("Load")]
    [InlineData("global::Storage.Load")]
    public async Task RegisterCodeFixes_Should_ConstructTheQualifiedStep_When_ATopLevelStepIsCalled(string call)
    {
        // arrange
        var source = $$"""
            using Foam;

            namespace App
            {
                [Step] public sealed partial record Read
                {
                    private IStep<int> Execute() => {{call}} /* keep */ ();
                }
            }

            namespace Storage
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }

            namespace App.Storage { public sealed class Load { } }
            """;
        var expected = source.Replace($"=> {call}", "=> new global::Storage.Load", StringComparison.Ordinal);

        // act
        var actual = await ApplyAsync(source, "FOAM210");

        // assert
        Assert.Equal(expected, actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_UseTheConstructorParameterName_When_TheCallHasANamedArgument()
    {
        // arrange
        const string source = """
            using Foam;
            namespace Storage;

            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Load(id: Id);
            }

            [Step] public sealed partial record Load(int Id)
            {
                private int Execute() => Id;
            }
            """;
        var expected = source.Replace("Load(id: Id)", "new global::Storage.Load(Id: Id)", StringComparison.Ordinal);

        // act
        var actual = await ApplyAsync(source, "FOAM210");

        // assert
        Assert.Equal(expected, actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_NoConstructorParameterMatchesTheArgumentName()
    {
        // arrange
        const string source = """
            using Foam;
            namespace Storage;

            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => Load(unknown: Id);
            }

            [Step] public sealed partial record Load(int Id)
            {
                private int Execute() => Id;
            }
            """;
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var issue = Assert.Single(await GetDiagnosticsAsync(document, "FOAM210"));

        // act
        var actions = await GetFixesAsync(document, issue);

        // assert
        Assert.Empty(actions);
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_ImportTheGroupExtensions_When_AWrapperIsNotImported()
    {
        // arrange
        const string before = """
            using Foam;

            namespace App
            {
                [Step] public sealed partial record Read
                {
                    private IStep<int> Execute() => Forward(Flow.Ok(1));
                }
            }

            namespace Storage
            {
                public static partial class Operators
                {
                    [Step] public sealed partial record Forward<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Next;
                    }
                }
            }
            """;
        var expected = before.Replace(
            "namespace App\n{\n",
            "namespace App\n{\n    using static global::Storage.OperatorsExtensions;\n\n",
            StringComparison.Ordinal);

        // act
        var actual = await ApplyAsync(before, "FOAM210");

        // assert
        Assert.Equal(expected, actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_DeclineTheGroupImport_When_ItWouldChangeAnExistingCall()
    {
        // arrange
        var source = ImportCollisionSource
            .Replace(
                "namespace Storage\n{\n    public static partial class S",
                "namespace Storage\n{\n    public static partial class Operators",
                StringComparison.Ordinal)
            .Replace("Load", "Forward", StringComparison.Ordinal);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var issue = (await GetDiagnosticsAsync(document, "FOAM210"))[0];

        // act
        var actions = await GetFixesAsync(document, issue);

        // assert
        Assert.Equal("using static Storage.OperatorsExtensions;", issue.Properties["foam.fix"]);
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("FOAM101", "using Foam; [Step] record struct Load { private Result<int> Execute() => Flow.Ok(1); }")]
    [InlineData(
        "FOAM101",
        "using Foam; public class Outer { [Step] record Load { private Result<int> Execute() => Flow.Ok(1); } }")]
    [InlineData("FOAM101", "using Foam; [Step] abstract record Load { private Result<int> Execute() => Flow.Ok(1); }")]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_PartialAloneCannotRepairTheDeclaration(string id, string source)
    {
        // arrange
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, id)));

        // assert
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("FOAM205", "Flow.Ok<S.Load>(S.Load()).Then(x => S.Load())")]
    [InlineData("FOAM205", "S.Load().Map(x => x > 0 ? (object)S.Load() : x).Then(x => S.Load())")]
    [InlineData("FOAM208", "S.Load().Do(x => Flow.Ok(\"text\"))")]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_TheCompositionNeedsAnAuthorDecision(string id, string plan)
    {
        // arrange
        var source = Composition(plan);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, id)));

        // assert
        Assert.Empty(actions);
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_ComposingTheProjectionWouldBreakTheReturnType()
    {
        // arrange
        var source = Composition("S.Load().Map(x => S.Load())")
            .Replace("IStep<int> Execute()", "IStep<IStep<int>> Execute()", StringComparison.Ordinal);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, "FOAM205")));

        // assert
        Assert.Empty(actions);
    }

    private const string OverloadSource = """
        using Foam;
        using Storage;
        using static Other.SExtensions;

        namespace App
        {
            [Step] public sealed partial record Read(string Name)
            {
                private IStep<int> Execute() => Load(Flow.Ok(1), Name);
            }
        }

        namespace Other
        {
            public static partial class S
            {
                [Step] public sealed partial record Load(IStep<int> Next, int Id)
                {
                    private IStep<int> Execute() => Next;
                }
            }
        }

        namespace Storage
        {
            public static partial class S
            {
                [Step] public sealed partial record Load(IStep<int> Next, string Name)
                {
                    private IStep<int> Execute() => Next;
                }
            }
        }
        """;

    [Fact]
    public async Task RegisterCodeFixes_Should_AddUsingStatic_When_OnlyTheStepOfAnotherNamespaceTakesTheArguments()
    {
        // arrange
        var expected = OverloadSource.Replace(
            "namespace App\n{\n",
            "namespace App\n{\n    using static global::Storage.SExtensions;\n\n",
            StringComparison.Ordinal);

        // act
        var actual = await ApplyAsync(OverloadSource, "FOAM210");

        // assert
        Assert.Equal(expected, actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_ANearerImportHidesTheStepThatFits()
    {
        // arrange
        var source = OverloadSource
            .Replace("using static Other.SExtensions;", "using static Storage.SExtensions;", StringComparison.Ordinal)
            .Replace(
                "namespace App\n{\n",
                "namespace App\n{\n    using static Other.SExtensions;\n",
                StringComparison.Ordinal);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, "FOAM210")));

        // assert
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("Load")]
    [InlineData("OperatorsExtensions.Load")]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_AGroupedMethodGroupIsNotVisible(string method)
    {
        // arrange
        var source = $$"""
            using Foam;
            namespace App;

            public static partial class Operators
            {
                [Step] public sealed partial record Load(int Id)
                {
                    private int Execute() => Id;
                }
            }

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => Flow.Ok(1).Then({{method}});
            }
            """;
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, "FOAM210")));

        // assert
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("Loadd()")]
    [InlineData("Unknown()")]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_ThereIsNoStaticImportEdit(string call)
    {
        // arrange
        var source = ImportSource.Replace("=> Load(Flow.Ok(1));", $"=> {call};", StringComparison.Ordinal);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, "FOAM210")));

        // assert
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData("using Foam;", "namespace App\n{\n    using static Other.SExtensions;", true)]
    [InlineData("using Foam;\nusing static Other.SExtensions;", "namespace App\n{", false)]
    public async Task RegisterCodeFixes_Should_OfferNothing_When_ImportWouldChangeAnotherCall(
        string fileUsings, string namespaceStart, bool isAmbiguous)
    {
        // arrange
        var before = ImportCollisionSource
            .Replace("using Foam;", fileUsings, StringComparison.Ordinal)
            .Replace("namespace App\n{\n    using static Other.SExtensions;", namespaceStart, StringComparison.Ordinal);
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, before);
        var diagnostics = await GetDiagnosticsAsync(document, "FOAM210");
        Assert.Equal(2, diagnostics.Length);
        var withImport = before.Replace(
            "namespace App\n{",
            "namespace App\n{\n    using static global::Storage.SExtensions;",
            StringComparison.Ordinal);
        // Beside the other import, 'Save()' fits two steps equally well. Nearer than the other import, the new one
        // hides it, and 'Save()' runs the other step without a diagnostic.
        Assert.Equal(
            isAmbiguous,
            FoamCompilation.Verify(withImport).Diagnostics.Any(static diagnostic => diagnostic.Id == "FOAM202"));

        // act
        var actions = await GetFixesAsync(document, diagnostics[0]);

        // assert
        Assert.Empty(actions);
    }

    [Theory]
    [InlineData(
        "FOAM101",
        "using Foam;\n[Step] record One { private Result<int> Execute() => Flow.Ok(1); }\n[Step] record Two { private Result<int> Execute() => Flow.Ok(2); }",
        "[Step] record",
        "[Step] partial record")]
    [InlineData("FOAM205", "S.Load().Map(x => S.Load()).Then(x => S.Load())", ".Map(", ".Then(")]
    [InlineData("FOAM208", "S.Load().Do(x => S.Load())", ".Do(", ".Then(")]
    public async Task FixAll_Should_ApplyBothEdits_When_TwoStepsReportTheSameDiagnostic(
        string id, string source, string oldCode, string newCode)
    {
        // arrange
        var before = id == "FOAM101" ? source : Composition($"choose ? {source} : {source}", "(bool choose)");

        // act
        var actual = await ApplyAllAsync(before, id);

        // assert
        Assert.Equal(before.Replace(oldCode, newCode, StringComparison.Ordinal), actual);
        Assert.DoesNotContain(FoamCompilation.Verify(actual).Diagnostics, diagnostic => diagnostic.Id == id);
    }

    [Theory]
    [InlineData("[Ensures<Proof>] int Value", "", "[Proves<Proof>] int Value", "")]
    [InlineData("[EnsuresAttribute<Proof>] int Value", "", "[ProvesAttribute<Proof>] int Value", "")]
    [InlineData("[Foam.Ensures<Proof>] int Value", "", "[Foam.Proves<Proof>] int Value", "")]
    [InlineData(
        "[global::Foam.EnsuresAttribute<Proof>] int Value",
        "",
        "[global::Foam.ProvesAttribute<Proof>] int Value",
        "")]
    [InlineData("[Lib::Ensures<Proof>] int Value", "", "[Lib::Proves<Proof>] int Value", "")]
    [InlineData("[Ensures<List<Proof>>] int Value", "", "[Proves<List<Proof>>] int Value", "")]
    [InlineData("[Requires<Other>, Ensures<Proof>] int Value", "", "[Requires<Other>, Proves<Proof>] int Value", "")]
    [InlineData("int Value", "[return: Ensures<Proof>]", "int Value", "[return: Proves<Proof>]")]
    [InlineData(
        "int Value",
        "[return: Foam.EnsuresAttribute<Proof>]",
        "int Value",
        "[return: Foam.ProvesAttribute<Proof>]")]
    [InlineData("[/* a */ Ensures /* b */ <Proof>] int Value", "", "[/* a */ Proves /* b */ <Proof>] int Value", "")]
    public async Task ApplyFix_Should_ChangeOnlyTheAttributeName_When_ALeafDeclaresEnsures(
        string input,
        string result,
        string fixedInput,
        string fixedResult)
    {
        // arrange
        var before = Leaf(input, result);

        // act
        var actual = await ApplyAsync(before, "FOAM405");

        // assert
        Assert.Equal(Leaf(fixedInput, fixedResult), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData(
        "[Ensures<Proof>, Ensures<Other>] int Value",
        "",
        "[Proves<Proof>, Proves<Other>] int Value",
        "")]
    [InlineData(
        "[Foam.Ensures<Proof>] int Value",
        "[return: EnsuresAttribute<Proof>]",
        "[Foam.Proves<Proof>] int Value",
        "[return: ProvesAttribute<Proof>]")]
    public async Task FixAll_Should_ChangeEveryAttribute_When_ALeafDeclaresEnsuresTwice(
        string input,
        string result,
        string fixedInput,
        string fixedResult)
    {
        // act
        var actual = await ApplyAllAsync(Leaf(input, result), "FOAM405");

        // assert
        Assert.Equal(Leaf(fixedInput, fixedResult), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task RegisterFix_Should_OfferNothing_When_ACompositionDeclaresProves()
    {
        // arrange
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(
            workspace,
            Leaf("[Proves<Proof>] int Value", "")
                + "\n[Step] public partial record Both([Proves<Proof>] int Value) "
                + "{ private IStep<int> Execute() => new Check(Value); }");

        // act
        var actions = await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, "FOAM405")));

        // assert
        Assert.Empty(actions);
    }

    [Fact]
    public async Task FixAll_Should_ImportFactoryOnce_When_TwoCallsNeedTheSameDirective()
    {
        // arrange
        var before = ImportSource
            .Replace("record Read", "record Read(bool Choose)", StringComparison.Ordinal)
            .Replace(
                "=> Load(Flow.Ok(1));",
                "=> Choose ? Load(Flow.Ok(1)) : Load(Flow.Ok(1));",
                StringComparison.Ordinal);

        // act
        var actual = await ApplyAllAsync(before, "FOAM210");

        // assert
        Assert.Equal(
            before.Replace(
                "namespace App\n{\n",
                "namespace App\n{\n    using static global::Storage.SExtensions;\n\n",
                StringComparison.Ordinal),
            actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task FixAll_Should_LeaveSourceUnchanged_When_TheOnlyImportWouldMakeAnotherCallAmbiguous()
    {
        // arrange
        var before = ImportCollisionSource;

        // act
        var actual = await ApplyAllAsync(before, "FOAM210");

        // assert
        Assert.Equal(before, actual);
    }

    [Fact]
    public async Task FixAll_Should_KeepTheHarmlessImport_When_AnotherImportWouldMakeACallAmbiguous()
    {
        // arrange
        var before =
            ImportCollisionSource.Replace(
                "record Reload\n    {\n        private IStep<int> Execute() => Load(Flow.Ok(1));",
                "record Reload\n    {\n        private IStep<int> Execute() => Fetch(Flow.Ok(4));",
                StringComparison.Ordinal)
            + "\n\n"
            + """
                namespace Network
                {
                    public static partial class S
                    {
                        [Step] public sealed partial record Fetch(IStep<int> Next)
                        {
                            private IStep<int> Execute() => Next;
                        }
                    }
                }
                """;
        var expected = before.Replace(
            "using static Other.SExtensions;",
            "using static Other.SExtensions;\n    using static global::Network.SExtensions;",
            StringComparison.Ordinal);

        // act
        var actual = await ApplyAllAsync(before, "FOAM210");

        // assert
        Assert.Equal(expected, actual, ignoreLineEndingDifferences: true);
        Assert.Equal("FOAM210", Assert.Single(FoamCompilation.Verify(actual).Diagnostics).Id);
    }

    [Fact]
    public async Task FixAll_Should_KeepTheFirstImport_When_TwoNewImportsWouldCollide()
    {
        // arrange
        var before = ImportCollisionSource
            .Replace("    using static Other.SExtensions;\n\n", "", StringComparison.Ordinal)
            .Replace("[Step] public sealed partial record Write", "public sealed class Write", StringComparison.Ordinal)
            .Replace("=> Load(Flow.Ok(1));\n    }\n}", "=> Fetch(Flow.Ok(4));\n    }\n}", StringComparison.Ordinal)
            .Replace(
                "namespace Other\n{\n    public static partial class S\n    {\n",
                """
                namespace Other
                {
                    public static partial class S
                    {
                        [Step] public sealed partial record Fetch(IStep<int> Next)
                        {
                            private IStep<int> Execute() => Next;
                        }

                """ + "\n",
                StringComparison.Ordinal);
        var expected = before.Replace(
            "namespace App\n{\n",
            "namespace App\n{\n    using static global::Storage.SExtensions;\n\n",
            StringComparison.Ordinal);

        // act
        var actual = await ApplyAllAsync(before, "FOAM210");

        // assert
        Assert.Equal(expected, actual);
    }

    private static string Composition(string plan, string inputs = "")
        => $$"""
            using Foam;

            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Flow.Ok(1);
                }
            }

            [Step] public sealed partial record Read{{inputs}}
            {
                private IStep<int> Execute() => {{plan}};
            }
            """;

    [Theory]
    [InlineData(
        "FOAM220",
        "Ok(Lines.Select(line => Reserve(line))).Then(_ => Reserve(0))",
        "global::Foam.Flow.ForEach(Lines, line => Reserve(line)).Then(_ => Reserve(0))")]
    [InlineData(
        "FOAM220",
        "Ok(Lines.Select(line => Make(line))).Then(_ => Reserve(0))",
        "global::Foam.Flow.ForEach(Lines, line => Make(line)).Then(_ => Reserve(0))")]
    [InlineData(
        "FOAM220",
        "Reserve(0).Map(_ => Lines.Select(line => Reserve(line))).Then(_ => Reserve(0))",
        "Reserve(0).Then(_ => global::Foam.Flow.ForEach(Lines, line => Reserve(line))).Then(_ => Reserve(0))")]
    [InlineData(
        "FOAM221",
        "Lines.ForEach(line => Reserve(line))",
        "global::Foam.Flow.ForEach(Lines, line => Reserve(line))")]
    [InlineData(
        "FOAM221",
        "Read().Then(lines => lines.ForEach(line => Reserve(line)))",
        "Read().Then(lines => global::Foam.Flow.ForEach(lines, line => Reserve(line)))")]
    public async Task RegisterCodeFixes_Should_ComposePerItemSteps(string id, string plan, string fixedPlan)
    {
        var value = id == "FOAM220" ? "int" : "ImmutableArray<int>";
        var actual = await ApplyAsync(ForEachComposition(value, plan), id);

        Assert.Equal(ForEachComposition(value, fixedPlan), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("List<int>")]
    [InlineData("ImmutableArray<int>")]
    public async Task RegisterCodeFixes_Should_RewriteTheDeclaredResult_When_SelectIsTheComposition(string collection)
    {
        var source = ForEachComposition("IEnumerable<Reserve>", "Ok(Lines.Select(line => Reserve(line)))")
            .Replace("Change(List<int> Lines)", $"Change({collection} Lines)", StringComparison.Ordinal);

        var actual = await ApplyAsync(source, "FOAM220");

        Assert.Equal(
            ForEachComposition(
                    "global::System.Collections.Immutable.ImmutableArray<int>",
                    "global::Foam.Flow.ForEach(Lines, line => Reserve(line))")
                .Replace("Change(List<int> Lines)", $"Change({collection} Lines)", StringComparison.Ordinal),
            actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData("int", "Ok(Lines.Select(line => Reserve(line)).Count())")]
    [InlineData("int", "Ok(Lines.Select((line, index) => Reserve(line + index))).Then(_ => Reserve(0))")]
    [InlineData("int", "Ok(Lines.Select(line => { return Reserve(line); })).Then(_ => Reserve(0))")]
    [InlineData("int", "Ok(Lines.Select(line => Build(line))).Then(_ => Reserve(0))")]
    [InlineData(
        "IEnumerable<IStep<IEnumerable<Reserve>>>",
        "Ok(Lines.Select(line => Ok(Lines.Select(item => Reserve(item)))))")]
    public async Task RegisterCodeFixes_Should_LeaveSelectDataAlone_When_TheEditCannotComposeIt(
        string value,
        string plan)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, ForEachComposition(value, plan));
        var diagnostics = await GetDiagnosticsAsync(document, "FOAM220");

        Assert.NotEmpty(diagnostics);
        foreach (var diagnostic in diagnostics)
        {
            Assert.Empty(await GetFixesAsync(document, diagnostic));
        }
    }

    [Fact]
    public async Task RegisterCodeFixes_Should_DeclineTheEdit_When_ItWouldProduceARejectedPlanWithASuffix()
    {
        // arrange
        const string select = "Ok(Lines.Select(line => Reserve(new Local(line).Value)))";
        const string forEach = "global::Foam.Flow.ForEach(Lines, line => Reserve(new Local(line).Value))";
        var source =
            ForEachComposition("int", select + ".Then(_ => Reserve(0))")
                .Replace("record Change", "record change", StringComparison.Ordinal)
            + """

                file sealed record Local(int Value);
                [Step] public sealed partial record Change
                {
                    private IStep<int> Execute() => Ok(1);
                }
                """;
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var edited = document.WithText(SourceText.From(source.Replace(select, forEach, StringComparison.Ordinal)));
        var compilation = (await edited.Project.GetCompilationAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains(
            compilation.SyntaxTrees,
            tree => Path.GetFileName(tree.FilePath) == "Foam.RejectedPlan.Stock.change.0.1.g.cs");
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, "FOAM220"));

        // act
        var actions = await GetFixesAsync(document, diagnostic);

        // assert
        Assert.Empty(actions);
    }

    [Fact]
    public async Task ApplyFix_Should_ComposeTheForEach_When_TheRejectedPlanHintHasASuffix()
    {
        // arrange
        const string loop = "lines.ForEach(line => Reserve(line))";
        const string repair = "global::Foam.Flow.ForEach(lines, line => Reserve(line))";
        var source =
            ForEachComposition("ImmutableArray<int>", $"Read().Then(lines => {loop})")
                .Replace("record Change", "record change", StringComparison.Ordinal)
            + """

                [Step] public sealed partial record Change
                {
                    private IStep<int> Execute() => Ok(1);
                }
                """;
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var compilation = (await document.Project.GetCompilationAsync(TestContext.Current.CancellationToken))!;
        Assert.Contains(
            "Foam.RejectedPlan.Stock.change.0.1.g.cs",
            compilation.SyntaxTrees.Select(tree => Path.GetFileName(tree.FilePath)));
        var diagnostic = Assert.Single(await GetDiagnosticsAsync(document, "FOAM221"));

        // act
        var fix = Assert.Single(await GetFixesAsync(document, diagnostic));
        var actual = await ApplyAsync(document, fix);

        // assert
        Assert.Equal(source.Replace(loop, repair, StringComparison.Ordinal), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData(false, "Ok")]
    [InlineData(true, "global::Foam.Flow.Ok")]
    public async Task ApplyFix_Should_PreserveTheArmTrivia_When_APlanBranchNeedsOk(bool shadow, string target)
    {
        // arrange
        const string arm = "Load(/* input */ Id)";
        var before = BranchComposition($"Flag ? /* before */ {arm} /* after */ : Error(new Taken())", shadow);

        // act
        var actual = await ApplyAsync(before, "FOAM230");

        // assert
        Assert.Equal(before.Replace(arm, $"{target}({arm})", StringComparison.Ordinal), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Fact]
    public async Task FixAll_Should_WrapBothArms_When_TwoCompositionsNeedOk()
    {
        // arrange
        const string body = "Flag ? Load(Id) : Error(new Taken())";
        var before =
            BranchComposition(body, shadow: false)
            + $$"""

                [Step] public sealed partial record Second(bool Flag, int Id)
                {
                    private IStep<int> Execute() => {{body}};
                }
                """;

        // act
        var actual = await ApplyAllAsync(before, "FOAM230");

        // assert
        Assert.Equal(before.Replace("Load(Id)", "Ok(Load(Id))", StringComparison.Ordinal), actual);
        FoamCompilation.Verify(actual).ShouldHaveNoFoamDiagnostics();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FixAll_Should_WrapBothArms_When_OneCompositionNeedsOkTwice(bool referenced)
    {
        // arrange
        const string leaves = """
            namespace BranchLeaves
            {
                public static partial class S
                {
                    [Step] public sealed partial record Load(int Id) { private int Execute() => Id; }
                    [Step] public sealed partial record Create(int Id) { private int Execute() => Id + 10; }
                }
            }
            """;
        const string body =
            "from p in Load(0) from q in Flag ? Load(1) : Create(2) " + "from r in Flag ? Load(q) : Create(q) select r";
        const string imports = """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static BranchLeaves.SExtensions;
            """;
        var before = $$"""
            {{imports}}
            {{(referenced ? "" : leaves)}}
            [Step] public sealed partial record Both(bool Flag)
            {
                private IStep<int> Execute() => {{body}};

                public static async Task<int> Probe()
                    => (await StepRuntime.Default.RunAsync(Plan, new Both(false), default)).Value;
            }
            """;
        var token = TestContext.Current.CancellationToken;
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, before);
        var context = new AssemblyLoadContext(nameof(CodeFixTests), isCollectible: true);
        try
        {
            if (referenced)
            {
                using var libraryWorkspace = new AdhocWorkspace();
                var library = AddDocument(libraryWorkspace, "using Foam;\n" + leaves);
                var libraryProject = library.Project.WithAssemblyName("BranchLeaves");
                var libraryCompilation = (await libraryProject.GetCompilationAsync(token))!;
                using var libraryImage = Emit(libraryCompilation);
                context.LoadFromStream(libraryImage);
                document = document
                    .Project.AddMetadataReference(MetadataReference.CreateFromImage(libraryImage.ToArray()))
                    .GetDocument(document.Id)!;
            }
            var compilation = (await document.Project.GetCompilationAsync(token))!;
            var analyzers = document.Project.AnalyzerReferences.Single().GetAnalyzers(LanguageNames.CSharp);
            var issues = await compilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync(token);
            var diagnostics = issues.Where(issue => issue.Id == "FOAM230").ToImmutableArray();

            // act
            var actual = await ApplyAllAsync(document, "FOAM230", diagnostics);

            // assert
            Assert.Equal(
                before
                    .Replace("? Load(1)", "? Ok(Load(1))", StringComparison.Ordinal)
                    .Replace("? Load(q)", "? Ok(Load(q))", StringComparison.Ordinal),
                actual);
            var fixedDocument = document.WithText(SourceText.From(actual));
            var fixedCompilation = (await fixedDocument.Project.GetCompilationAsync(token))!;
            Assert.Empty(await fixedCompilation.WithAnalyzers(analyzers).GetAnalyzerDiagnosticsAsync(token));
            using var image = Emit(fixedCompilation);
            var probe = context.LoadFromStream(image).GetType("Both")!.GetMethod("Probe")!;
            Assert.Equal(22, await (Task<int>)probe.Invoke(null, null)!);
        }
        finally
        {
            context.Unload();
        }

        MemoryStream Emit(Compilation compilation)
        {
            var image = new MemoryStream();
            var result = compilation.Emit(image, cancellationToken: token);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            image.Position = 0;
            return image;
        }
    }

    private static string BranchComposition(string body, bool shadow)
        => $$"""
            using Foam;
            using static Foam.Flow;
            using static App.SExtensions;
            namespace App;

            public sealed record Taken;
            public static partial class S
            {
                [Step] public sealed partial record Load(int Id) { private int Execute() => Id; }
                {{(
                    shadow
                        ? "[Step] public sealed partial record Ok(Load Source) { private int Execute() => Source.Id; }"
                        : "")}}
            }
            [Step] public sealed partial record First(bool Flag, int Id)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;

    private static void AssertNoCompilerErrors(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp15));
        var compilation = CSharpCompilation.Create(
            "Sample",
            [tree],
            s_references.Value,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(
            compilation
                .GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    private static string ForEachComposition(string value, string plan)
        => $$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Linq;
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;

            public static partial class S
            {
                [Step] public readonly partial record struct Reserve(int Line)
                {
                    private int Execute() => Line;
                }
                [Step] public sealed partial record Read
                {
                    private List<int> Execute() => [1, 2];
                }
            }
            [Step] public sealed partial record Change(List<int> Lines)
            {
                private static IStep<int> Make(int line) => Reserve(line);
                internal static IStep<int> Build(int line) => Reserve(line);
                private IStep<{{value}}> Execute() => {{plan}};
            }
            """;

    private static string Leaf(string input, string result)
        => $$"""
            using System.Collections.Generic;
            using Foam;
            using Lib = Foam;
            namespace App;
            public sealed class Proof;
            public sealed class Other;
            [Step] public partial record Check({{input}}) { {{result}} private int Execute() => Value; }
            """;

    private static Document AddDocument(AdhocWorkspace workspace, string source)
    {
        var analyzer = new AnalyzerFileReference(
            Path.Combine(AppContext.BaseDirectory, "Foam.Analyzers.dll"),
            new TestAnalyzerLoader());
        return workspace
            .AddProject("Sample", LanguageNames.CSharp)
            .WithCompilationOptions(new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .WithParseOptions(new CSharpParseOptions(LanguageVersion.CSharp15))
            .WithMetadataReferences(s_references.Value)
            .AddAnalyzerReference(analyzer)
            .AddDocument("Source1.cs", SourceText.From(source), filePath: "Source1.cs");
    }

    private static async Task<ImmutableArray<Diagnostic>> GetDiagnosticsAsync(Document document, string id)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = (await document.GetSyntaxTreeAsync(cancellationToken))!;
        var source = (await tree.GetTextAsync(cancellationToken)).ToString();
        // FoamCompilation creates its own trees. BatchFixer looks up documents by tree identity.
        return FoamCompilation.Verify(source).Diagnostics.Where(diagnostic => diagnostic.Id == id)
            .Select(diagnostic => Diagnostic.Create(diagnostic.Id, diagnostic.Descriptor.Category,
                diagnostic.GetMessage(), diagnostic.Severity, diagnostic.DefaultSeverity,
                diagnostic.Descriptor.IsEnabledByDefault, diagnostic.WarningLevel,
                location: tree.GetLocation(diagnostic.Location.SourceSpan), properties: diagnostic.Properties))
            .ToImmutableArray();
    }

    private static CodeFixProvider Provider(string id)
        => id == "FOAM210" ? new StaticImportCodeFixProvider() : new StepCodeFixProvider();

    private static async Task<List<CodeAction>> GetFixesAsync(Document document, Diagnostic diagnostic)
    {
        var actions = new List<CodeAction>();
        var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add(action),
            TestContext.Current.CancellationToken);
        await Provider(diagnostic.Id).RegisterCodeFixesAsync(context);
        return actions;
    }

    private static async Task<string> ApplyAsync(string source, string id)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var action = Assert.Single(await GetFixesAsync(document, Assert.Single(await GetDiagnosticsAsync(document, id))));
        return await ApplyAsync(document, action);
    }

    private static async Task<string> ApplyAllAsync(string source, string id)
    {
        using var workspace = new AdhocWorkspace();
        var document = AddDocument(workspace, source);
        var diagnostics = await GetDiagnosticsAsync(document, id);
        return await ApplyAllAsync(document, id, diagnostics);
    }

    private static async Task<string> ApplyAllAsync(
        Document document,
        string id,
        ImmutableArray<Diagnostic> diagnostics)
    {
        Assert.Equal(2, diagnostics.Length);
        var context = new FixAllContext(document, Provider(id), FixAllScope.Document, id, [id],
            new DocumentDiagnostics(diagnostics), TestContext.Current.CancellationToken);
        var action = await context.CodeFixProvider.GetFixAllProvider()!.GetFixAsync(context);
        Assert.NotNull(action);
        return await ApplyAsync(document, action);
    }

    private static async Task<string> ApplyAsync(Document document, CodeAction action)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var operations = await action.GetOperationsAsync(cancellationToken);
        var changed = Assert.Single(operations.OfType<ApplyChangesOperation>()).ChangedSolution.GetDocument(document.Id)!;
        return (await changed.GetTextAsync(cancellationToken)).ToString();
    }

    private sealed class TestAnalyzerLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath)
        {
        }

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }

    private sealed class DocumentDiagnostics(ImmutableArray<Diagnostic> diagnostics) : FixAllContext.DiagnosticProvider
    {
        public override Task<IEnumerable<Diagnostic>> GetAllDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetDocumentDiagnosticsAsync(Document document, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>(diagnostics);

        public override Task<IEnumerable<Diagnostic>> GetProjectDiagnosticsAsync(Project project, CancellationToken cancellationToken)
            => Task.FromResult<IEnumerable<Diagnostic>>([]);
    }
}
