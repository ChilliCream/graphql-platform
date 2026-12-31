using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Checks what callers can rely on when a leaf declares <c>Proves</c>, and what a named type parameter stands for.
/// Each case runs with the steps in the same project and in a referenced one.
/// </summary>
public sealed class ProvesTests
{
    private const string CheckModel = """
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;

        namespace Checks;

        public sealed record Item(int Id);
        public sealed record Denied(int Id);
        public interface IPermissionProof { static abstract string Permission { get; } }
        public sealed class Readable : IPermissionProof { public static string Permission => "read"; }
        public sealed class Writable : IPermissionProof { public static string Permission => "write"; }

        """;

    private const string CheckRecords = """
        [Step] public readonly partial record struct Load(int Id) { private Item Execute() => new(Id); }
        [Step] public readonly partial record struct Read([Requires<Readable>] Item Item)
        {
            private string Execute() => $"read {Item.Id}";
        }
        [Step] public readonly partial record struct ReadKnown([Requires<Item>] Item Item)
        {
            private string Execute() => $"known {Item.Id}";
        }
        [Step] public readonly partial record struct ReadList([Requires<List<string>>] Item Item)
        {
            private string Execute() => "list";
        }
        [Step] public sealed partial record CanRead([Ensures<Readable>] Item Item)
        {
            private static bool IsReadable([Proves<Readable>] Item item) => item.Id == 1;

            private IStep<Unit> Execute() => IsReadable(Item) ? Ok() : Error(new Denied(Item.Id));
        }
        [Step] public readonly partial record struct CreateReadable(int Id)
        {
            [return: Proves<Readable>] private Item Execute() => new(Id);
        }
        [Step] public readonly partial record struct Create<TProof>(int Id)
        {
            [return: Proves(nameof(TProof))] private Item Execute() => new(Id);
        }
        [Step] public readonly partial record struct Mark<TProof>([Proves(nameof(TProof))] Item Item)
        {
            private void Execute() { }
        }
        [Step] public readonly partial record struct Known<T>([Proves(nameof(T))] T Value)
        {
            private void Execute() { }
        }
        [Step] public readonly partial record struct Use<TProof>([Requires(nameof(TProof))] Item Item)
            where TProof : IPermissionProof
        {
            private string Execute() => $"{TProof.Permission} {Item.Id}";
        }
        [Step] public sealed partial record Guard<T, TProof>(IStep<T> Next, [Requires(nameof(TProof))] Item Item)
        {
            private IStep<T> Execute() => Next;
        }
        """;

    private const string Checks = CheckModel + "\npublic static partial class S {\n" + CheckRecords + "\n}";
    private const string LegacyChecks = CheckModel + "\n" + CheckRecords;

    // The factories of these two steps lose the precondition.
    private const string MisspelledPrecondition = """
        public static partial class S
        {
            [Step] public readonly partial record struct Give<P>([Requires("TProf")] Item Item)
            {
                private string Execute() => "written";
            }
        }
        """;
    private const string OpenPrecondition = """
        public static partial class S
        {
            [Step] public sealed partial record Give<T, P>(IStep<T> Next, Item Item)
            {
                private IStep<T> Execute() => Guard<T, P>(Next, Item);
            }
        }
        """;

    [Theory]
    [InlineData("from i in Load(Id) where CanRead(i) from r in Read(i) select r")]
    [InlineData("Load(Id).Do(i => CanRead(i)).Then(i => Read(i))")]
    [InlineData("CreateReadable(Id).Then(i => Read(i))")]
    [InlineData("Create<Readable>(Id).Then(i => Read(i))")]
    [InlineData("Create<R>(Id).Then(i => Read(i))")]
    [InlineData("new S.Create<Readable>(Id).Then(i => Read(i))")]
    [InlineData("from i in Load(Id) where Mark<Readable>(i) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) where new S.Mark<Readable>(i) from r in Read(i) select r")]
    [InlineData("Load(Id).Do(CanRead).Then(i => Read(i))")]
    [InlineData("Create<Writable>(Id).Then(i => Use<Writable>(i))")]
    [InlineData("from i in Load(Id) where CanRead(i) from r in Use<Readable>(i) select r")]
    [InlineData("from i in Load(Id) where Known<Item>(i) from r in ReadKnown(i) select r")]
    [InlineData("from i in Load(Id) where Known<Item?>(i) from r in ReadKnown(i) select r")]
    [InlineData("Create<List<string>>(Id).Then(i => ReadList(i))")]
    [InlineData("Create<List<string?>>(Id).Then(i => ReadList(i))")]
    [InlineData("Create<Readable>(Id).Then(i => Guard<string, Readable>(Read(i), i))")]
    [InlineData("Create<Readable>(Id).Then(i => Read(i).Guard<string, Readable>(i))")]
    public void Link_Should_AcceptTheCall_When_AStepEstablishesTheCondition(string plan)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(Caller(plan), fromReference);

