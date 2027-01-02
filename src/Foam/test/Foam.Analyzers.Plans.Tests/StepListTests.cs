using CookieCrumble;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

public sealed class StepListTests
{
    private const string ListName = "Foam.StepList";
    private const string ValidatingHost = """
        using Foam;
        using Microsoft.Extensions.DependencyInjection;
        public static class Host
        {
            public static void Configure(IServiceCollection services) => services.AddFoam().ValidateOnStart();
        }
        """;

    [Fact]
    public async Task Emit_Should_ListStepsWithServicesAndPlans_When_AnAssemblyHasSteps()
    {
        // arrange
        var library = Create(
            """
            using Foam;
            namespace Shop.Remote;
            public sealed class Feed;
            public static partial class S
            {
                [Step] public sealed partial record ReadFeed { private int Execute(Feed feed) => 1; }
            }
            """,
            "Shop.Remote");
        var reference = library.Run().EmitReference();
        var test = Create(
            """
            using Foam;
            using static Foam.Flow;
            using Shop.Remote;
            using static Shop.Domain.SExtensions;
            namespace Shop.Domain;
            public sealed class Catalog;
            public sealed class Clock;
            public interface IStore<T>;
            [Step] public sealed partial record GetProduct
            {
                private int Execute(Catalog catalog, Clock clock) => 1;
            }
            public static partial class S
            {
                [Step] public sealed partial record AddOne(int Value) { private int Execute() => Value + 1; }
            }
            [Step] internal sealed partial record ReadClock { private int Execute(Clock clock) => 1; }
            public static partial class S
            {
                [Step] public sealed partial record ReadStore<T> { private int Execute(IStore<T> store) => 1; }
            }
            [Step] public sealed partial record CountCatalog
            {
                private IStep<int> Execute() => ReadStore<Catalog>();
            }
            [Step] public sealed partial record AddTwo { private IStep<int> Execute() => AddOne(1); }
            [Step] public sealed partial record ImportFeed
            {
                private IStep<int> Execute() => Shop.Remote.S.ReadFeed();
            }
            """,
            "Shop.Domain",
            reference);
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal("Microsoft.Extensions.DependencyInjection.FoamApplicationExtensions", BoundExtensions(run));
        await new Snapshot()
            .Add(run.GetSource(ListName), "Foam.StepList.g.cs", MarkdownLanguages.CSharp)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Emit_Should_ListTheCallingPlan_When_AGroupedLeafBecomesPrivate()
    {
        // arrange
        const string source = """
            using Foam;
            namespace Shop;
            public sealed class Catalog;
            public static partial class Products
            {
                [Step] internal sealed partial record Load
                {
                    private int Execute(Catalog catalog) => 1;
                }
                [Step] public sealed partial record Read
                {
                    private IStep<int> Execute() => new Load();
                }
            }
            """;
        var test = Create(source);
        var before = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace("internal", "private", StringComparison.Ordinal));
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        Assert.Contains("check.Add(typeof(global::Shop.Products.Load)", before.GetSource(ListName));
        Assert.Equal(
            ["check.Add(global::Shop.Products.Read.Plan.Root);"],
            after
                .GetSource(ListName)
                .Split('\n')
                .Select(static line => line.Trim())
                .Where(static line => line.StartsWith("check.Add(", StringComparison.Ordinal)));
        Assert.Equal(test.RunFresh().GetSource(ListName), after.GetSource(ListName));
    }

    [Fact]
    public void Emit_Should_SupplyAnEmptyList_When_AnAssemblyHasNoSteps()
    {
        // arrange
        var test = Create("");
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = run.GetSource(ListName);
        Assert.Contains("private static void AddSteps(global::Foam.ServiceCheck check)", source);
        Assert.DoesNotContain("StepListAttribute", source);
        Assert.DoesNotContain("Foam.Generated", source);
        Assert.Equal("Microsoft.Extensions.DependencyInjection.FoamApplicationExtensions", BoundExtensions(run));
    }

