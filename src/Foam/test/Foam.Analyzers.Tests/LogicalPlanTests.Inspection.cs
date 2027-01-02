using System.Globalization;
using System.Text.Json;
using CookieCrumble;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using ProjectTracker;
using ProjectTracker.Inspection;

namespace Foam.Analyzers.Tests;

public sealed partial class LogicalPlanTests
{
    [Fact]
    public async Task Export_Should_PreserveInactiveAlternatives_When_ThePreviewRecoversAsync()
    {
        // arrange
        var plan = PreviewProject.Plan.Root;
        using var check = new StringWriter(CultureInfo.InvariantCulture);
        IStep<Project> preview = new PreviewProject(3, true);

        // act
        var json = PlanTools.ToJson(plan);
        var mermaid = PlanTools.ToMermaid(plan);
        var result = await TestExecutor.ExecuteAsync(
            preview,
            new ProjectStore(),
            TestContext.Current.CancellationToken);
        var exitCode = InspectProjectPlan.Run(["check"], check, TextWriter.Null);

        // assert
        Assert.Equal((true, "Preview", 0), (result.IsOk, result.Value.Name, exitCode));
        Assert.Equal(json, PlanTools.ToJson(plan));
        Assert.Equal(mermaid, PlanTools.ToMermaid(plan));
        await new Snapshot()
            .Add(ReadExample("Inspection", "PreviewProject.cs"),
                "Input · preview composition", MarkdownLanguages.CSharp)
            .Add(ReadExample("Projects", "Projects.cs"), "Input · project lookup", MarkdownLanguages.CSharp)
            .Add(json, "Output · plan JSON", MarkdownLanguages.Json)
            .Add(mermaid, "Output · plan diagram", "mermaid")
            .Add(check.ToString().ReplaceLineEndings("\n"), "Output · checks")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(true, "Registered: ProjectTracker.ProjectStore")]
    [InlineData(false, "Missing: ProjectTracker.ProjectStore")]
    public void Inspection_Should_CheckRegistration_When_AFactoryMayBeRegistered(bool isRegistered, string message)
    {
        // arrange
        var factories = new Dictionary<Type, Func<object>>();
        if (isRegistered)
        {
            factories.Add(typeof(ProjectStore), static () => throw new InvalidOperationException());
        }

        // act
        var messages = PlanTools.CheckServices(PreviewProject.Plan.Root, factories.ContainsKey).ToArray();

        // assert
        Assert.Equal([message], messages);
    }

    [Fact]
    public void Inspection_Should_ReportKnownAndUnknownServices_When_APlanCallsAnImportedStep()
    {
        // arrange
        var reference = MetadataReference.CreateFromFile(typeof(PreviewProject).Assembly.Location);
        var test = new CompilationTest("""
            using Foam;
            using ProjectTracker;
            namespace Consumer;

            [Step]
            public partial record Read
            {
                private Result<int> Execute(System.IServiceProvider provider) => Flow.Ok(42);
            }

            [Step]
            public partial record Caller
            {
                private IStep<int> Execute() => new FindOrPreview(1).Then(_ => Projects.GetById(1)).Then(_ => new Read());
            }
            """, reference: reference);

        // act
        var plan = ReadPlan(test.Run(), "Consumer.Caller");
        var messages = PlanTools.CheckServices(plan, static _ => false).ToArray();
        var json = PlanTools.ToJson(plan);

        // assert
        Assert.Contains("\"hasCompleteServices\": false", json);
        // The imported composition links its plan and contributes the store key. A direct call of an imported leaf
        // never claims complete services, because only validation follows the plan of the leaf.
        Assert.Equal(["Missing: ProjectTracker.ProjectStore", "Missing: System.IServiceProvider",
            "Unknown: service metadata is incomplete."],
            messages);
    }

    [Fact]
    public void Validate_Should_ReportTheMissingServiceAtTheCall_When_TheChildIsAnImportedGeneratedLeaf()
    {
        // arrange
        var reference = MetadataReference.CreateFromFile(typeof(Projects.GetById).Assembly.Location);
        var test = new CompilationTest("""
            using Foam;
            using ProjectTracker;
            namespace Consumer;

            [Step]
            public partial record Caller
            {
                private IStep<Project> Execute() => Projects.GetById(1);

                public static PlanValidationResult Check(System.IServiceProvider services) => Plan.Validate(services);
            }
            """, reference: reference);
        using var provider = new ServiceCollection().BuildServiceProvider();

        // act
        var result = InspectPlanType(test.Run(), "Consumer.Caller", type =>
            (PlanValidationResult)type.GetMethod("Check")!.Invoke(null, [provider])!);

        // assert
        Assert.True(result.IsAvailable);
        Assert.Empty(result.UncheckedSteps);
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(ProjectStore), missing.ServiceType);
        var site = Assert.Single(missing.Steps);
        Assert.Equal(typeof(Projects.GetById), site.StepType);
        Assert.Equal(new SourceLocation("Steps.cs", 8, 41), site.Location);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public void Inspection_Should_UseClrNames_When_AServiceTypeIsNestedAndGeneric()
    {
        // arrange
        var service = typeof(NestedService<int>);
        var plan = PlanNode.CallAsync<Unit, IStep<Unit>, Unit>(static (ref _, _) => throw new NotSupportedException(),
            contract: new() { Services = [service] });

        // act
        using var document = JsonDocument.Parse(PlanTools.ToJson(plan));
        var services = document.RootElement.GetProperty("contract").GetProperty("services");

        // assert
        Assert.Equal("Foam.Analyzers.Tests.LogicalPlanTests+NestedService`1[System.Int32]", services[0].GetString());
        Assert.Equal([$"Missing: {service}"], PlanTools.CheckServices(plan, static _ => false));
    }

    private sealed class NestedService<T>;

    private static string ReadExample(string example, string fileName)
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", example, fileName))
            .ReplaceLineEndings("\n");
}
