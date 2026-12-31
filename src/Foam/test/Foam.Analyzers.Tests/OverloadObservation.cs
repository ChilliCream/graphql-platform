using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Three answers for the calls of one composition: the steps in Foam's plan, the factories that C# binds after
/// generation, and the steps that ran. Every step in a fixture reports itself through <c>Model.Ran</c>.
/// </summary>
internal sealed partial record OverloadObservation(
    string Foam,
    string CSharp,
    string Ran,
    string FoamDiagnostics,
    string CSharpErrors)
{
    public const string None = "-";

    public const string Model = """
        #nullable enable
        namespace Model
        {
            public interface IReadable;
            public interface IOwned;
            public record Entity(int Id);
            public record Project(int Id) : Entity(Id), IReadable, IOwned;
            public record SubProject(int Id) : Project(Id);
            public record Initiative(int Id) : Entity(Id), IReadable;
            public readonly record struct Money(int Amount);
            public enum Kind { First, Second }
            public sealed record Missing;
            public sealed class Lease : System.IDisposable { public void Dispose() { } }
            public static class Ran
            {
                public static readonly System.Collections.Generic.List<string> Steps = [];
                public static T Add<T>(string step, T value) { Steps.Add(step); return value; }
            }
        }
        """;

    /// <summary>
    /// Gets whether the plan, the compiler and the run differ although the build succeeds.
    /// </summary>
    public bool HasSilentDifference
        => FoamDiagnostics == None
        && CSharpErrors == None
        && (Foam != CSharp || Ran != None && Ran.Split(", ").Except(CSharp.Split(", ")).Any());

    public override string ToString()
        => $"plan: {Foam} | C#: {CSharp} | ran: {Ran} | Foam: {FoamDiagnostics} | compiler: {CSharpErrors}";

    /// <summary>
    /// Replaces the names of the overloads with their index.
    /// </summary>
    public OverloadObservation WithIndexes()
    {
        return this with { Foam = Write(Foam), CSharp = Write(CSharp), Ran = Write(Ran) };

        static string Write(string steps) => IndexedLoad().Replace(steps, "#$1");
    }

    [GeneratedRegex(@"N(\d+)(?:\.S)?\.Load")]
    private static partial Regex IndexedLoad();

    public static async Task<OverloadObservation> ReadAsync(
        CompilationTest test,
        string caller = "App.Caller",
        string? entry = null,
        RunResult? library = null,
        string runtime = "Foam.StepRuntime.Default",
        string plan = "Plan",
        bool includeSuccessValue = false)
    {
        var run = test.Run(allowAuthoredErrors: true);
        var cancellationToken = TestContext.Current.CancellationToken;
        var errors = run
            .Output.GetDiagnostics(cancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .Select(diagnostic =>
                diagnostic.Id + (run.Input.ContainsSyntaxTree(diagnostic.Location.SourceTree) ? "" : " (generated)")
            )
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();
        var issues = (await run.AnalyzeAsync())
            .Where(static diagnostic => diagnostic.Id.StartsWith("FOAM", StringComparison.Ordinal))
            .Select(static diagnostic => diagnostic.Id)
            .ToArray();
        var ran =
            errors.Length == 0 && issues.Length == 0 && entry is not null
                ? await RunAsync(run, caller, entry, library, runtime, plan, includeSuccessValue)
                : None;
        return new(
            Join(ReadPlan(run, caller)),
            Join(ReadBindings(run, caller, cancellationToken)),
            ran,
            Join(issues),
            Join(errors));
    }

    private static string Join(IEnumerable<string> values)
    {
        var text = string.Join(", ", values);
        return text.Length == 0 ? None : text;
    }

    private static IEnumerable<string> ReadPlan(RunResult run, string caller)
    {
        var displayName = caller.Replace('+', '.');
        var plans = run
            .Result.TrackedSteps.Where(static pair => pair.Key.EndsWith(".PlanNodeSemantics", StringComparison.Ordinal))
            .SelectMany(static pair => pair.Value)
            .SelectMany(static step => step.Outputs)
            .Select(static output => (ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo>)output.Value)
            .Where(input => input.Item1.Contract.DisplayName == displayName)
            .Select(static input => input.Item1.Plan!);
        var calls = new List<(TextSpan Site, string Step)>();
        foreach (var plan in plans)
        {
            Collect(plan);
        }
        return calls
            .Distinct()
            .OrderBy(static call => call.Site.Start)
            .ThenByDescending(static call => call.Site.Length)
            .Select(static call => call.Step);

        void Collect(PlanOperationInfo node)
        {
            if (node.Call is { } call)
            {
                // A continuation that is copied into several branches keeps its site.
                calls.Add((node.Site ?? default, Name(call.Step.DisplayName, call.Step.Arity)));
            }
            foreach (var child in node.FlowChildren)
            {
                Collect(child);
            }
        }
    }

    private static IEnumerable<string> ReadBindings(RunResult run, string caller, CancellationToken cancellationToken)
    {
        var execute = run.Output.GetTypeByMetadataName(caller)!.GetMembers("Execute").Single();
        var syntax = execute.DeclaringSyntaxReferences.Single().GetSyntax(cancellationToken);
        var model = run.Output.GetSemanticModel(syntax.SyntaxTree);
        var expressions = syntax
            .DescendantNodes()
            .OfType<ExpressionSyntax>()
            .Where(static node =>
                node is InvocationExpressionSyntax
                || node.Parent is ArgumentSyntax && node is SimpleNameSyntax or MemberAccessExpressionSyntax
            )
            .OrderBy(static node => node.SpanStart)
            .ThenByDescending(static node => node.Span.Length);
        foreach (var expression in expressions)
        {
            if (model.GetSymbolInfo(expression, cancellationToken).Symbol is IMethodSymbol method
                && (method.ReducedFrom ?? method)
                    .GetAttributes()
                    .Any(static attribute => attribute.AttributeClass?.Name == nameof(StepFactoryAttribute)))
            {
                var step = (INamedTypeSymbol)method.ReturnType.OriginalDefinition;
                var containingName =
                    step.ContainingType?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)
                    ?? step.ContainingNamespace.ToDisplayString();
                yield return Name(containingName + "." + step.Name, step.Arity);
            }
        }
    }

    private static string Name(string name, int arity) => arity == 0 ? name : name + "`" + arity;

    private static async Task<string> RunAsync(
        RunResult run,
        string caller,
        string entry,
        RunResult? library,
        string runtime,
        string plan,
        bool includeSuccessValue)
    {
        // This class is added after generation, so it takes no part in the choice.
        var success = includeSuccessValue ? """new[] { $"{result.Value}" }""" : "System.Array.Empty<string>()";
        var tree = CSharpSyntaxTree.ParseText(
            $$"""
            public static class OverloadEntry
            {
                public static async System.Threading.Tasks.Task<string[]> RunAsync()
                {
                    var step = {{entry}};
                    var runtime = {{runtime}};
                    var result = await runtime.RunAsync({{caller}}.{{plan}}, step, default);
                    return
                    [
                        .. Model.Ran.Steps,
                        .. result.IsOk ? {{success}} : [result.Error.Value.ToString()!]
                    ];
                }
            }
            """,
            (CSharpParseOptions)run.Output.SyntaxTrees[0].Options,
            cancellationToken: TestContext.Current.CancellationToken);
        var context = new AssemblyLoadContext(nameof(OverloadObservation), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(context, library.Output);
            }
            var type = Load(context, run.Output.AddSyntaxTrees(tree)).GetType("OverloadEntry", throwOnError: true)!;
            return Join(await (Task<string[]>)type.GetMethod("RunAsync")!.Invoke(null, null)!);
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, CSharpCompilation compilation)
    {
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
