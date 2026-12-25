using System.Collections;
using System.Diagnostics;
using Foam.Analyzers.Tests;
using Foam.ScaleTests;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

var nullableShapes = ComputedValues.GetNullableShapes(args);
var computed = args.Contains("--computed") || nullableShapes != NullableComputedShape.None;
if (computed && (args.Contains("--runtime") || args.Contains("--history") || args.Contains("--discovery")
    || args.Contains("--deep") || args.Contains("--baseline")))
{
    throw new ArgumentException("Use --computed or --computed-nullable with the standard workload or --cache-comparison.");
}

if (args.Contains("--runtime"))
{
    await RuntimeMeasurements.RunAsync();
    return;
}

var count = args.Length == 0 ? 20_000 : int.Parse(args[0]);
if (Array.IndexOf(args, "--overloads") is >= 0 and var overloads)
{
    OverloadMeasurements.Run(count, int.Parse(args[overloads + 1]));
    return;
}
if (args.Contains("--inferred-calls"))
{
    InferredCallMeasurements.Run(count, args.Contains("--track"), args.Contains("--verify"));
    return;
}
if (args.Contains("--cache-comparison"))
{
    var mode = args.Contains("--track") ? CacheComparisonMode.Track
        : args.Contains("--verify") ? CacheComparisonMode.Verify : CacheComparisonMode.Measure;
    CacheComparison.Run(count, mode, computed, nullableShapes);
    return;
}
if (args.Contains("--history"))
{
    EditHistoryMeasurements.Run(count);
    return;
}
if (args.Contains("--discovery"))
{
    DiscoveryMeasurements.Run(count, args.Contains("--one-per-file") ? 1 : 20);
    return;
}
var baseline = args.Contains("--baseline");
var emit = args.Contains("--emit") && !baseline;
var verify = (emit || args.Contains("--compile")) && !baseline;
var single = args.Contains("--single-namespace");
var track = args.Contains("--track");
var deep = args.Contains("--deep");
var callers = args.Contains("--callers");
var reusableCaller = args.Contains("--reusable-caller");
if (reusableCaller && !callers)
{
    throw new ArgumentException("Use --reusable-caller with --callers.");
}
if (callers && (deep || single || baseline))
{
    throw new ArgumentException("Use --callers with the standard mix and namespace layout.");
}
var compilation = CompilerWorkload.Create(count, args.Contains("--one-per-file") ? 1 : 20, single, deep, callers,
    reusableCaller);
if (computed)
{
    compilation = ComputedValues.Apply(compilation, count, nullableShapes);
}
GeneratorDriver CreateDriver() => CompilerWorkload.CreateDriver(baseline ? new DiscoveryBaseline() : null, track);
var driver = CreateDriver();
Dictionary<string, SourceText>? previous = null;
HashSet<object> previousBindings = [with(ReferenceEqualityComparer.Instance)];
IReadOnlySet<string> noChanges = new HashSet<string>(StringComparer.Ordinal);
Console.WriteLine($"{count:N0} records, {compilation.SyntaxTrees.Length} input files, .NET {Environment.Version}, {Environment.ProcessorCount} CPUs");
var output = Run("Cold", null);
if (verify)
{
    var allocated = GC.GetTotalAllocatedBytes();
    var clock = Stopwatch.StartNew();
    var diagnostics = output.GetDiagnostics();
    if (nullableShapes != NullableComputedShape.None)
    {
        ComputedValues.ExplainMissingNullableInference(diagnostics);
    }
    CompilerWorkload.Check(diagnostics);
    Report("Compiler diagnostics", clock, allocated);
    allocated = GC.GetTotalAllocatedBytes();
    clock.Restart();
    CompilerWorkload.Check(await output.WithAnalyzers(FoamAnalyzerSet.All).GetAnalyzerDiagnosticsAsync());
    Report("Usage analyzer", clock, allocated);
    if (emit)
    {
        allocated = GC.GetTotalAllocatedBytes();
        clock.Restart();
        var binary = output.Emit(Stream.Null);
        Report("Assembly emission", clock, allocated);
        CompilerWorkload.Check(binary.Diagnostics);
        if (!binary.Success)
        {
            throw new InvalidOperationException("Assembly emission failed.");
        }
    }
}