    [Fact]
    public void Emit_Should_ProduceNoFile_When_TheServiceCollectionIsNotReferenced()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            public sealed class Catalog;
            [Step] public sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
            """,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == ListName + ".g.cs");
    }

    [Fact]
    public void Emit_Should_CompileWithoutWarnings_When_AReferencedAssemblyWithAListSharesItsInternals()
    {
        // arrange
        var library = Create(
            """
            using Foam;
            using System.Runtime.CompilerServices;
            [assembly: InternalsVisibleTo("Consumer")]
            namespace Library;
            internal sealed class Catalog;
            [Step] internal sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
            """,
            "Library");
        var reference = library.Run().EmitReference();
        var test = Create(
            """
            using Foam;
            public sealed class Clock;
            [Step] public sealed partial record ReadClock { private int Execute(Clock clock) => 1; }
            """,
            reference: reference);
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal("Microsoft.Extensions.DependencyInjection.FoamApplicationExtensions", BoundExtensions(run));
    }

    [Fact]
    public void Emit_Should_NotDeclareTheEmbeddedAttribute_When_TheProjectDeclaresIt()
    {
        // arrange
        var test = Create(
            """
            namespace Microsoft.CodeAnalysis
            {
                internal sealed class EmbeddedAttribute : System.Attribute;
            }
            """);
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain("class EmbeddedAttribute", run.GetSource(ListName));
        Assert.Equal("Microsoft.Extensions.DependencyInjection.FoamApplicationExtensions", BoundExtensions(run));
    }

    [Theory]
    [InlineData("Shop.Domain", "Shop_DomainSteps")]
    [InlineData("Shop_Domain", "Shop__DomainSteps")]
    [InlineData("shop-web", "shop___002DwebSteps")]
    [InlineData("shop002Dweb", "shop002DwebSteps")]
    [InlineData("Shop._Web", "Shop___002E__WebSteps")]
    [InlineData("Shop_.Web", "Shop_____002EWebSteps")]
    [InlineData("1Shop", "_1ShopSteps")]
    public void Emit_Should_NameTheClassAfterTheAssembly_When_TheNameIsNotAnIdentifier(string assembly, string type)
    {
        // arrange
        var test = Create(
            """
            using Foam;
            public sealed class Catalog;
            [Step] public sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
            """,
            assembly);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains($"public static class {type}\n", run.GetSource(ListName));
    }

    [Fact]
    public void Emit_Should_CallTheListsOfTheReferencedProjectsInNameOrder_When_TheyAreNamed()
    {
        // arrange
        var test = Create(
            """
            using Foam;
            public sealed class Clock;
            [Step] public sealed partial record ReadClock { private int Execute(Clock clock) => 1; }
            """,
            reference: EmitLibrary("Shop.Zeta"),
            projectReferences: "Shop.Zeta|Shop.Alpha");
        test.AddReference(EmitLibrary("Shop.Alpha"));
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains(
            """
            private static void AddSteps(global::Foam.ServiceCheck check)
                    {
                        global::Foam.Generated.ConsumerSteps.AddTo(check);
                        global::Foam.Generated.Shop_AlphaSteps.AddTo(check);
                        global::Foam.Generated.Shop_ZetaSteps.AddTo(check);
                    }
            """,
            run.GetSource(ListName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Shop.Empty|Shop.Missing")]
    public void Emit_Should_CallNoReferencedList_When_NoNamedProjectHasOne(string? projectReferences)
    {
        // arrange
        var empty = Create("", "Shop.Empty").Run().EmitReference();
        var test = Create("", reference: EmitLibrary("Shop.Domain"), projectReferences: projectReferences);
        test.AddReference(empty);
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = run.GetSource(ListName);
        Assert.DoesNotContain("AddTo(check)", source);
        Assert.Equal("Microsoft.Extensions.DependencyInjection.FoamApplicationExtensions", BoundExtensions(run));
    }

    [Fact]
    public void Emit_Should_CallOnlyTheNamedList_When_AnotherReferenceHasOne()
    {
        // arrange
        var test = Create("", reference: EmitLibrary("Shop.Package"), projectReferences: "Shop.Domain");
        test.AddReference(EmitLibrary("Shop.Domain"));
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = run.GetSource(ListName);
        Assert.Contains(
            "private static void AddSteps(global::Foam.ServiceCheck check) "
                + "=> global::Foam.Generated.Shop_DomainSteps.AddTo(check);",
            source);
        Assert.DoesNotContain("Shop_PackageSteps", source);
    }

    [Fact]
    public void Emit_Should_NameTheListWithItsAlias_When_AProjectReferenceHasOnlyAnExternAlias()
    {
        // arrange
        var test = Create(
            "",
            reference: EmitLibrary("Shop.Domain").WithAliases(["shop"]),
            projectReferences: "Shop.Domain");
        test.Add(ValidatingHost, "Host.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var source = run.GetSource(ListName);
        Assert.Contains("extern alias shop;", source);
        Assert.Contains("=> shop::Foam.Generated.Shop_DomainSteps.AddTo(check);", source);
    }

    [Fact]
    public void StepList_Should_BeCached_When_AnUnrelatedFileChangesInAProjectWithReferences()
    {
        // arrange
        var test = Create("", reference: EmitLibrary("Shop.Domain"), projectReferences: "Shop.Domain");
        test.Add(ValidatingHost, "Host.cs");
        test.Add("public static class Unrelated { public static int Value => 1; }", "Unrelated.cs");
        test.Run().AssertValid();
        test.Replace("Unrelated.cs", "public static class Unrelated { public static int Value => 2; }");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, run.Count(ListName, IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void StepList_Should_BeCached_When_ABodyIsEdited()
    {
        // arrange
        const string source = """
            using Foam;
            public sealed class Catalog;
            [Step] public sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
            [Step] public sealed partial record AddOne { private int Execute() => 1; }
            """;
        var test = Create(source);
        test.Run().AssertValid();
        test.Replace(
            "Steps.cs",
            source.Replace("AddOne { private int Execute() => 1", "AddOne { private int Execute() => 2"));

        // act
        var run = test.Run();

        // assert
        Assert.Equal(1, run.Count(ListName, IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void StepList_Should_BeCached_When_AnEditChangesARecordButNoEntry()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            public sealed class Catalog;
            public sealed record Missing;
            public sealed record Gone;
            [Step] public sealed partial record GetProduct
            {
                private Result<int> Execute(Catalog catalog) => Error(new Missing());
            }
            [Step] public sealed partial record AddOne { private IStep<int> Execute() => new GetProduct(); }
            """;
        var test = Create(source);
        test.Run().AssertValid();
        test.Replace("Steps.cs", source.Replace("Error(new Missing())", "Error(new Gone())"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.Leaf.Sources", IncrementalStepRunReason.Modified));
        Assert.Equal(1, run.Count(ListName, IncrementalStepRunReason.Cached));
    }

    [Theory]
    [InlineData("private int Execute(Catalog", "\nprivate int Execute(Catalog")]
    [InlineData("GetProduct", "ReadProduct")]
    [InlineData("=> new GetProduct();", "=> new ReadStore<int>();")]
    public void StepList_Should_BeModified_When_AnEntryChanges(string before, string after)
    {
        // arrange
        const string source = """
            using Foam;
            public sealed class Catalog;
            [Step] public sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
            [Step] public sealed partial record ReadStore<T> { private int Execute() => 1; }
            [Step] public sealed partial record AddOne { private IStep<int> Execute() => new GetProduct(); }
            """;
        var test = Create(source);
        test.Run().AssertValid();
        test.Replace("Steps.cs", source.Replace(before, after));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count(ListName, IncrementalStepRunReason.Modified));
    }

