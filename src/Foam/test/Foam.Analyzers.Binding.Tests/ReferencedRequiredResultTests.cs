using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedRequiredResultTests
{
    private const string Imports = """
        using Foam;
        using static Foam.Flow;

        """;

    [Theory]
    [InlineData(false, "Items.Load(Id)", "Authorized")]
    [InlineData(true, "Items.Load(Id)", "Authorized")]
    [InlineData(true, "new Items.Load(Id)", "Authorized")]
    [InlineData(true, "new Forward(Id)", "Authorized")]
    [InlineData(false, "Items.LoadPrivate(Id)", "PrivateAuthorization")]
    [InlineData(true, "Items.LoadPrivate(Id)", "PrivateAuthorization")]
    [InlineData(true, "Items.Pass(Items.Load(Id))", "Authorized")]
    [InlineData(true, "Items.Load(Id).Pass()", "Authorized")]
    [InlineData(true, "Items.Replace(Items.Load(Id)).Do(item => Items.Check(item))", "Authorized")]
    [InlineData(true, "Items.Or(Items.Load(Id), new Item(0))", "Authorized")]
    [InlineData(true, "Items.OrNull(Items.Load(Id)).IfNull(() => Error(new Missing()))", "Authorized")]
    public void Link_Should_ReportTheMissingCheck_When_TheReferencedStepRequiresIt(
        bool metadata,
        string body,
        string condition)
    {
        // arrange
        var test = Caller(Reference(Library(), metadata), body);

        // act
        var run = test.Run();

        // assert
        AssertRequiredResult(run, condition);
    }

    [Theory]
    [InlineData("Items.Load(Id).Do(item => Items.Check(item))")]
    [InlineData("new Forward(Id).Do(item => Items.Check(item))")]
    [InlineData("Items.LoadPrivate(Id).Do(item => Items.CheckPrivate(item))")]
    [InlineData("Items.Pass(Items.Load(Id)).Do(item => Items.Check(item))")]
    [InlineData("Items.Load(Id).Pass().Do(item => Items.Check(item))")]
    [InlineData("Items.Or(Items.Load(Id), new Item(0)).Do(item => Items.Check(item))")]
    [InlineData("Items.Or(Items.Load(Id).Do(item => Items.Check(item)), new Item(0))")]
    [InlineData("Items.OrNull(Items.Load(Id)).IfNull(() => Error(new Missing())).Do(item => Items.Check(item))")]
    public void Link_Should_AcceptTheCall_When_TheReferencedCheckEstablishesTheCondition(string body)
    {
        // arrange
        var test = Caller(Reference(Library(), metadata: true), body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("new Manual(Ok(new Item(Id)), Id)")]
    [InlineData("Ok(new Item(Id)).Manual(Id)")]
    public void Link_Should_ReportTheMissingCheck_When_AHandwrittenContractRequiresIt(string body)
    {
        // arrange
        var library = Library(
            """
            [StepContract(RequiresResult = [typeof(Authorized)])]
            public sealed record Manual(IStep<Item> Child, int Id) : IStep<Item>
            {
                IPlan<Item> IStep<Item>.Plan => throw new System.NotSupportedException();
            }

            public static class ManualStepExtensions
            {
                [StepFactory]
                public static Manual Manual(this IStep<Item> child, int id) => new(child, id);
            }
            """);
        var test = Caller(Reference(library, metadata: true), body);

        // act
        var run = test.Run();

        // assert
        AssertRequiredResult(run, "Authorized");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_ReportTheMissingReference_When_TheResultConditionCannotBeResolved(bool metadata)
    {
        // arrange
        var dependency = new CompilationTest("namespace Shared; public sealed class May;", "Conditions").Run();
        var library = new CompilationTest(
            Imports
                + """
                namespace Library;
                public sealed record Item(int Id);
                [Step] public sealed partial record Load(int Id)
                {
                    [return: Requires<Shared.May>]
                    private Item Execute() => new(Id);
                }
                """,
            "Library",
            reference: dependency.EmitReference(),
            withImplementationOutput: true).Run();
        library.AssertValid();
        var test = Caller(Reference(library, metadata), "new Load(Id)");

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(
            "Cannot resolve type 'Shared.May'. Add a reference to assembly 'Conditions'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Fact]
    public void Link_Should_ReportTheMissingCheck_When_TheProofUsesAConditionFromAnotherAssembly()
    {
        // arrange
        var library = Reference(Library(), metadata: true);
        var other = new CompilationTest("namespace Library; public sealed class Authorized;", "Other").Run();
        var test = Caller(library, "Items.Load(Id).Do(item => new Check(item))");
        test.AddReference(other.EmitReference().WithAliases(["other"]));
        test.Add(
            "extern alias other;\n"
                + Imports
                + """
                namespace App;
                [Step] public sealed partial record Check([Proves<other::Library.Authorized>] Library.Item Item)
                {
                    private void Execute() { }
                }
                """,
            "Check.cs");

        // act
        var run = test.Run();

        // assert
        AssertRequiredResult(run, "Authorized");
    }

    [Fact]
    public void Explain_Should_ShowThePrivateResultCheck_When_TheLookupIsFromAReferencedProject()
    {
        // arrange
        var library = Library();
        var test = Caller(
            Reference(library, metadata: true),
            "Items.LoadPrivate(Id).Do(item => Items.CheckPrivate(item))",
            withImplementationOutput: true);
        test.Add(
            """
            using Foam;
            namespace App;

            public static class Probe
            {
                public static string Explain() => Run.Plan.Explain();
            }
            """,
            "Probe.cs");

        // act
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(ReferencedRequiredResultTests), isCollectible: true);
        string text;
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType("App.Probe", throwOnError: true)!;
            text = (string)probe.GetMethod("Explain")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        // assert
        Assert.Equal(
            ["needs a check of PrivateAuthorization on the result", "establishes: PrivateAuthorization on item"],
            text.Split('\n')
                .Select(static line => line.Trim())
                .Where(static line => line.Contains("PrivateAuthorization", StringComparison.Ordinal)));
    }

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var result = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static void AssertRequiredResult(RunResult run, string condition)
    {
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM411", diagnostic.Id);
        Assert.EndsWith("." + condition, diagnostic.Properties["foam.fact"], StringComparison.Ordinal);
    }

    private static CompilationTest Caller(
        MetadataReference reference,
        string body,
        bool withImplementationOutput = false)
        => new(
            Imports
                + $$"""
                using Library;
                namespace App;

                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<Item> Execute() => {{body}};
                }
                """,
            reference: reference,
            withImplementationOutput: withImplementationOutput);

    private static RunResult Library(string extra = "")
    {
        var run = new CompilationTest(
            Imports
                + """
                namespace Library;
                public sealed record Item(int Id);
                public sealed class Authorized;
                public sealed record Missing;
                public sealed class LoadScope;

                public static partial class Items
                {
                    private sealed class PrivateAuthorization;

                    [Step] public sealed partial record Load(int Id)
                    {
                        [return: Requires<Authorized>]
                        private Result<Item> Execute() => Id > 0 ? Ok(new Item(Id)) : Error(new Missing());
                    }

                    [Step] public sealed partial record LoadPrivate(int Id)
                    {
                        [return: Requires<PrivateAuthorization>, Proves<Authorized>]
                        private Item Execute() => new(Id);
                    }

                    [Step] public sealed partial record Check([Proves<Authorized>] Item Item)
                    {
                        private void Execute() { }
                    }

                    [Step] public sealed partial record CheckPrivate([Proves<PrivateAuthorization>] Item Item)
                    {
                        private void Execute() { }
                    }

                    [Step] public sealed partial record Pass(IStep<Item> Child)
                    {
                        private IStep<Item> Execute() => Child;
                    }

                    [Step] public sealed partial record Replace(IStep<Item> Child)
                    {
                        private IStep<Item> Execute() => Child.Map(item => new Item(item.Id));
                    }

                    [Step] public sealed partial record Or(IStep<Item> Child, Item Fallback)
                    {
                        private IStep<Item> Execute() => Provide(Child, new LoadScope()).OrElse(_ => Ok(Fallback));
                    }

                    [Step] public sealed partial record OrNull<T>(IStep<T> Child) where T : class
                    {
                        private IStep<T?> Execute() => Child.Map(item => (T?)item).OrElse(_ => Ok<T?>(null));
                    }
                }

                [Step] public sealed partial record Forward(int Id)
                {
                    [return: Requires<Authorized>]
                    private IStep<Item> Execute() => Items.Load(Id);
                }

                """
                + extra,
            "Library",
            withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }

    private static MetadataReference Reference(RunResult library, bool metadata)
        => metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference();
}