Edit(EditKind.Unrelated, "Unrelated", noChanges);
Edit(EditKind.LeafBody, "Leaf body", noChanges);
if (callers)
{
    var privateSteps = reusableCaller ? new[] { "Load0", "Load8", "Read9" } : ["Load0", "Read9"];
    EditContract(EditKind.PrivateContract, "One caller", "Missing0", "Changed0", privateSteps,
        expectedRootWork: 1, expectedReusableBindings: reusableCaller ? 1 : 0);
    var sharedSteps = Enumerable.Range(0, count / 10).Select(i => $"Read{i * 10 + 9}").Append("Load1");
    EditContract(EditKind.SharedContract, "All roots", "Missing1", "Changed1", sharedSteps, count / 10, 0);
}
else if (baseline)
{
    Edit(EditKind.LeafContract, "Leaf contract", noChanges);
}
else
{
    var affectedSteps = deep
        ? Enumerable.Range(0, count).Select(i => $"Load{i}")
        : ["Load0", "Load8", "Read9"];
    EditContract(EditKind.LeafContract, "Leaf contract", "Missing0", "Gone0", affectedSteps, null, null);
}

if (args.Contains("--signature"))
{
    Edit(EditKind.Signature, "Signature", noChanges);
}

if (!baseline)
{
    var fresh = CreateDriver().RunGenerators(compilation).GetRunResult();
    CompilerWorkload.Check(fresh.Diagnostics);
    var sources = fresh.Results.Single().GeneratedSources;
    if (sources.Length != previous!.Count || sources.Any(f => !previous[f.HintName].ContentEquals(f.SourceText)))
    {
        throw new InvalidOperationException("A clean run and the edited compilation produced different source.");
    }
    Console.WriteLine($"All {sources.Length} files match a clean run.");
}

void EditContract(
    EditKind edit,
    string label,
    string before,
    string after,
    IEnumerable<string> expectedSteps,
    int? expectedRootWork,
    int? expectedReusableBindings)
{
    var ns = single || deep ? "AllSteps" : "Area0";
    var steps = expectedSteps.Order(StringComparer.Ordinal).ToArray();
    var affected = FindContractFiles($"global::{ns}.{before}", steps);
    Edit(edit, label, affected, expectedRootWork, expectedReusableBindings);
    if (!affected.SetEquals(FindContractFiles($"global::{ns}.{after}", steps)))
    {
        throw new InvalidOperationException($"{label} changed the set of files advertising the edited contract.");
    }
}

HashSet<string> FindContractFiles(string errorType, string[] expectedSteps)
{
    var steps = new List<string>();
    var files = new HashSet<string>(StringComparer.Ordinal);
    foreach (var source in driver.GetRunResult().Results.Single().GeneratedSources)
    {
        var records = source.SyntaxTree.GetRoot()
            .DescendantNodes(static node => node is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .OfType<RecordDeclarationSyntax>();
        foreach (var record in records)
        {
            var hasError = record.AttributeLists.SelectMany(list => list.Attributes)
                .Any(attribute => attribute.Name.ToString() == "global::Foam.StepContractAttribute"
                    && attribute.DescendantNodes().OfType<TypeOfExpressionSyntax>()
                        .Any(type => type.Type.ToString() == errorType));
            if (hasError)
            {
                steps.Add(record.Identifier.ValueText);
                files.Add(source.HintName);
            }
        }
    }
    foreach (var source in driver.GetRunResult().Results.Single().GeneratedSources)
    {
        if (source.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal)
            && source.SyntaxTree.GetRoot().DescendantNodes().OfType<ArgumentSyntax>().Any(argument =>
                argument.NameColon?.Name.Identifier.ValueText == "declaredErrors"
                && argument.Expression.DescendantNodesAndSelf().OfType<TypeOfExpressionSyntax>()
                    .Any(type => type.Type.ToString() == errorType)))
        {
            files.Add(source.HintName);
        }
    }
    steps.Sort(StringComparer.Ordinal);
    if (!steps.SequenceEqual(expectedSteps, StringComparer.Ordinal))
    {
        throw new InvalidOperationException($"The {errorType} contract was present on {steps.Count} steps, "
            + $"expected {expectedSteps.Length}. Missing: {string.Join(", ", expectedSteps.Except(steps).Take(5))}. "
            + $"Unexpected: {string.Join(", ", steps.Except(expectedSteps).Take(5))}.");
    }
    return files;
}

