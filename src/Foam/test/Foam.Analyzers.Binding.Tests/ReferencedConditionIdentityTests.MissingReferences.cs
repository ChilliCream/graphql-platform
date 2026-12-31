using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedConditionIdentityTests
{
    private const string DependentSteps = """
        namespace Dependent;

        [Step] public sealed partial record Check([Proves<Shared.May>] int Id)
        {
            private Result<Unit> Execute() => Ok();
        }

        [Step] public sealed partial record Get(int Id)
        {
            [return: Proves<Shared.May>]
            private int Execute() => Id;
        }

        [Step, Requires<Shared.May>] public sealed partial record Save(int Id)
        {
            private int Execute() => Id;
        }

        [Step] public sealed partial record Scope<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Provide(Next, new Shared.May());
        }

        [Step] public sealed partial record Read(int Id)
        {
            private int Execute() => Id;
        }
        """;

    [Theory]
    [InlineData("compilation", "new Dependent.Check(Id).Then(_ => new Shop.Save(Id))")]
    [InlineData("reference", "new Dependent.Check(Id).Then(_ => new Shop.Save(Id))")]
    [InlineData("image", "new Dependent.Get(Id).Then(id => new Shop.Save(id))")]
    [InlineData("reference", "Provide(new Dependent.Save(Id), new Shared.May())")]
    [InlineData("reference", "new Dependent.Scope<int>(new Dependent.Read(Id))")]
    public void Link_Should_NameTheMissingReference_When_TheCalledStepUsesItsCondition(
        string referenceKind,
        string body)
    {
        // arrange
        var library = Library(PublicCheckLibrary);
        var dependency = Library("namespace Shared; public sealed class May;", "Conditions");
        var dependent = CompileDependentSteps(dependency);
        var test = Consumer(dependent, referenceKind, "", Application(body));
        test.AddReference(Reference(library, referenceKind, ""));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
        Assert.Equal("Conditions", ReadUnresolvedProofType(run).ContainingAssembly?.Name);
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
        Assert.Equal(
            "Cannot resolve type 'Shared.May'. Add a reference to assembly 'Conditions'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Fact]
    public async Task Link_Should_RunAnUnrelatedCall_When_AnotherStepNeedsAMissingReference()
    {
        // arrange
        var dependency = Library("namespace Shared; public sealed class May;", "Conditions");
        var dependent = CompileDependentSteps(dependency);
        var test = Consumer(dependent, "reference", "", Application("new Dependent.Read(Id)"));

        // act
        var run = test.Run();
        var value = await ExecuteAsync(run, "App.Probe", dependency, dependent);

        // assert
        run.AssertValid();
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData("[Requires<Unknown>] int Id", "")]
    [InlineData("[Proves<Unknown>] int Id", "")]
    [InlineData("int Id", "[Requires<Unknown>]")]
    public void Link_Should_LeaveTheErrorToCSharp_When_AnAuthoredConditionHasATypo(string input, string groupAttribute)
    {
        // arrange
        var test = new CompilationTest(
            Imports
                + $$"""
                {{groupAttribute}}
                public static partial class Shop
                {
                    [Step] public sealed partial record Read({{input}})
                    {
                        private Result<Unit> Execute() => Ok();
                    }
                }
                """);

        // act
        var run = test.Run();

        // assert
        var diagnostics = run
            .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(issue => issue.Id)
            .Distinct();
        Assert.Equal(["CS0246"], diagnostics);
    }

    [Fact]
    public void Link_Should_RejectTheImportedContract_When_TheReferencedAssemblyNoLongerDeclaresItsCondition()
    {
        // arrange
        var dependency = Library("namespace Shared; public sealed class May;", "Conditions");
        var dependent = CompileDependentSteps(dependency);
        var replacement = Library("namespace Shared; public sealed class Other;", "Conditions");
        var test = Consumer(dependent, "image", "", Application("new Dependent.Check(Id).Then(_ => Ok(Id))"));
        test.AddReference(replacement.EmitReference());

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
        Assert.Equal("Conditions", ReadUnresolvedProofType(run).ContainingAssembly?.Name);
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
        Assert.Equal(
            "Cannot resolve type 'Shared.May' used by a step in assembly 'Dependent'. "
                + "Reference the assembly that defines the type. See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Named", "compilation")]
    [InlineData("Named", "reference")]
    [InlineData("ReturnedNamed", "compilation")]
    [InlineData("ReturnedNamed", "reference")]
    public void Link_Should_LeaveTheErrorToCSharp_When_AnImportedProofTypeArgumentHasATypo(
        string step,
        string referenceKind)
    {
        // arrange
        var library = Library(TopLevelGuarantees + "\nnamespace Shared { internal sealed class May; }");
        var test = Consumer(
            library,
            referenceKind,
            "",
            Application($"new Proofs.{step}<Proofs.Typo>(Id).Then(_ => Ok(Id))"));

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var errors = run
            .GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(issue => issue.Severity == DiagnosticSeverity.Error)
            .Select(issue => issue.Id)
            .Distinct();
        Assert.Equal(["CS0234"], errors);
    }

    [Theory]
    [InlineData("Shared.May<T>", "Shared.May<T>")]
    [InlineData("System.Collections.Generic.KeyValuePair<T, Shared.Missing>", "Shared.Missing")]
    public void Link_Should_NameTheMissingReference_When_TheFactoryDeclaresAnOpenGuarantee(
        string condition,
        string missingType)
    {
        // arrange
        var dependency = Library(
            "namespace Shared; public sealed class May<T>; public sealed class Missing;",
            "Conditions");
        var producer = new CompilationTest(
            Imports
                + $$"""
                namespace Dependent;

                [StepContract([], EnsuresTypeParameters = ["TCondition"])]
                public sealed record Check<TCondition>(int Id) : IStep<int>
                {
                    IPlan<int> IStep<int>.Plan => throw new System.NotSupportedException();
                }

                public static class CheckStepExtensions
                {
                    [StepFactory]
                    public static Check<{{condition}}> Check<T>(this IStep<T> step, int id) => new(id);
                }
                """,
            "Dependent",
            reference: dependency.EmitReference(),
            withImplementationOutput: true).Run();
        producer.AssertValid();
        var test = Consumer(
            producer,
            "reference",
            "",
            "using Dependent;\n" + Application("Ok(Id).Check<int>(Id).Then(id => Ok(id))"));

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        AssertRejected(run, "FOAM201");
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
        Assert.Equal(
            $"Cannot resolve type '{missingType}'. Add a reference to assembly 'Conditions'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam201 "
                + "or docs/diagnostics/foam201.md in the Foam package.",
            diagnostic.GetMessage());
    }

    private static IErrorTypeSymbol ReadUnresolvedProofType(RunResult run)
    {
        var check = run.Input.GetTypeByMetadataName("Dependent.Check")!;
        var constructor = check.InstanceConstructors.Single(item =>
            item.Parameters is [{ Type.SpecialType: SpecialType.System_Int32 }]
        );
        var proof = constructor
            .Parameters[0]
            .GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == "ProvesAttribute");
        return Assert.IsType<IErrorTypeSymbol>(proof.AttributeClass!.TypeArguments[0], exactMatch: false);
    }

    private static RunResult CompileDependentSteps(RunResult dependency)
    {
        var test = new CompilationTest(
            Imports + DependentSteps,
            "Dependent",
            reference: dependency.EmitReference(),
            withImplementationOutput: true);
        var run = test.Run();
        run.AssertValid();
        return run;
    }
}
