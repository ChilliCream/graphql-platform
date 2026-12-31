using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class FoamDiagnosticBuilderTests
{
    private const string Docs = "See https://chillicream.com/docs/foam/diagnostics/foam201 or docs/diagnostics/foam201.md in the Foam package.";

    [Fact]
    public void Build_Should_KeepPartOrderAndProperties_When_AllPartsArePresent()
    {
        // arrange
        const string fix = "Steps.Save(\n    id)";
        var call = DiagnosticSource.Quote("Unknown(\r\n    id)");
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .Avoid("Do not cast it.")
            .Candidates(["App.Steps.Save", "App.Steps.Load"])
            .Fix(fix)
            .Found($"Found '{call}'.")
            .What("'App.Job' cannot compose its body.")
            .Step("App.Job").Input("Id").Fact("App.Writable");

        // act
        var info = builder.Build();
        var properties = info.Properties.ToRoslyn(info.DescriptorId);

        // assert
        Assert.Equal("'App.Job' cannot compose its body. Found 'Unknown(id)'. Use 'Steps.Save(id)'. "
            + "Candidates: 'App.Steps.Load', 'App.Steps.Save'. Do not cast it. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("App.Job", properties["foam.step"]);
        Assert.Equal("Id", properties["foam.input"]);
        Assert.Equal("App.Writable", properties["foam.fact"]);
        Assert.Equal(fix, properties["foam.fix"]);
        Assert.Equal("App.Steps.Load;App.Steps.Save", properties["foam.candidates"]);
        Assert.Equal("docs/diagnostics/foam201.md", properties["foam.docs"]);
    }

    [Fact]
    public void FixWithMessage_Should_RenderTheSuppliedText_When_TheFixIsCode()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("No step named 'Laod'.")
            .Found("One step has a similar name.")
            .Candidates(["App.Steps.Load(int)"]);

        // act
        var info = builder.FixWithMessage("Load", "Did you mean 'Load(int)'?").Build();

        // assert
        Assert.Equal("No step named 'Laod'. One step has a similar name. Did you mean 'Load(int)'? "
            + "Candidates: 'App.Steps.Load(int)'. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("Load", info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Theory]
    [InlineData(false, "Read().Then(Save())", "Continue with 'Read().Then(Save())'. ")]
    [InlineData(true, "", "Continue with 'Read().Then(Save())' or 'Read().Then(Store())'. ")]
    public void FixChoicesWithMessage_Should_OnlyRecordAnUnambiguousReplacement_When_ChoicesAreRendered(
        bool hasAlternative, string expectedFix, string expectedMessage)
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("No matching step.");
        var first = new FixSuggestion.KeepContinuation("Read()", "Save()");
        var alternative = new FixSuggestion.KeepContinuation("Read()", "Store()");

        // act
        var info = builder.FixChoicesWithMessage(hasAlternative ? [first, alternative] : [first],
            CompositionStyle.Fluent, "Continue with {0}.").Build();

        // assert
        Assert.Equal("No matching step. " + expectedMessage + Docs, Assert.Single(info.Arguments));
        Assert.Equal(expectedFix, info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, " Pass that value to the rest of the composition: 'Read().Then(Save())'.")]
    public void BuildWithOptionalFixArgument_Should_KeepOneLineAndOmitExtraSpaces_When_AFixIsOptional(
        bool hasFix, string fixSentence)
    {
        // arrange
        var descriptor = Errors.DiscardedSuccessfulValue;
        var builder = FoamDiagnosticBuilder.Create(descriptor, Location.None).Step("Job");
        if (hasFix)
        {
            builder.FixChoicesWithMessage([new FixSuggestion.KeepContinuation("Read()", "Save()")],
                CompositionStyle.Fluent, "Pass that value to the rest of the composition: {0}.");
        }

        // act
        var info = builder.BuildWithOptionalFixArgument("Read().Do(\n    Save())", "Job", "Save()", "int");
        var diagnostic = Diagnostic.Create(descriptor, Location.None, info.Arguments.ToArray());

        // assert
        Assert.Equal(
            "'Read().Do(Save())' discards a success value in 'Job'. 'Save()' returns 'int'."
                + fixSentence
                + " See https://chillicream.com/docs/foam/diagnostics/foam208 or docs/diagnostics/foam208.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Fact]
    public void Guide_Should_ClearReplacement_When_TheRepairNeedsNewCode()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("The plan cannot compose this helper.")
            .Fix("Read()");

        // act
        var info = builder.Guide("Declare a step for the work.").Build();

        // assert
        Assert.Equal("The plan cannot compose this helper. Declare a step for the work. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("", info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Fact]
    public void FixWithMessage_Should_RenderTheSuggestion_When_AFixSentenceUsesItsCode()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("The handler is unreachable.");

        // act
        var info = builder.FixWithMessage(new FixSuggestion.KeepContinuation("Read()", "Save"),
            code => $"Keep just '{code}'.").Build();

        // assert
        Assert.Equal("The handler is unreachable. Keep just 'Read().Then(Save)'. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("Read().Then(Save)", info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Fact]
    public void CandidatesWithoutMessage_Should_KeepSortedUniqueProperties_When_TheListIsNotDisplayed()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("No matching step.")
            .Candidates(["Other.Steps.Load(int)"]);

        // act
        var info = builder
            .CandidatesWithoutMessage(["App.Steps.Save(int)", " ", "App.Steps.Load(int)", "App.Steps.Save(int)"])
            .Build();

        // assert
        Assert.Equal("No matching step. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("App.Steps.Load(int);App.Steps.Save(int)", info.Properties.ToRoslyn(info.DescriptorId)["foam.candidates"]);
    }

    [Fact]
    public void FixWithMessage_Should_UseTheDefaultSentence_When_TheMessageIsBlank()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("No step named 'Laod'.");

        // act
        var info = builder.FixWithMessage("Load", " ").Build();

        // assert
        Assert.Equal("No step named 'Laod'. Use 'Load'. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("Load", info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Fact]
    public void Build_Should_RestoreDefaultSentences_When_FixAndCandidatesAreReplaced()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("No matching step.")
            .FixWithMessage("Save", "Did you mean 'Save(int)'?")
            .CandidatesWithoutMessage(["App.Steps.Save(int)"]);

        // act
        var info = builder.Fix("Load").Candidates(["App.Steps.Load(int)"]).Build();
        var properties = info.Properties.ToRoslyn(info.DescriptorId);

        // assert
        Assert.Equal("No matching step. Use 'Load'. Candidates: 'App.Steps.Load(int)'. " + Docs,
            Assert.Single(info.Arguments));
        Assert.Equal("Load", properties["foam.fix"]);
        Assert.Equal("App.Steps.Load(int)", properties["foam.candidates"]);
    }

    [Fact]
    public void Build_Should_OmitPunctuation_When_OptionalPartsAreEmpty()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("Cannot compose the expression.").Found(" ").Fix("").Candidates([]).Avoid("\r\n");

        // act
        var info = builder.Build();

        // assert
        Assert.Equal("Cannot compose the expression. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("", info.Properties.ToRoslyn(info.DescriptorId)["foam.candidates"]);
    }

    [Fact]
    public void Build_Should_CapTheDisplayedCandidates_When_MoreThanFiveAreDistinct()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("The call is ambiguous.").Candidates(["G", "C", "E", "F", "D", "A", "B", "A"]);

        // act
        var info = builder.Build();

        // assert
        Assert.Equal("The call is ambiguous. Candidates: 'A', 'B', 'C', 'D', 'E' and 2 more. " + Docs,
            Assert.Single(info.Arguments));
        Assert.Equal("A;B;C;D;E;F;G", info.Properties.ToRoslyn(info.DescriptorId)["foam.candidates"]);
    }

    [Theory]
    [InlineData("IStep<int> Execute() => Read().Then(p => Save(p));", "Read().Do(p => Check(p)).Then(p => Save(p))")]
    [InlineData("IStep<int> Execute() => from p in Read() from saved in Save(p) select saved;", "from p in Read() where Check(p) from saved in Save(p) select saved")]
    [InlineData("Foam.IStep<int> Execute() => from p in Read() from saved in Save(p) select saved;", "from p in Read() where Check(p) from saved in Save(p) select saved")]
    [InlineData("int Execute() => from p in Read() select Save(p);", "Read().Do(p => Check(p)).Then(p => Save(p))")]
    [InlineData("IStep<int> Execute() => Read().Then(p => from x in Save(p) select x);", "from p in Read() where Check(p) from saved in Save(p) select saved")]
    [InlineData("IStep<int> Execute() => from p in Read() from x in Read().Then(q => Save(q)) select x;", "Read().Do(p => Check(p)).Then(p => Save(p))")]
    [InlineData("IStep<int> Execute() => Read().Then(p => Save(p | 1));", "Read().Do(p => Check(p)).Then(p => Save(p))")]
    public void Fix_Should_UseInnermostCompositionStyle_When_SourceIsPresent(string method, string expected)
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText("partial record Job { " + method + " }", path: "Job.cs", cancellationToken: token);
        var site = tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(node => node.Expression.ToString() == "Save").GetLocation();
        var fix = new FixSuggestion.CheckBefore("Read()", "p", "Check(p)", "Save(p)", "saved");

        // act
        var info = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, site)
            .What("Cannot compose the expression.").Fix(fix).Build();

        // assert
        Assert.Equal(expected, info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
        Assert.Contains($"Use '{expected}'.", Assert.Single(info.Arguments), StringComparison.Ordinal);
    }

    [Fact]
    public void Fix_Should_UseFluentMethods_When_NoSourceIsAvailable()
    {
        // arrange
        var fix = new FixSuggestion.KeepValue("Read()", "p", "Save(p)", "saved");

        // act
        var info = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("The value is discarded.").Fix(fix).Build();

        // assert
        Assert.Equal("Read().Then(p => Save(p))", info.Properties.ToRoslyn(info.DescriptorId)["foam.fix"]);
    }

    [Theory]
    [InlineData("Read().Map(p => Save(p))", "Read().Then(p => Save(p))")]
    [InlineData("from p in Read() select Save(p)", "from p in Read() from saved in Save(p) select saved")]
    public void FixWithMessage_Should_RenderTheEditInTheAuthoredStyle_When_GivenAnAbstractFix(string plan, string edit)
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText($"partial record Job {{ IStep<int> Execute() => {plan}; }}", cancellationToken: token);
        var site = tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(node => node.Expression.ToString() == "Save").GetLocation();
        var builder = FoamDiagnosticBuilder.Create(Errors.UnexecutedStep, site).What("Cannot compose the expression.");

        // act
        var diagnostic = builder.FixWithMessage(new FixSuggestion.KeepValue("Read()", "p", "Save(p)", "saved"),
            "Compose the step: '{0}'.").BuildDiagnostic();

        // assert
        Assert.StartsWith($"Cannot compose the expression. Compose the step: '{edit}'.", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(edit, diagnostic.Properties["foam.fix"]);
        Assert.Same(tree, diagnostic.Location.SourceTree);
    }

    [Fact]
    public void Build_Should_KeepRejectionMetadata_When_TheFixIsOnlyGuidance()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None)
            .What("Cannot compose the expression.").Step("App.Job");

        // act
        var info = builder.PlanRejection("unrecognized expression", "App.Job")
            .Guide("Move the work into a leaf.").Build();

        // assert
        var properties = info.Properties.ToRoslyn(info.DescriptorId);
        Assert.Equal("Cannot compose the expression. Move the work into a leaf. " + Docs, Assert.Single(info.Arguments));
        Assert.Equal("App.Job", properties["foam.composition"]);
        Assert.Equal("unrecognized expression", properties["foam.planNodeRejection"]);
        Assert.Equal("", properties["foam.fix"]);
    }

#if DEBUG
    [Fact]
    public void Build_Should_Throw_When_WhatIsMissing()
    {
        // arrange
        var builder = FoamDiagnosticBuilder.Create(Errors.UnrecognizedPlanConstruct, Location.None);

        // act / assert
        Assert.Throws<InvalidOperationException>(() => builder.Build());
    }
#endif
}
