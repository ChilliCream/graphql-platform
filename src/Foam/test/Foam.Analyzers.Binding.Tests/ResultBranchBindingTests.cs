using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class ResultBranchBindingTests
{
    private const string Steps = """
        using Foam;

        namespace Reads
        {
            public sealed record Owner(int Id);
            public sealed record Stopped;

            public static partial class S
            {
                [Step]
                public sealed partial record OwnStep(Owner Owner)
                {
                    private bool Execute() => Model.Ran.Add("Own", Owner.Id > 0);
                }
            }
        }

        namespace Branches
        {
            public static partial class S
            {
                [Step]
                public sealed partial record Measure<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }
            }
        }

        namespace Values
        {
            public static partial class S
            {
                [Step]
                public sealed partial record Measure(object Value)
                {
                    private bool Execute() => Model.Ran.Add("Data", false);
                }
            }
        }
        """;

    public static MatrixTheoryData<string, bool, bool> Branches
        => new(["Then", "From", "Factory", "Body"], [false, true], [false, true]);

    [Theory]
    [MemberData(nameof(Branches))]
    public async Task Link_Should_AgreeWithCSharp_When_AResultBranchContainsAStep(
        string position,
        bool useSwitch,
        bool referenced)
    {
        // arrange
        var variable = position == "Body" ? "O" : "o";
        var branch = useSwitch
            ? $"{variable} switch {{ null => Ok(false), {{ Id: < 0 }} => Error(new Stopped()), "
                + "Owner owner => OwnStep(owner) }"
            : $"{variable} is null ? Ok(false) : OwnStep({variable})";
        var plan = position switch
        {
            "Then" => $"Ok(O).Then(o => {branch})",
            "From" => $"from o in Ok(O) from value in {branch} select value",
            "Factory" => $"Ok(O).Then(o => Measure({branch}))",
            _ => branch
        };
        var library = referenced ? new CompilationTest(Steps, "StepLibrary", withImplementationOutput: true) : null;
        library?.Add(OverloadObservation.Model, "Model.cs");
        var reference = library?.Run();
        var measureImports =
            position == "Factory" ? "using static Branches.SExtensions; using static Values.SExtensions;" : "";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Foam.Testing;
            using Reads;
            using static Foam.Flow;
            using static Reads.SExtensions;
            {{measureImports}}

            namespace App;

            [Step]
            public sealed partial record Caller(Owner? O)
            {
                private IStep<bool> Execute() => {{plan}};
                public static Plan<Caller, bool> Walked => Plan.WithoutCompiledMethods();
            }
            """,
            reference: reference?.EmitReference(),
            withImplementationOutput: true,
            withTesting: true);
        if (library is null)
        {
            test.Add(Steps, "Library.cs");
            test.Add(OverloadObservation.Model, "Model.cs");
        }

        var calls = position == "Factory" ? "Branches.S.Measure`1, Reads.S.OwnStep" : "Reads.S.OwnStep";
        string[] inputs = useSwitch
            ? ["null", "new Reads.Owner(1)", "new Reads.Owner(-1)"]
            : ["null", "new Reads.Owner(1)"];
        string[] outcomes = useSwitch ? ["False", "Own, True", "Stopped { }"] : ["False", "Own, True"];

        for (var i = 0; i < inputs.Length; i++)
        {
            // act
            var entry = $"new App.Caller({inputs[i]})";
            var compiled = await OverloadObservation.ReadAsync(
                test,
                entry: entry,
                library: reference,
                includeSuccessValue: true);
            var walked = await OverloadObservation.ReadAsync(
                test,
                entry: entry,
                library: reference,
                plan: "Walked",
                includeSuccessValue: true);

            // assert
            Assert.Equal(
                new OverloadObservation(calls, calls, outcomes[i], OverloadObservation.None, OverloadObservation.None),
                compiled);
            Assert.Equal(compiled, walked);
        }
    }

    [Theory]
    [InlineData("Generated", 1)]
    [InlineData("AuthoredImplicit", 0)]
    [InlineData("AuthoredExplicit", 0)]
    [InlineData("AlternateInterface", 1)]
    [InlineData("Rejected", 0)]
    [InlineData("InvalidContract", 0)]
    public void Create_Should_MirrorTheResultConversion_When_DeclaringFactories(string shape, int expected)
    {
        // arrange
        var implementation = shape switch
        {
            "AuthoredImplicit" => "public static implicit operator Result<bool>(Read step) => Ok(true);",
            "AuthoredExplicit" => "public static explicit operator Result<bool>(Read step) => Ok(true);",
            "AlternateInterface" => "IPlan<Unit> IStep<Unit>.Plan => throw null!;",
            _ => ""
        };
        var interfaces = shape == "AlternateInterface" ? ": IStep<Unit>" : "";
        var body = shape switch
        {
            "Rejected" => "",
            "InvalidContract" => """
                private sealed record Hidden;
                private IStep<bool> Execute() => Error(new Hidden());
                """,
            _ => "private bool Execute() => true;"
        };
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            namespace App;

            [Step]
            public sealed partial record Read {{interfaces}}
            {
                {{implementation}}
                {{body}}
            }
            """,
            withImplementationOutput: true);
        var compilation = test.Compilation;
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = compilation.SyntaxTrees.Single();
        var input = DeclarationInspector.FindCandidates(tree.GetRoot(cancellationToken)).Single();
        var inspector = new DeclarationInspector(
            new FactoryUsingResolver(compilation, default, cancellationToken),
            new OverloadBinder(compilation, declarations: null));
        inspector.TryHandle(
            KnownTypeSymbols.GetOrCreate(compilation),
            input,
            compilation.GetSemanticModel(tree),
            cancellationToken,
            out var info);
        var declaration = ((InspectionInfo)info!).Declaration;
        if (shape == "InvalidContract")
        {
            var plan = new BoundPlan(declaration!, default);
            var invalid = new PlanAnalysis(plan, cancellationToken).Analyze().Output.Contract;
            Assert.True(invalid.IsInvalid);
            declaration = declaration! with { Contract = invalid };
        }

        // act
        var surface = FactoryDeclarations.Create(
            declaration is null ? [] : [declaration],
            (CSharpParseOptions)tree.Options,
            cancellationToken);
        var run = test.Run(allowAuthoredErrors: true);
        var synthetic =
            surface.Tree.GetRoot(cancellationToken).DescendantNodes().OfType<ConversionOperatorDeclarationSyntax>();
        var generated = run
            .Result.GeneratedSources.SelectMany(source =>
                source
                    .SyntaxTree.GetRoot(cancellationToken)
                    .DescendantNodes()
                    .OfType<ConversionOperatorDeclarationSyntax>()
            )
            .Where(static conversion => conversion.Type.ToString() == "global::Foam.Result<global::System.Boolean>");

        // assert
        if (shape == "InvalidContract")
        {
            Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
        }
        else if (shape != "Rejected")
        {
            run.AssertValid();
        }

        Assert.Equal(expected, synthetic.Count());
        Assert.Equal(
            generated.Select(static conversion => conversion.ExpressionBody!.ToString()),
            synthetic.Select(static conversion => conversion.ExpressionBody!.ToString()));
    }
}