            // assert
            result.AssertValid();
        }
    }

    [Theory]
    // Nothing checks the item.
    [InlineData("Load(Id).Then(i => Read(i))")]
    [InlineData("Load(Id).Then(i => Use<Readable>(i))")]
    // The leaf proves another condition.
    [InlineData("Create<Writable>(Id).Then(i => Read(i))")]
    [InlineData("new S.Create<Writable>(Id).Then(i => Read(i))")]
    [InlineData("from i in Load(Id) where Mark<Writable>(i) from r in Read(i) select r")]
    [InlineData("from i in Load(Id) where new S.Mark<Writable>(i) from r in Read(i) select r")]
    [InlineData("Create<Readable[]>(Id).Then(i => Read(i))")]
    [InlineData("Create<List<Readable>>(Id).Then(i => Read(i))")]
    // The value is only readable.
    [InlineData("Create<Readable>(Id).Then(i => Use<Writable>(i))")]
    [InlineData("from i in Load(Id) where CanRead(i) from r in Use<Writable>(i) select r")]
    [InlineData("Create<Readable>(Id).Then(i => new S.Use<Writable>(i))")]
    [InlineData("Create<Readable>(Id).Then(i => Guard<string, Writable>(Read(i), i))")]
    [InlineData("Create<Readable>(Id).Then(i => Read(i).Guard<string, Writable>(i))")]
    // The type argument names the condition, not the type of the value.
    [InlineData("from i in Load(Id) where Known<object>(i) from r in ReadKnown(i) select r")]
    [InlineData("from i in Load(Id) where Known<dynamic>(i) from r in ReadKnown(i) select r")]
    // The check covers another value.
    [InlineData("from i in Load(Id) from j in Load(2) where Mark<Readable>(j) from r in Read(i) select r")]
    public void Link_Should_RequireTheCheck_When_TheProofIsForSomethingElse(string plan)
        => AssertDiagnostics(Caller(plan), "FOAM401");

    [Theory]
    [InlineData("Load(Id).Do(Checks.Steps.Mark<Readable>).Then(i => Read(i))", "")]
    [InlineData("Load(Id).Do(Checks.Steps.Mark<Writable>).Then(i => Read(i))", "FOAM401")]
    public void Link_Should_ReadTheTypeArgument_When_AMethodGroupNamesAGenericStep(string plan, string expected)
        => AssertDiagnostics(Caller(plan), expected, legacyFactories: true);

    // Without a type argument, the method group needs the factory, which a step of the same project does not have yet.
    [Theory]
    [InlineData("Mark")]
    [InlineData("Use")]
    public async Task Link_Should_ReportOnlyTheMethodGroup_When_ItNamesALocalStepWithoutItsTypeArgument(string step)
    {
        // arrange
        var result = Run(Caller($"Load(Id).Do(Checks.S.{step}).Map(_ => \"\")"), fromReference: false);

        // act
        var diagnostics = await result.AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM206"], diagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Mark<Missing>(i)", "CS0246")]
    [InlineData("new S.Mark<Missing>(i)", "CS0246")]
    [InlineData("Mark<List<Missing>>(i)", "CS0246")]
    [InlineData("Mark<List<>>(i)", "CS7003")]
    [InlineData("Create<Missing>(1)", "CS0246")]
    public void Link_Should_LeaveTheErrorToTheCompiler_When_TheTypeArgumentOfAProofIsWrong(string call, string expected)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(Caller($"from i in Load(Id) from u in {call} select \"\""), fromReference);

            // assert
            Assert.Empty(result.GeneratorDiagnostics);
            var error = Assert.Single(
                CSharpErrors(result),
                issue => result.Input.ContainsSyntaxTree(issue.Location.SourceTree));
            Assert.Equal(expected, error.Id);
        }
    }

    [Fact]
    public void Link_Should_ReportTheLostPrecondition_When_AnotherGeneratorAddsTheTypeArgument()
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(Caller("Load(Id).Then(i => Guard<string, Added>(Ok(\"\"), i))"), fromReference);
            var output = result.Output.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(
                    "namespace App { public sealed class Added; }",
                    (CSharpParseOptions)result.Output.SyntaxTrees[0].Options,
                    cancellationToken: TestContext.Current.CancellationToken));

            // assert
            Assert.Equal("FOAM407", Ids(result));
            Assert.Empty(CSharpErrors(result with { Output = output }));
        }
    }

    [Theory]
    [InlineData("[Foam.Proves<Model.Lease>]", "", "-", "Local.Check, Local.Rename")]
    [InlineData("", "[Foam.Proves<Model.Lease>]", "FOAM401", "-")]
    public async Task Link_Should_ReadTheStepThatRuns_When_AReferencedStepHasTheSameName(
        string localCheck,
        string referencedCheck,
        string diagnostics,
        string ran)
    {
        // arrange
        var library = new CompilationTest(
            OverloadObservation.Model
                + $$"""

                namespace Shared
                {
                    public static partial class S
                    {
                        [Foam.Step] public sealed partial record Check({{referencedCheck}} Model.Entity V)
                        {
                            private void Execute() => Model.Ran.Add("Shared.Check", V);
                        }
                    }
                }
                """,
            "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            $$"""
            #nullable enable
            using Foam;
            using static Local.SExtensions;
            using static Shared.SExtensions;
            namespace Local
            {
                public static partial class S
                {
                    [Step] public sealed partial record Check({{localCheck}} Model.Project V)
                    {
                        private void Execute() => Model.Ran.Add("Local.Check", V);
                    }
                    [Step] public sealed partial record Rename([Requires<Model.Lease>] Model.Project V)
                    {
                        private string Execute() => Model.Ran.Add("Local.Rename", "");
                    }
                }
            }
            namespace App
            {
                [Step] public sealed partial record Run(Model.Project Project)
                {
                    private IStep<string> Execute() => Check(Project).Then(Rename(Project));
                }
            }
            """,
            reference: library.EmitReference());

        // act
        var observation = await OverloadObservation.ReadAsync(
            test,
            "App.Run",
            "new App.Run(new Model.Project(1))",
            library);

        // assert
        Assert.Equal(
            (diagnostics, OverloadObservation.None, "Local.S.Check, Local.S.Rename", ran),
            (observation.FoamDiagnostics, observation.CSharpErrors, observation.CSharp, observation.Ran));
    }

    [Theory]
    [InlineData("Mark<Readable>(Item)", "[], [\"global::Checks.Readable\"]")]
    [InlineData("new S.Mark<Readable>(Item)", "[], [\"global::Checks.Readable\"]")]
    [InlineData("Use<Readable>(Item).Map(_ => new Unit())", "[\"global::Checks.Readable\"], []")]
    public void Generate_Should_RecordTheTypeArgument_When_TheCallDecidesTheCondition(string call, string conditions)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(
                $$"""
                [Step] public sealed partial record Run([Requires<Readable>] Item Item)
                {
                    private IStep<Unit> Execute() => {{call}};
                }
                """,
                fromReference);

            // assert
            // The input of a referenced step has the name of the factory parameter.
            result.AssertValid();
            Assert.Contains(
                $"InputConditions = [new(\"{(fromReference ? "item" : "Item")}\", {conditions})]",
                result.GetSource("Foam.PlanNodes.App.Run.0"),
                StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("TProof", "TProof")]
    [InlineData("Readable", "Readable")]
    [InlineData("TProof", "List<TProof>")]
    [InlineData("TProof", "TProof[]")]
    public void Link_Should_LeaveTheConditionOut_When_TheCallerPassesItsOwnTypeParameter(
        string parameter,
        string argument)
    {
        // The proof has no type yet, so the item is not readable either.
        AssertDiagnostics(
            Wrapper(parameter, $"Mark<{argument}>(Item).Then(Checks.S.Read(Item)).Then(Next)"),
            "FOAM401, FOAM407");
        AssertDiagnostics(
            Wrapper(parameter, $"new S.Mark<{argument}>(Item).Then(Checks.S.Read(Item)).Then(Next)"),
            "FOAM401, FOAM407");
        AssertDiagnostics(
            Wrapper(parameter, $"Create<{argument}>(1).Then(i => Checks.S.Read(i)).Then(Next)"),
            "FOAM401, FOAM407");
        AssertDiagnostics(Wrapper(parameter, $"Guard<T, {argument}>(Next, Item)"), "FOAM407");
        AssertDiagnostics(Wrapper(parameter, $"Next.Guard<T, {argument}>(Item)"), "FOAM407");
    }

    [Theory]
    [InlineData("TProof")]
    [InlineData("Readable")]
    public void Link_Should_NotUseANamedPrecondition_When_TheBodyNeedsTheCondition(string parameter)
        => AssertDiagnostics(
            $$"""
            [Step] public sealed partial record Run<T, {{parameter}}>(
                IStep<T> Next, [Requires(nameof({{parameter}}))] Item Item)
            {
                private IStep<T> Execute() => Checks.S.Read(Item).Then(Next);
            }
            """,
            "FOAM401");

    [Fact]
    public void Link_Should_NotInferAPromise_When_TheCallerPassesItsOwnTypeParameter()
        => AssertDiagnostics(
            """
            [Step] public sealed partial record Run<T, Readable>(IStep<T> Next, [Ensures<Checks.Readable>] Item Item)
            {
                private IStep<T> Execute() => Mark<Readable>(Item).Then(Next);
            }
            """,
            "FOAM402, FOAM407");

    [Fact]
    public void Link_Should_LeaveTheConditionOut_When_GeneratedCodeCannotNameTheType()
        => AssertDiagnostics(
            """
            [Step] public sealed partial record Run(int Id)
            {
                private sealed class Secret;
                private IStep<Item> Execute() => Create<Secret>(Id);
            }
            """,
            "FOAM407");

    [Theory]
    [InlineData("List<string?>")]
    [InlineData("(int Left, int Right)")]
    [InlineData("dynamic")]
    [InlineData("List<dynamic>")]
    [InlineData("Readable[]")]
    [InlineData("int?")]
    public void Generate_Should_WriteTheCondition_When_AnAttributeCannotHoldTheWrittenType(string argument)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(
                $$"""
                [Step] public sealed partial record Run(Item Item)
                {
                    private IStep<Item> Execute() => Mark<{{argument}}>(Item).Then(Create<{{argument}}>(1));
                }
                """,
                fromReference);

            // assert
            result.AssertValid();
        }
    }

    [Fact]
    public void Link_Should_NameTheOpenCondition_When_TheCallerPassesItsOwnTypeParameter()
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(Wrapper("TProof", "Mark<TProof>(Item).Then(Next)"), fromReference);

            // assert
            var issue = Assert.Single(result.GeneratorDiagnostics);
            Assert.Equal("FOAM407", issue.Id);
            Assert.Equal("Open condition type", issue.Descriptor.Title.ToString());
            Assert.Equal(
                "'Mark<TProof>(Item)' leaves the condition 'TProof' of 'Mark' open. Write a concrete type for "
                    + "'TProof'. "
                    + See("407"),
                issue.GetMessage());
            Assert.Equal("Mark<TProof>(Item)", Text(result, issue));
        }
    }

    [Fact]
    public void Generate_Should_RepeatTheAttributes_When_OtherProjectsCallTheFactory()
    {
        // act
        var result = new CompilationTest(Checks).Run();

        // assert
        result.AssertValid();
        var factories = result.Output.GetTypeByMetadataName("Checks.SExtensions")!;
        Assert.Equal(["Foam.ProvesAttribute(\"TProof\")"], ParameterAttributes("Mark", 0));
        Assert.Equal(["Foam.RequiresAttribute(\"TProof\")"], ParameterAttributes("Use", 0));
        Assert.Equal(["Foam.EnsuresAttribute<Checks.Readable>"], ParameterAttributes("CanRead", 0));
        Assert.Contains("EnsuresTypeParameters = {\"TProof\"}", Contract("Create`1"));
        Assert.DoesNotContain("EnsuresTypeParameters", Contract("CreateReadable"));
        Assert.DoesNotContain("CanReplace", Contract("Mark`1"));
        Assert.DoesNotContain("CanReplace", Contract("Create`1"));

        IEnumerable<string> ParameterAttributes(string factory, int index)
            => factories.GetMembers(factory).OfType<IMethodSymbol>().Single().Parameters[index]
                .GetAttributes().Select(static attribute => attribute.ToString()!);

        string Contract(string step)
            => result
                .Output.GetTypeByMetadataName("Checks.S+" + step)!
                .GetAttributes()
                .Single(static attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute))
                .ToString()!;
    }

    [Theory]
    [InlineData("[Foam.Ensures<Checks.Readable>]", "")]
    [InlineData("[Foam.Proves<Checks.Readable>]", "")]
    [InlineData("[Foam.Ensures<Checks.Writable>]", "FOAM401")]
    public void Link_Should_TrustTheFactory_When_AnAssemblyDeclaresTheCheckByHand(string attribute, string expected)
    {
        // arrange
        // A package that was compiled before Proves existed has this form.
        var contracts = new CompilationTest(Checks, "Checks").Run().EmitReference();
        var library = EmitPackage(contracts, $"{attribute} Checks.Item item", contract: "");
        var test = new CompilationTest(
            """
            using Foam;
            using Checks;
            using static Checks.SExtensions;
            namespace App;
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute()
                    => from i in Load(Id) where Package.Steps.Check(i) from r in Read(i) select r;
            }
            """,
            reference: contracts);
        test.AddReference(library);

        // act
        var result = test.Run();

        // assert
        Assert.Equal(expected, Ids(result));
        Assert.Empty(CSharpErrors(result));
    }

    [Theory]
    [InlineData("[Proves(\"Other\")] Checks.Item item", "")]
    [InlineData("[Requires(\"Other\")] Checks.Item item", "")]
    [InlineData("Checks.Item item", ", EnsuresTypeParameters = new[] { \"Other\" }")]
    public void Link_Should_LeaveTheConditionOut_When_AFactoryNamesNoTypeParameter(string parameter, string contract)
    {
        // arrange
        var contracts = new CompilationTest(Checks, "Checks").Run().EmitReference();
        var library = EmitPackage(contracts, parameter, contract);
        var test = new CompilationTest(
            """
            using Foam;
            namespace App;
            [Step] public sealed partial record Run(Checks.Item Item)
            {
                private IStep<Unit> Execute() => Package.Steps.Check(Item);
            }
            """,
            reference: contracts);
        test.AddReference(library);

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM407", Ids(result));
        Assert.Empty(CSharpErrors(result));
    }

    [Theory]
    [InlineData(
        "readonly partial record struct CanWrite([Ensures<Writable>] Item Item) { private void Execute() { } }",
        "Ensures<Writable>",
        "'CanWrite' declares 'Ensures<Writable>' on 'Item', but it is a leaf. Foam verifies 'Ensures' only on a "
            + "composition. "
            + "Write 'Proves<Writable>' if the code of 'CanWrite' checks this.")]
    [InlineData(
        "readonly partial record struct CanWrite(int Id) { [return: Ensures<Writable>] private Item Execute() => "
            + "new(Id); }",
        "Ensures<Writable>",
        "'CanWrite' declares 'Ensures<Writable>' on 'the result', but it is a leaf. Foam verifies 'Ensures' only on a "
            + "composition. "
            + "Write 'Proves<Writable>' if the code of 'CanWrite' checks this.")]
    [InlineData(
        "sealed partial record Prepare([Proves<Writable>] Item Item) { private IStep<Unit> Execute() => "
            + "Mark<Writable>(Item); }",
        "Proves<Writable>",
        "'Prepare' declares 'Proves<Writable>' on 'Item', but it is a composition. Foam verifies what a "
            + "composition guarantees. "
            + "Write 'Ensures<Writable>'.")]
    [InlineData(
        "sealed partial record Prepare(int Id) { [return: Proves<Writable>] private IStep<Item> Execute() => "
            + "Create<Writable>(Id); }",
        "Proves<Writable>",
        "'Prepare' declares 'Proves<Writable>' on 'the result', but it is a composition. Foam verifies what a "
            + "composition guarantees. "
            + "Write 'Ensures<Writable>'.")]
    [InlineData(
        "sealed partial record Prepare<T, TProof>(IStep<T> Next, [Proves(nameof(TProof))] Item Item) { private "
            + "IStep<T> Execute() => Next; }",
        "Proves(nameof(TProof))",
        "'Prepare' declares 'Proves(nameof(TProof))' on 'Item', but it is a composition. Foam verifies what a "
            + "composition guarantees. "
            + "Remove the attribute.")]
    [InlineData(
        "sealed partial record Prepare<T, TProof>(IStep<T> Next) { [return: Proves(nameof(TProof))] private "
            + "IStep<T> Execute() => Next; }",
        "Proves(nameof(TProof))",
        "'Prepare' declares 'Proves(nameof(TProof))' on 'the result', but it is a composition. Foam verifies what "
            + "a composition guarantees. Remove the attribute.")]
    public void Inspect_Should_NameTheOtherAttribute_When_TheKindOfTheStepDoesNotFit(
        string step,
        string site,
        string message)
        => AssertDeclaration(step, "FOAM405", "Attribute for the other kind of step", site, message + " " + See("405"));

    [Theory]
    [InlineData(
        "readonly partial record struct HasPermission<TProof>([Proves(\"TProf\")] Item Item) { private void "
            + "Execute() { } }",
        "Proves(\"TProf\")",
        "'HasPermission' names the condition 'TProf', but it has no type parameter with this name. Write "
            + "'nameof(TProof)'.")]
    [InlineData(
        "readonly partial record struct HasPermission<TProof>([Requires(nameof(Item))] Item Item) { private void "
            + "Execute() { } }",
        "Requires(nameof(Item))",
        "'HasPermission' names the condition 'Item', but it has no type parameter with this name. Write "
            + "'nameof(TProof)'.")]
    [InlineData(
        "readonly partial record struct HasPermission<TProof>(int Id) { [return: Proves(\"TProf\")] private Item "
            + "Execute() => new(Id); }",
        "Proves(\"TProf\")",
        "'HasPermission' names the condition 'TProf', but it has no type parameter with this name. Write "
            + "'nameof(TProof)'.")]
    [InlineData(
        "readonly partial record struct HasPermission([Proves(nameof(Writable))] Item Item) { private void "
            + "Execute() { } }",
        "Proves(nameof(Writable))",
        "'HasPermission' names the condition 'Writable', but it has no type parameter with this name. Write the "
            + "condition as a type argument.")]
    [InlineData(
        "sealed partial record HasPermission<T, TProof>(IStep<T> Next, [Requires(\"TProf\")] Item Item) { private "
            + "IStep<T> Execute() => Next; }",
        "Requires(\"TProf\")",
        "'HasPermission' names the condition 'TProf', but it has no type parameter with this name. Write "
            + "'nameof(T)' or 'nameof(TProof)'.")]
    public void Inspect_Should_ListTheTypeParameters_When_AConditionNamesNoneOfThem(
        string step,
        string site,
        string message)
        => AssertDeclaration(step, "FOAM406", "Unknown type parameter name", site, message + " " + See("406"));

    [Theory]
    [InlineData("NoWarn")]
    [InlineData("globalconfig")]
    // These two never apply, because the errors carry a location without a syntax tree. The compiler ignores them too.
    [InlineData("editorconfig")]
    [InlineData("pragma")]
    public void Generate_Should_KeepTheError_When_TheProjectConfiguresItAway(string configuration)
    {
        (string Id, string Step)[] cases =
        [
            (
                "FOAM405",
                """
                [Step] public readonly partial record struct Give([Ensures<Readable>] Item Item)
                {
                    private void Execute() { }
                }
                """),
            (
                "FOAM405",
                """
                [Step] public sealed partial record Give<T, P>(IStep<T> Next, [Proves(nameof(P))] Item Item)
                {
                    private IStep<T> Execute() => Next;
                }
                """),
            ("FOAM406", MisspelledPrecondition),
            ("FOAM407", OpenPrecondition),
            (
                "FOAM408",
                """
                [Step] public readonly partial record struct Give<P>([Proves<Readable>(When = true)] Item Item, P Value)
                {
                    private P Execute() => Value;
                }
                """)
        ];
        foreach (var (id, step) in cases)
        {
            // arrange
            var pragma = configuration == "pragma" ? $"#pragma warning disable {id}\n" : "";
            var test = CreateTest(pragma + step, fromReference: true);
            var options = test.Compilation.Options;
            test.SetOptions(
                configuration switch
                {
                    "NoWarn" => options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Suppress)]),
                    "globalconfig" => options.WithSyntaxTreeOptionsProvider(new LoweredSeverity(id, isGlobal: true)),
                    "editorconfig" => options.WithSyntaxTreeOptionsProvider(new LoweredSeverity(id, isGlobal: false)),
                    _ => options
                });

            // act
            var result = test.Run();

            // assert
            var issue = Assert.Single(result.GeneratorDiagnostics);
            Assert.Equal((id, DiagnosticSeverity.Error, false), (issue.Id, issue.Severity, issue.IsSuppressed));
            Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, issue.Descriptor.CustomTags);
        }
    }

    [Theory]
    [InlineData("FOAM406", MisspelledPrecondition, "App.S.Give<Readable>(i)")]
    [InlineData("FOAM407", OpenPrecondition, "App.S.Give<string, Readable>(Ok(\"written\"), i)")]
    public void Link_Should_FailTheLibrary_When_ItHidesALostPreconditionFromItsCallers(
        string id,
        string step,
        string call)
    {
        // arrange
        var checks = new CompilationTest(Checks, "Checks").Run().EmitReference();
        var library = CreateTest(step, fromReference: true);
        library.SetOptions(
            library.Compilation.Options.WithSpecificDiagnosticOptions([new(id, ReportDiagnostic.Suppress)]));

        // act
        var built = library.Run();
        var caller = new CompilationTest(
            $$"""
            using Foam;
            using App;
            using Checks;
            using static Foam.Flow;
            using static Checks.SExtensions;
            namespace Other;
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => Load(Id).Then(i => {{call}});
            }
            """,
            "Other",
            checks);
        caller.AddReference(built.EmitReference());

        // assert
        // The factory does not have the precondition, so only the library can report it.
        Assert.Equal((id, ""), (Ids(built), Ids(caller.Run())));
    }

    [Fact]
    public void Link_Should_KeepTheProof_When_ALeafDeclaresEnsures()
        => AssertDiagnostics(
            """
            public static partial class S
            {
                [Step] public readonly partial record struct Check([Ensures<Readable>] Item Item)
                {
                    private void Execute() { }
                }
                [Step] public readonly partial record struct Make(int Id)
                {
                    [return: Ensures<Readable>] private Item Execute() => new(Id);
                }
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute()
                    => from i in Load(Id) where App.S.Check(i) from r in Read(i)
                       from j in App.S.Make(Id) from s in Read(j) select r + s;
            }
            """,
            "FOAM405, FOAM405");

    [Theory]
    [InlineData("Ensures", "CanRead(Item)", "")]
    [InlineData("Proves", "CanRead(Item)", "FOAM405")]
    // An unproven guarantee also does not hold for the caller.
    [InlineData("Ensures", "Ok()", "FOAM401, FOAM402")]
    [InlineData("Proves", "Ok()", "FOAM401, FOAM402, FOAM405")]
    public void Link_Should_VerifyTheBody_When_ACompositionDeclaresProves(
        string attribute,
        string body,
        string expected)
        => AssertDiagnostics(
            $$"""
            [Step] public sealed partial record Run([{{attribute}}<Readable>] Item Item)
            {
                private IStep<Unit> Execute() => {{body}};
            }
            [Step] public sealed partial record Caller(int Id)
            {
                private IStep<string> Execute()
                    => from i in Load(Id) where new App.Run(i) from r in Read(i) select r;
            }
            """,
            expected);

    [Fact]
    public void Link_Should_NotTrustTheName_When_ACompositionDeclaresANamedProof()
        => AssertDiagnostics(
            """
            public static partial class S
            {
                [Step] public sealed partial record Pass<T, TProof>(IStep<T> Next, [Proves(nameof(TProof))] Item Item)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute()
                    => from i in Load(Id) from n in App.S.Pass<int, Readable>(Ok(1), i) from r in Read(i) select r;
            }
            """,
            "FOAM401, FOAM405");

    [Fact]
    public void Link_Should_ReportTheCall_When_OnlyANamedProofCouldEstablishTheFact()
    {
        // arrange
        const string steps = """
            using Foam;
            namespace Marks;
            public sealed record Entry(int Id);
            public sealed class Signed;
            [Step] public readonly partial record struct Sign<TProof>(INPUT) { RETURN }
            """;
        const string caller = """
            using Foam;
            namespace App;
            public static partial class S
            {
                [Step] public readonly partial record struct Publish([Requires<Marks.Signed>] Marks.Entry Entry)
                {
                    private void Execute() { }
                }
            }
            [Step] public sealed partial record Run(Marks.Entry Entry)
            {
                private IStep<Unit> Execute() => App.S.Publish(Entry);
            }
            """;
        (string Input, string Return, string Expected)[] cases =
        [
            ("[Proves(nameof(TProof))] Entry Entry", "private void Execute() { }", "FOAM401"),
            ("int Id", "[return: Proves(nameof(TProof))] private Entry Execute() => new(Id);", "FOAM401"),
            ("Entry Entry", "private void Execute() { }", "FOAM403"),
            ("[Proves(nameof(TProof))] string Entry", "private void Execute() { }", "FOAM403")
        ];

        foreach (var (input, returned, expected) in cases)
        {
            var source = steps.Replace("INPUT", input, StringComparison.Ordinal)
                .Replace("RETURN", returned, StringComparison.Ordinal);
            var local = new CompilationTest(source);
            local.Add(caller, "Caller.cs");
            var referenced = new CompilationTest(
                caller,
                reference: new CompilationTest(source, "Marks").Run().EmitReference());

            // act
            var ids = (Ids(local.Run()), Ids(referenced.Run()));

            // assert
            Assert.Equal((expected, expected), ids);
        }
    }

    [Theory]
    [InlineData(
        "Archive<TProof>([Requires(nameof(TProof))] Item Item) : ICommand { private void Execute() { } }",
        "FOAM505",
        "It is also a message.")]
    [InlineData(
        "Archive<TProof>([Requires(nameof(TProof))] Item Item) : ICommand { private IStep<Foam.Unit> Execute() => Ok(); }",
        "FOAM505",
        "'Archive' has an invalid wrapper signature.")]
    [InlineData(
        "Archive<T, TProof>(IStep<T> Next, [Requires(nameof(TProof))] Item Item) : IQuery<T> "
            + "{ private IStep<T> Execute() => Next; }",
        "FOAM505",
        "'Archive' has an invalid wrapper signature.")]
    [InlineData(
        "Archive([Requires(\"TProof\")] Item Item) : ICommand { private void Execute() { } }",
        "FOAM406",
        "'Archive' names the condition 'TProof', but it has no type parameter with this name.")]
    [InlineData(
        "Archive([Requires(\"TProof\")] Item Item) : ICommand { private IStep<Foam.Unit> Execute() => Ok(); }",
        "FOAM406",
        "'Archive' names the condition 'TProof', but it has no type parameter with this name.")]
    public void Inspect_Should_RejectTheDeclaration_When_AMessageNamesAPrecondition(
        string step,
        string id,
        string message)
    {
        // act
        var result = new CompilationTest(
            $$"""
            using Foam;
            using Mocha.Mediator;
            using static Foam.Flow;
            namespace App;
            public sealed record Item(int Id);
            [Step] public sealed partial record {{step}}
            """,
            withMocha: true).Run();

        // assert
        var issue = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal(id, issue.Id);
        Assert.Contains(message, issue.GetMessage(), StringComparison.Ordinal);
    }

    private static string Caller(string plan)
        => $$"""
        [Step] public sealed partial record Run(int Id)
        {
            private IStep<string> Execute() => {{plan}};
        }
        """;

    private static string Wrapper(string parameter, string plan)
        => $$"""
        [Step] public sealed partial record Run<T, {{parameter}}>(IStep<T> Next, Item Item)
        {
            private IStep<T> Execute() => {{plan}};
        }
        """;

    private static MetadataReference EmitPackage(MetadataReference contracts, string parameter, string contract)
        => new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            namespace Package;
            [StepContract(new Type[0], new Type[0], new Type[0], new Type[0], false{{contract}})]
            public sealed record Check(Checks.Item Item) : IStep<Unit>
            {
                private static readonly Plan<Check, Unit> s_plan = new(
                    PlanNode.LeafAsync<Check, Unit>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<Unit> IStep<Unit>.Plan => s_plan;

                private ValueTask<Result<Unit>> Execute(StepContext context) => new(Flow.Ok());
            }
            public static class Steps
            {
                [StepFactory] public static Check Check({{parameter}}) => new(item);
            }
            """,
            "Package",
            contracts).Run().EmitReference();

    private static RunResult Run(string source, bool fromReference, bool legacyFactories = false)
        => CreateTest(source, fromReference, legacyFactories).Run();

    private static CompilationTest CreateTest(string source, bool fromReference, bool legacyFactories = false)
    {
        var declarations = legacyFactories ? LegacyChecks : Checks;
        source = $$"""
            using System.Collections.Generic;
            using Foam;
            using Checks;
            using static Foam.Flow;
            using static Checks.{{(legacyFactories ? "Steps" : "SExtensions")}};
            using R = Checks.Readable;

            namespace App;

            """ + source;
        var test = new CompilationTest(
            source,
            reference: MetadataReference.CreateFromFile(
                typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location));
        if (fromReference)
        {
            test.AddReference(new CompilationTest(declarations, "Checks").Run().EmitReference());
        }
        else
        {
            test.Add(declarations, "Checks.cs");
        }
        return test;
    }

    private static void AssertDiagnostics(string source, string expected, bool legacyFactories = false)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run(source, fromReference, legacyFactories);

            // assert
            Assert.Equal(expected, Ids(result));
            Assert.Empty(CSharpErrors(result));
        }
    }

    private static void AssertDeclaration(string step, string id, string title, string site, string message)
    {
        foreach (var fromReference in new[] { false, true })
        {
            // act
            var result = Run("[Step] public " + step, fromReference);

            // assert
            var issue = Assert.Single(result.GeneratorDiagnostics);
            Assert.Equal((id, title, message), (issue.Id, issue.Descriptor.Title.ToString(), issue.GetMessage()));
            Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
            Assert.Equal(site, Text(result, issue));
            Assert.Empty(CSharpErrors(result));
        }
    }

    private static string Ids(RunResult result)
        => string.Join(
            ", ",
            result.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal));

    private static IEnumerable<Diagnostic> CSharpErrors(RunResult result)
        => result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static issue => issue.Severity == DiagnosticSeverity.Error);

    private static string Text(RunResult result, Diagnostic issue)
        => result.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
            .GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan);

    private static string See(string id)
        => $"See https://chillicream.com/docs/foam/diagnostics/foam{id} or docs/diagnostics/foam{id}.md "
            + "in the Foam package.";

    // Roslyn uses this provider for dotnet_diagnostic.<id>.severity = warning.
    private sealed class LoweredSeverity(string id, bool isGlobal) : SyntaxTreeOptionsProvider
    {
        public override GeneratedKind IsGenerated(SyntaxTree tree, CancellationToken cancellationToken)
            => GeneratedKind.Unknown;

        public override bool TryGetDiagnosticValue(
            SyntaxTree tree,
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Warn;
            return !isGlobal && diagnosticId == id;
        }

        public override bool TryGetGlobalDiagnosticValue(
            string diagnosticId,
            CancellationToken cancellationToken,
            out ReportDiagnostic severity)
        {
            severity = ReportDiagnostic.Warn;
            return isGlobal && diagnosticId == id;
        }
    }
}
