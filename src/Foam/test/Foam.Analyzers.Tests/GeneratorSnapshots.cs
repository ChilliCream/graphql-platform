using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using CookieCrumble;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

internal static class GeneratorSnapshots
{
    private static readonly JsonSerializerOptions s_options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    public static Snapshot GetSnapshot(
        this RunResult run,
        string? caseName = null,
        RunResult? previous = null,
        RunResult? reference = null,
        IEnumerable<Diagnostic>? diagnostics = null,
        string? contractType = null,
        bool includePreviousDiagnostics = false)
    {
        var snapshot = new Snapshot(postFix: caseName);
        if (reference is not null)
        {
            AddInputs(snapshot, reference.Input, $"Referenced input · {reference.Input.AssemblyName}");
            if (contractType is not null)
            {
                AddContract(snapshot, run.Input, contractType, "Referenced contract");
            }
        }

        if (previous is null)
        {
            AddInputs(snapshot, run.Input, "Input");
        }
        else
        {
            AddEditedInputs(snapshot, previous.Input, run.Input);
            AddChanges(snapshot, previous.Result, run.Result);
            if (contractType is not null)
            {
                AddContract(snapshot, previous.Output, contractType, "Generated contract (before)");
                AddContract(snapshot, run.Output, contractType, "Generated contract (after)");
            }

            if (includePreviousDiagnostics)
            {
                AddParserDiagnostics(snapshot, previous, "Source parser diagnostics (before)");
                AddDiagnostics(snapshot, previous.GeneratorDiagnostics, "Generator diagnostics (before)");
            }
        }

        AddParserDiagnostics(snapshot, run, "Source parser diagnostics");
        AddDiagnostics(snapshot, diagnostics ?? run.GeneratorDiagnostics, "Diagnostics");

        if (run.Result.GeneratedSources.IsEmpty)
        {
            snapshot.Add("No files generated.", "Output");
        }
        foreach (var file in run.Result.GeneratedSources.OrderBy(s => s.HintName, StringComparer.Ordinal))
        {
            snapshot.Add(file.SourceText.ToString(), $"Output · {file.HintName}", MarkdownLanguages.CSharp);
        }

        return snapshot;
    }

    private static void AddContract(Snapshot snapshot, Compilation compilation, string typeName, string title)
    {
        var type = compilation.GetTypeByMetadataName(typeName)!;
        var contract = type.GetAttributes().Single(attribute =>
            attribute.AttributeClass?.ToDisplayString() == typeof(StepContractAttribute).FullName);
        var heading = $"{title} · {typeName}";
        if (contract.ApplicationSyntaxReference is { } syntax)
        {
            snapshot.Add($"[{syntax.GetSyntax(TestContext.Current.CancellationToken)}]", heading,
                MarkdownLanguages.CSharp);
        }
        else
        {
            snapshot.Add(contract.ToString()!, heading);
        }
    }

    private static void AddParserDiagnostics(Snapshot snapshot, RunResult run, string title)
        => AddDiagnostics(snapshot, run.Input.GetParseDiagnostics(TestContext.Current.CancellationToken), title);

    private static void AddDiagnostics(Snapshot snapshot, IEnumerable<Diagnostic> diagnostics, string title)
    {
        var issues = diagnostics.ToArray();
        if (issues.Length > 0)
        {
            snapshot.Add(FormatDiagnostics(issues), title, MarkdownLanguages.Json);
        }
    }

    private static void AddInputs(Snapshot snapshot, Compilation input, string title)
    {
        foreach (var tree in input.SyntaxTrees.OrderBy(t => t.FilePath, StringComparer.Ordinal))
        {
            snapshot.Add(tree.GetText().ToString(), $"{title} · {tree.FilePath}", MarkdownLanguages.CSharp);
        }
    }

    private static void AddEditedInputs(Snapshot snapshot, Compilation before, Compilation after)
    {
        var original = before.SyntaxTrees.ToDictionary(t => t.FilePath, StringComparer.Ordinal);
        var current = after.SyntaxTrees.ToDictionary(t => t.FilePath, StringComparer.Ordinal);
        foreach (var path in original.Keys.Union(current.Keys).Order(StringComparer.Ordinal))
        {
            original.TryGetValue(path, out var oldTree);
            current.TryGetValue(path, out var newTree);
            if (oldTree is not null && newTree is not null && oldTree.GetText().ContentEquals(newTree.GetText()))
            {
                snapshot.Add(newTree.GetText().ToString(), $"Input · {path}", MarkdownLanguages.CSharp);
                continue;
            }

            if (oldTree is not null)
            {
                var label = newTree is null ? "removed" : "before";
                snapshot.Add(oldTree.GetText().ToString(), $"Input ({label}) · {path}", MarkdownLanguages.CSharp);
            }
            if (newTree is not null)
            {
                var label = oldTree is null ? "added" : "after";
                snapshot.Add(newTree.GetText().ToString(), $"Input ({label}) · {path}", MarkdownLanguages.CSharp);
            }
        }
    }

    private static string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics)
        => JsonSerializer.Serialize(
            diagnostics
                .OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
                .ThenBy(d => d.Location.SourceSpan.Start)
                .ThenBy(d => d.Id, StringComparer.Ordinal)
                .ThenBy(d => d.GetMessage(CultureInfo.InvariantCulture), StringComparer.Ordinal)
                .Select(d => new
                {
                    d.Id,
                    Title = d.Descriptor.Title.ToString(CultureInfo.InvariantCulture),
                    Severity = d.Severity.ToString(),
                    d.WarningLevel,
                    Location = d.Location.GetMappedLineSpan().ToString(),
                    MessageFormat = d.Descriptor.MessageFormat.ToString(CultureInfo.InvariantCulture),
                    Message = d.GetMessage(CultureInfo.InvariantCulture),
                    d.Descriptor.Category,
                    d.Descriptor.CustomTags,
                    AdditionalLocations = d.AdditionalLocations.Select(l => l.GetMappedLineSpan().ToString()),
                    Properties = new SortedDictionary<string, string?>(d.Properties, StringComparer.Ordinal)
                }),
            s_options);

    private static void AddChanges(Snapshot snapshot, GeneratorRunResult before, GeneratorRunResult after)
    {
        var stages = after.TrackedSteps
            .Where(s => s.Key.StartsWith("Foam.", StringComparison.Ordinal))
            .OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s =>
            {
                var reasons = s.Value.SelectMany(step => step.Outputs)
                    .GroupBy(output => output.Reason)
                    .OrderBy(group => group.Key)
                    .Select(group => $"{group.Key} {group.Count()}");
                return $"{s.Key}: {string.Join(", ", reasons)}";
            });
        snapshot.Add(string.Join("\n", stages), "Incremental Steps (second run)");

        var original = before.GeneratedSources.ToDictionary(s => s.HintName, s => s.SourceText);
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in after.GeneratedSources)
        {
            files[file.HintName] = !original.Remove(file.HintName, out var source)
                ? "Added"
                : source.ContentEquals(file.SourceText) ? "Unchanged" : "Modified";
        }
        foreach (var removed in original.Keys)
        {
            files.Add(removed, "Removed");
        }
        snapshot.Add(string.Join("\n", files.Select(f => $"{f.Value} {f.Key}")), "Generated Files (second run)");
    }
}
