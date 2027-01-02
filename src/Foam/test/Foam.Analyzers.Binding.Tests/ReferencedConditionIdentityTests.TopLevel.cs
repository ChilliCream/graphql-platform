using Foam.Analyzers.Binding;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedConditionIdentityTests
{
    private const string TopLevelGuarantees = """
        namespace Proofs
        {
            [Step] public sealed partial record Checked([Proves<Shared.May>] int Id)
            {
                private Result<Unit> Execute() => Ok();
            }

            [Step] public sealed partial record Written([Ensures<Shared.May>] int Id)
            {
                private IStep<Unit> Execute() => new Checked(Id);
            }

            [Step] public sealed partial record Answer([Proves<Shared.May>(When = true)] int Id)
            {
                private bool Execute() => Id > 0;
            }

            [Step] public sealed partial record Returned(int Id)
            {
                [return: Proves<Shared.May>]
                private int Execute() => Id;
            }

            [Step] public sealed partial record Forwarded(int Id)
            {
                private IStep<int> Execute() => new Returned(Id);
            }

            [Step] public sealed partial record Named<T>([Proves(nameof(T))] int Id)
            {
                private Result<Unit> Execute() => Ok();
            }

            [Step] public sealed partial record ReturnedNamed<T>(int Id)
            {
                [return: Proves(nameof(T))]
                private int Execute() => Id;
            }
        }
        """;

    [Theory]
    [InlineData("Checked", "compilation")]
    [InlineData("Checked", "reference")]
    [InlineData("Written", "compilation")]
    [InlineData("Written", "reference")]
    [InlineData("Answer", "compilation")]
    [InlineData("Answer", "reference")]
    [InlineData("Returned", "compilation")]
    [InlineData("Returned", "reference")]
    [InlineData("Forwarded", "compilation")]
    [InlineData("Forwarded", "reference")]
    public void Link_Should_RejectTheTopLevelGuarantee_When_TheConditionIsFromADifferentAssembly(
        string step,
        string referenceKind)
    {
        // arrange
        var library = Library(PublicCheckLibrary);
        var producer = Library(TopLevelGuarantees + "\nnamespace Shared { internal sealed class May; }", "Producer");
        var test = Consumer(producer, referenceKind, "", Application(ConsumeTopLevel(step)));
        test.AddReference(Reference(library, referenceKind, ""));

        // act
        var run = test.Run();

        // assert
        AssertNameCollision(run, "Shared.May", "Producer", "Library");
    }

    [Theory]
    [InlineData("Checked", "compilation")]
    [InlineData("Checked", "reference")]
    [InlineData("Written", "compilation")]
    [InlineData("Written", "reference")]
    [InlineData("Answer", "compilation")]
    [InlineData("Answer", "reference")]
    [InlineData("Returned", "compilation")]
    [InlineData("Returned", "reference")]
    [InlineData("Forwarded", "compilation")]
    [InlineData("Forwarded", "reference")]
    public void Link_Should_RejectTheTopLevelGuarantee_When_ItsConditionAssemblyIsMissing(
        string step,
        string referenceKind)
    {
        // arrange
        var dependency = Library("namespace Shared; public sealed class May;", "Conditions");
        var producer = new CompilationTest(
            Imports + TopLevelGuarantees,
            "Producer",
            reference: dependency.EmitReference(),
            withImplementationOutput: true).Run();
        producer.AssertValid();
        var test = Consumer(producer, referenceKind, "", Application(ConsumeTopLevel(step)));
        test.AddReference(Reference(Library(PublicCheckLibrary), referenceKind, ""));

        // act
        var run = test.Run();

        // assert
        AssertRejected(run, "FOAM201");
        var issue = Assert.Single(run.GeneratorDiagnostics, item => item.Id == "FOAM201");
        Assert.StartsWith(
            "Cannot resolve type 'Shared.May'. Add a reference to assembly 'Conditions'.",
            issue.GetMessage());
    }

    [Theory]
    [InlineData("Named", "compilation")]
    [InlineData("Named", "reference")]
    [InlineData("ReturnedNamed", "compilation")]
    [InlineData("ReturnedNamed", "reference")]
    public async Task Link_Should_DistinguishTheNamedGuarantee_When_TheTypeArgumentComesFromAnotherAssembly(
        string step,
        string referenceKind)
    {
        // arrange
        var producer = Library(TopLevelGuarantees + "\nnamespace Shared { internal sealed class May; }", "Producer");
        var library = Library(PublicCheckLibrary);
        var other = Library(
            """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Consumer")]
            namespace Shared { internal sealed class May; }
            """,
            "OtherLibrary");
        var valid = Test("own");
        var invalid = Test("other");

        // act
        var accepted = valid.Run();
        var rejected = invalid.Run();
        var value = await ExecuteAsync(accepted, "App.Probe", producer, library, other);

        // assert
        accepted.AssertValid();
        Assert.Equal(7, value);
        AssertRejected(rejected, "FOAM401");

        CompilationTest Test(string alias)
        {
            var result = step == "ReturnedNamed" ? "id" : "Id";
            var test = new CompilationTest(
                "extern alias own;\nextern alias other;\n"
                    + Imports
                    + Application(
                        $"new Proofs.{step}<{alias}::Shared.May>(Id).Then(id => new own::Shop.Save({result}))"),
                reference: Reference(producer, referenceKind, ""),
                withImplementationOutput: true);
            test.AddReference(Reference(library, referenceKind, "own"));
            test.AddReference(Reference(other, referenceKind, "other"));
            return test;
        }
    }

    [Theory]
    [InlineData("Checked", "compilation")]
    [InlineData("Checked", "reference")]
    [InlineData("Written", "compilation")]
    [InlineData("Written", "reference")]
    [InlineData("Answer", "compilation")]
    [InlineData("Answer", "reference")]
    [InlineData("Returned", "compilation")]
    [InlineData("Returned", "reference")]
    [InlineData("Forwarded", "compilation")]
    [InlineData("Forwarded", "reference")]
    public void ReadFactoryContract_Should_ShareThePositionalContract_When_RepairEnumeratesATopLevelStep(
        string step,
        string referenceKind)
    {
        // arrange
        var producer = Library(TopLevelGuarantees + "\nnamespace Shared { internal sealed class May; }", "Producer");
        var compilation = Consumer(producer, referenceKind, "", Application("Ok(Id)")).Run().Input;
        var imports = ImportedStepContracts.For(compilation);
        var producerAssembly = compilation.SourceModule.ReferencedAssemblySymbols.Single(a => a.Name == "Producer");
        var stepType = producerAssembly.GetTypeByMetadataName($"Proofs.{step}")!;
        var constructor = stepType.InstanceConstructors.Single(c =>
            c.Parameters[0].Type.SpecialType == SpecialType.System_Int32
        );

        // act
        var direct = imports.ReadFactoryContract(constructor);
        var repairs = imports.GetRepairContracts(TestContext.Current.CancellationToken);

        // assert
        var repaired = Assert.Single(repairs.Global, candidate => candidate.Name == step);
        Assert.Equal(direct, repaired);
        var input = Assert.Single(repaired.Inputs);
        var fact = step switch
        {
            "Answer" => Assert.Single(input.AnswerProofs).Fact,
            "Returned" or "Forwarded" => Assert.Single(repaired.Ensures),
            _ => Assert.Single(input.Ensures)
        };
        Assert.Equal("global::Shared.May", fact);
        Assert.Equal(fact, Assert.Single(repaired.PrivateConditions).Fact);
    }

    [Theory]
    [InlineData("compilation")]
    [InlineData("reference")]
    public async Task Link_Should_NotReadConstructorGuarantees_When_TheReferencedStepIsHandwritten(string referenceKind)
    {
        // arrange
        var producer = Library(
            PublicCheckLibrary
                + """

                namespace Shop
                {
                    [StepContract] public sealed record Handwritten([Proves<Shared.May>] int Id) : IStep<Unit>
                    {
                        IPlan<Unit> IStep<Unit>.Plan => throw new System.NotSupportedException();
                    }
                }
                """);
        var test = Consumer(
            producer,
            referenceKind,
            "",
            Application("new Shop.Handwritten(Id).Then(_ => new Shop.Save(Id))"));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM401", Assert.Single(issues).Id);
    }

    private static string ConsumeTopLevel(string step)
        => step switch
        {
            "Answer" => "new Proofs.Answer(Id).Then(yes => yes ? (IStep<int>)new Shop.Save(Id) : Ok(0))",
            "Returned" or "Forwarded" => $"new Proofs.{step}(Id).Then(id => new Shop.Save(id))",
            _ => $"new Proofs.{step}(Id).Then(_ => new Shop.Save(Id))"
        };
}