void Edit(
    EditKind edit,
    string label,
    IReadOnlySet<string> expectedChanges,
    int? expectedRootWork = null,
    int? expectedReusableBindings = 0)
{
    compilation = CompilerWorkload.Edit(compilation, edit);
    Run(label, expectedChanges, expectedRootWork, expectedReusableBindings);
}

Compilation Run(
    string name,
    IReadOnlySet<string>? expectedChanges,
    int? expectedRootWork = null,
    int? expectedReusableBindings = null)
{
    var bytes = GC.GetTotalAllocatedBytes();
    var clock = Stopwatch.StartNew();
    driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var result, out var diagnostics);
    clock.Stop();
    var allocated = GC.GetTotalAllocatedBytes() - bytes;
    CompilerWorkload.Check(diagnostics);
    var run = driver.GetRunResult();
    if (run.GeneratedTrees.Length == 0)
    {
        throw new InvalidOperationException($"No files generated for {count} records.");
    }
    var files = run.Results.Single().GeneratedSources.ToDictionary(f => f.HintName, f => f.SourceText);
    var changed = previous is null
        ? files.Keys.ToArray()
        : files.Where(f => !previous.TryGetValue(f.Key, out var old) || !old.ContentEquals(f.Value))
            .Select(f => f.Key).ToArray();
    if (expectedChanges is not null && (!expectedChanges.SetEquals(changed) || previous!.Count != files.Count))
    {
        throw new InvalidOperationException($"{name} changed {changed.Length} files, expected {expectedChanges.Count}. "
            + $"Missing: {string.Join(", ", expectedChanges.Except(changed).Take(5))}. "
            + $"Unexpected: {string.Join(", ", changed.Except(expectedChanges).Take(5))}.");
    }
    previous = files;
    Console.WriteLine($"{name,-16} {clock.Elapsed.TotalMilliseconds,9:N1} ms "
        + $"{allocated / 1048576d,9:N1} MiB allocated  {changed.Length}/{files.Count} changed");
    if (track)
    {
        var stages = run.Results.Single().TrackedSteps;
        if (!baseline)
        {
            var bindings = (IEnumerable)stages["Foam.Dependencies"].Single().Outputs.Single().Value;
            var current = bindings.Cast<object>().ToHashSet(ReferenceEqualityComparer.Instance);
            if (expectedReusableBindings is { } expectedBindings)
            {
                var rebound = current.Count(plan => !previousBindings.Contains(plan));
                if (rebound != expectedBindings)
                {
                    throw new InvalidOperationException($"Rebound {rebound} reusable plans, expected {expectedBindings}.");
                }
                ExpectWork("Foam.Link", expectedBindings > 0 ? 1 : 0);
            }
            previousBindings = current;
        }
        if (expectedRootWork is { } expectedCount)
        {
            ExpectWork("Foam.Bind.Root", expectedCount);
            ExpectWork("Foam.Analyze.Root", expectedCount);
        }
        foreach (var stage in stages.Where(x => x.Key.StartsWith("Foam.", StringComparison.Ordinal)).OrderBy(x => x.Key))
        {
            var changes = stage.Value.SelectMany(s => s.Outputs)
                .GroupBy(o => o.Reason)
                .Select(g => $"{g.Key}={g.Count()}");
            Console.WriteLine($"  {stage.Key,-22} {string.Join(", ", changes)}");
        }
        void ExpectWork(string stage, int expected)
        {
            var actual = stages.TryGetValue(stage, out var entries)
                ? entries.SelectMany(step => step.Outputs).Count(output => output.Reason != IncrementalStepRunReason.Cached)
                : 0;
            if (actual != expected)
            {
                throw new InvalidOperationException($"{stage} ran for {actual} outputs, expected {expected}.");
            }
        }
    }
    return result;
}

static void Report(string phase, Stopwatch clock, long startBytes)
{
    clock.Stop();
    Console.WriteLine($"{phase,-20} {clock.Elapsed.TotalMilliseconds,9:N1} ms "
        + $"{(GC.GetTotalAllocatedBytes() - startBytes) / 1048576d,9:N1} MiB allocated");
}
