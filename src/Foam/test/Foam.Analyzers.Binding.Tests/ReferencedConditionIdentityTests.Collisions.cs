namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedConditionIdentityTests
{
    private const string PublicCheckLibrary = """
        namespace Shared { public sealed class May; }
        namespace Shop
        {
            [Step] public sealed partial record Check([Proves<Shared.May>] int Id)
            {
                private Result<Unit> Execute() => Ok();
            }
            [Step] public sealed partial record Save([Requires<Shared.May>] int Id)
            {
                private int Execute() => Id;
            }
        }
        """;

    private const string LocalChecks = """

        [Step] public sealed partial record Check([Proves<Shared.May>] int Id)
        {
            private Result<Unit> Execute() => Ok();
        }
        [Step] public sealed partial record Save([Requires<Shared.May>] int Id)
        {
            private int Execute() => Id;
        }
        """;

    private const string ScopeLibrary = """
        namespace Shared { internal sealed class Transaction; }
        namespace Shop
        {
            [Step] public sealed partial record Scope<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Provide(Next, new Shared.Transaction());
            }
            [Step, Requires<Shared.Transaction>] public sealed partial record Save(int Id)
            {
                private int Execute(StepContext context)
                {
                    _ = context.GetScoped<Shared.Transaction>();
                    return Id;
                }
            }
            [Step] public sealed partial record Read(int Id)
            {
                private int Execute() => Id;
            }
        }
        """;

    [Theory]
    [InlineData("compilation")]
    [InlineData("reference")]
    [InlineData("image")]
    public async Task Link_Should_RunTheCheckedStep_When_AnUnusedLibraryOnlyHasAnInaccessibleCondition(
        string referenceKind)
    {
        // arrange
        var library = Library(PublicCheckLibrary);
        var unused = Library("namespace Shared; internal sealed class May;", "OtherLibrary");
        var test = Consumer(library, referenceKind, "", Application("new Shop.Check(Id).Then(_ => new Shop.Save(Id))"));
        test.AddReference(Reference(unused, referenceKind, ""));

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, "App.Probe", library, unused);

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("compilation", false)]
    [InlineData("reference", false)]
    [InlineData("image", false)]
    [InlineData("reference", true)]
    public async Task Link_Should_RunTheLocalCheck_When_OnlyOneReferencedConditionIsVisible(
        string referenceKind,
        bool callOtherLibrary)
    {
        // arrange
        var library = Library("namespace Shared; public sealed class May;");
        var other = Library(
            """
            namespace Shared { internal sealed class May; }
            namespace OtherShop
            {
                [Step] public sealed partial record Read(int Id) { private int Execute() => Id; }
            }
            """,
            "OtherLibrary");
        var body = "new Check(Id).Then(_ => new Save(Id))";
        var source = Application(callOtherLibrary ? body + ".Then(n => new OtherShop.Read(n))" : body) + LocalChecks;
        var test = Consumer(library, referenceKind, "", source);
        test.AddReference(Reference(other, referenceKind, ""));

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, "App.Probe", library, other);

        // assert
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("public", false)]
    [InlineData("internal", true)]
    public void Link_Should_NameBothAssemblies_When_AnUnusedLibraryHasAVisibleSameNamedCondition(
        string accessibility,
        bool friend)
    {
        // arrange
        var library = Library(PublicCheckLibrary);
        var attribute = friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]\n" : "";
        var unused = Library(attribute + $"namespace Shared; {accessibility} sealed class May;", "OtherLibrary");
        var test = Consumer(library, "reference", "", Application("new Shop.Check(Id).Then(_ => new Shop.Save(Id))"));
        test.AddReference(Reference(unused, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.May", "Library", "OtherLibrary");
    }

    [Fact]
    public void Link_Should_NameBothAssemblies_When_TheLocalCheckUsesAnAmbiguousCondition()
    {
        // arrange
        var library = Library("namespace Shared; public sealed class May;");
        var other = Library("namespace Shared; public sealed class May;", "OtherLibrary");
        var source =
            Application("new Check(Id).Then(_ => new Save(Id))")
            + LocalChecks.Replace("Shared.May", "remote::Shared.May", StringComparison.Ordinal);
        var test = Consumer(library, "reference", "remote,global", source);
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.May", "Library", "OtherLibrary");
    }

    [Theory]
    [InlineData("new Shop.Check(Id).Then(_ => new OtherShop.Save(Id))")]
    [InlineData("new OtherShop.Check(Id).Then(_ => new Shop.Save(Id))")]
    public void Link_Should_RejectAProofAcrossAssemblies_When_OneConditionIsHidden(string body)
    {
        // arrange
        var library = Library(PublicCheckLibrary);
        var other = Library(
            PublicCheckLibrary
                .Replace("public sealed class May", "internal sealed class May", StringComparison.Ordinal)
                .Replace("namespace Shop", "namespace OtherShop", StringComparison.Ordinal),
            "OtherLibrary");
        var test = Consumer(library, "reference", "", Application(body));
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.May", "OtherLibrary", "Library");
    }

    [Theory]
    [InlineData("compilation")]
    [InlineData("reference")]
    [InlineData("image")]
    public async Task Link_Should_RunTheWrapper_When_TheChildDoesNotNeedTheAmbiguousScope(string referenceKind)
    {
        // arrange
        var library = Library(ScopeLibrary);
        var other = Library("namespace Shared; internal sealed class Transaction;", "OtherLibrary");
        var test = Consumer(library, referenceKind, "", Application("new Shop.Scope<int>(new Shop.Read(Id))"));
        test.AddReference(Reference(other, referenceKind, ""));

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, "App.Probe", library, other);

        // assert
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task Link_Should_RunTheGuardedChild_When_OnlyItsScopeIsVisible()
    {
        // arrange
        var library = Library(
            ScopeLibrary.Replace("internal sealed class", "public sealed class", StringComparison.Ordinal));
        var other = Library("namespace Shared; internal sealed class Transaction;", "OtherLibrary");
        var test = Consumer(library, "reference", "", Application("new Shop.Scope<int>(new Shop.Save(Id))"));
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, "App.Probe", library, other);

        // assert
        Assert.Equal(7, value);
    }

    [Fact]
    public void Link_Should_RejectTheChild_When_ItRequiresTheAmbiguousScope()
    {
        // arrange
        var library = Library(ScopeLibrary);
        var other = Library("namespace Shared; internal sealed class Transaction;", "OtherLibrary");
        var test = Consumer(library, "reference", "", Application("new Shop.Scope<int>(new Shop.Save(Id))"));
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.Transaction", "Library", "OtherLibrary");
    }

    [Fact]
    public void Link_Should_RejectTheWrapper_When_TheApplicationDeclaresTheSameScopeName()
    {
        // arrange
        var library = Library(ScopeLibrary);
        var source =
            Application("new Shop.Scope<int>(new Shop.Read(Id))")
                .Replace("namespace App;", "namespace App {", StringComparison.Ordinal)
            + "}\nnamespace Shared { internal sealed class Transaction; }";
        var test = Consumer(library, "reference", "", source);

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.Transaction", "Library", "Consumer");
    }

    [Fact]
    public void Link_Should_NameBothAssemblies_When_AnExplicitlyProvidedScopeIsAmbiguous()
    {
        // arrange
        const string scope = "namespace Shared; public sealed class Transaction;";
        var library = Library(scope);
        var other = Library(scope, "OtherLibrary");
        var source = Application("Provide(Ok(Id), new remote::Shared.Transaction())");
        var test = Consumer(library, "reference", "remote,global", source);
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.Transaction", "Library", "OtherLibrary");
    }

    [Theory]
    [InlineData("namespace Shared; public class Access { internal sealed class May; }", false)]
    [InlineData("namespace Shared.Access; internal sealed class May; public sealed class Other;", true)]
    public void Link_Should_ReportFoam201_When_AConditionContainerIsAmbiguous(string otherSource, bool isNamespace)
    {
        // arrange
        var library = Library(NestedCheckLibrary());
        var other = Library(otherSource, "OtherLibrary");
        var test = Consumer(library, "reference", "", Application("new Shop.Check(Id).Then(_ => new Shop.Save(Id))"));
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
        if (isNamespace)
        {
            const string message =
                "Type 'Shared.Access' in 'Library' has the same name as a namespace in 'OtherLibrary'. "
                + "Rename the type or the namespace. See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.";
            Assert.Contains(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201" && issue.GetMessage() == message);
        }
        else
        {
            AssertNameCollision(run, "Shared.Access", "Library", "OtherLibrary");
        }
    }

    [Fact]
    public async Task Link_Should_RunTheCheckedStep_When_TheOtherConditionHasAnInternalContainer()
    {
        // arrange
        var library = Library(NestedCheckLibrary());
        var other = Library("namespace Shared; internal class Access { public sealed class May; }", "OtherLibrary");
        var test = Consumer(library, "reference", "", Application("new Shop.Check(Id).Then(_ => new Shop.Save(Id))"));
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run, "App.Probe", library, other);

        // assert
        Assert.Equal(7, value);
    }

    [Fact]
    public void Link_Should_RejectTheForwardingWrapper_When_ItsChildWouldLoseTheAmbiguousScope()
    {
        // arrange
        var library = Library(
            ScopeLibrary.Replace("internal sealed class", "public sealed class", StringComparison.Ordinal));
        var other = Library("namespace Shared; public sealed class Transaction;", "OtherLibrary");
        var test = Consumer(
            library,
            "reference",
            "",
            """
            namespace Forwarding;

            [Step]
            public sealed partial record Forward<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => new Shop.Scope<T>(Next);
            }
            """);
        test.AddReference(Reference(other, "reference", ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.Transaction", "Library", "OtherLibrary");
    }

    private static string NestedCheckLibrary()
        => PublicCheckLibrary
            .Replace(
                "public sealed class May;",
                "public class Access { public sealed class May; }",
                StringComparison.Ordinal)
            .Replace("Shared.May", "Shared.Access.May", StringComparison.Ordinal);

    private static void AssertNameCollision(RunResult run, string type, string firstAssembly, string secondAssembly)
    {
        AssertRejected(run, "FOAM201");
        Assert.DoesNotContain(run.GeneratorDiagnostics, static issue => issue.Id == "FOAM222");
        var message =
            $"Type '{type}' is defined in both '{firstAssembly}' and '{secondAssembly}'. "
            + "Give the types different names. See https://chillicream.com/docs/foam/diagnostics/foam201 "
            + "or docs/diagnostics/foam201.md in the Foam package.";
        Assert.Contains(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201" && issue.GetMessage() == message);
    }
}