    [Fact]
    public void StepList_Should_BeModified_When_ALeafGetsItsFirstService()
    {
        // arrange
        const string source = """
            using Foam;
            public sealed class Catalog;
            [Step] public sealed partial record GetProduct { private int Execute() => 1; }
            """;
        var test = Create(source);
        test.Run().AssertValid();
        test.Replace("Steps.cs", source.Replace("Execute()", "Execute(Catalog catalog)"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count(ListName, IncrementalStepRunReason.Modified));
        Assert.Contains("global::GetProduct.__FoamServiceContract.Types", run.GetSource(ListName));
    }

    private static CompilationTest Create(
        string source,
        string name = "Consumer",
        MetadataReference? reference = null,
        string? projectReferences = null)
    {
        var test = new CompilationTest(
            source,
            name,
            reference,
            withImplementationOutput: true,
            projectReferences: projectReferences);
        test.AddReference(MetadataReference.CreateFromFile(typeof(IServiceCollection).Assembly.Location));
        return test;
    }

    // A library with one step that needs a service, so that it has a list.
    private static MetadataReference EmitLibrary(string name)
        => Create(
                $$"""
                using Foam;
                namespace {{name}};
                public sealed class Catalog;
                [Step] public sealed partial record GetProduct { private int Execute(Catalog catalog) => 1; }
                """,
                name)
            .Run()
            .EmitReference();

    private static string BoundExtensions(RunResult run)
    {
        var token = TestContext.Current.CancellationToken;
        var tree = run.Output.SyntaxTrees.Single(tree => tree.FilePath == "Host.cs");
        var call = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(node => node.Expression.ToString().EndsWith("ValidateOnStart", StringComparison.Ordinal));
        var method = (IMethodSymbol)run.Output.GetSemanticModel(tree).GetSymbolInfo(call, token).Symbol!;
        return method.ContainingType.ToDisplayString();
    }
}
