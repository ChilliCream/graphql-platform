using System.Diagnostics;
using Foam.Analyzers;
using Foam.Workloads;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.ScaleTests;

/// <summary>
/// Compares independent levels of discovery on the same single-caller contract edit.
/// </summary>
internal static class DiscoveryMeasurements
{
    public static void Run(int records, int groupSize)
    {
        Console.WriteLine($"One caller, {records:N0} records, {groupSize} per file. Median of five edits after warmup.");
        Measure("Syntax", new Lookup(LookupKind.Syntax));
        Measure("Declared symbol", new Lookup(LookupKind.Symbol));
        Measure("Symbol and attributes", new Lookup(LookupKind.Attributes));
        Measure("Also read method members", new Lookup(LookupKind.Members));
        Measure("Also read signature", new Lookup(LookupKind.Signature));
        Measure("ForAttributeWithMetadataName", new DiscoveryBaseline());
        Measure("Foam", new FoamGenerator());

        void Measure(string name, IIncrementalGenerator generator)
        {
            var original = CompilerWorkload.Create(records, groupSize, compareCallers: true);
            var baseline = CompilerWorkload.CreateDriver(generator).RunGenerators(original);
            CompilerWorkload.Check(baseline.GetRunResult().Diagnostics);
            RunEdit();
            var samples = Enumerable.Range(0, 5).Select(_ => RunEdit()).ToArray();
            var elapsed = samples.Select(s => s.Elapsed).Order().ElementAt(2);
            var bytes = samples.Select(s => s.Bytes).Order().ElementAt(2);
            Console.WriteLine($"{name,-30} {elapsed,8:N1} ms  {bytes / 1048576d,8:N2} MiB");

            (double Elapsed, long Bytes) RunEdit()
            {
                var edited = CompilerWorkload.Edit(original, EditKind.PrivateContract);
                var allocated = GC.GetTotalAllocatedBytes(precise: true);
                var start = Stopwatch.GetTimestamp();
                var driver = baseline.RunGeneratorsAndUpdateCompilation(edited, out _, out var diagnostics);
                var duration = Stopwatch.GetElapsedTime(start);
                var bytes = GC.GetTotalAllocatedBytes(precise: true) - allocated;
                CompilerWorkload.Check(diagnostics);
                var sources = driver.GetRunResult().Results.Single().GeneratedSources;
                if (sources.IsEmpty || generator is Lookup && sources.Single().SourceText.ToString() != "// " + records)
                {
                    throw new InvalidOperationException($"Unexpected discovery result for {name}.");
                }
                return (duration.TotalMilliseconds, bytes);
            }
        }
    }

    private enum LookupKind { Syntax, Symbol, Attributes, Members, Signature }

    // The fixture has exactly one attribute on every participating record.
    // This deliberately narrow filter is a control, not a general step detector.
    private sealed class Lookup(LookupKind kind) : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var names = context.SyntaxProvider.CreateSyntaxProvider(
                static (node, _) => node is RecordDeclarationSyntax { AttributeLists.Count: > 0 },
                (input, ct) =>
                {
                    var record = (RecordDeclarationSyntax)input.Node;
                    if (kind == LookupKind.Syntax)
                    {
                        return record.Identifier.ValueText;
                    }
                    var symbol = input.SemanticModel.GetDeclaredSymbol(record, ct)!;
                    if (kind >= LookupKind.Attributes && symbol.GetAttributes().Single().AttributeClass?.Name
                        != "StepAttribute")
                    {
                        throw new InvalidOperationException("Unexpected record attribute.");
                    }
                    if (kind >= LookupKind.Members)
                    {
                        const string name = "Execute";
                        var method = (IMethodSymbol)symbol.GetMembers(name).Single();
                        if (kind == LookupKind.Signature)
                        {
                            _ = method.ReturnType.Name;
                            var parameter = record.ParameterList!.Parameters[0];
                            _ = input.SemanticModel.GetDeclaredSymbol(parameter, ct)!.Type.Name;
                        }
                    }
                    return symbol.Name;
                });
            context.RegisterSourceOutput(names.Collect(), static (output, matches) =>
                output.AddSource("Records.g.cs", "// " + matches.Length));
        }
    }
}
