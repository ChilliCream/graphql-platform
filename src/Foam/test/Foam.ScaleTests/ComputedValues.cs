using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Foam.ScaleTests;

[Flags]
internal enum NullableComputedShape { None = 0, Let = 1, Map = 2, Select = 4, NonNullMap = 8, All = Let | Map | Select }

internal static partial class ComputedValues
{
    public static NullableComputedShape GetNullableShapes(string[] args)
    {
        var shapes = NullableComputedShape.None;
        foreach (var arg in args)
        {
            if (arg != "--computed-nullable" && !arg.StartsWith("--computed-nullable=", StringComparison.Ordinal))
            {
                continue;
            }
            if (shapes != NullableComputedShape.None)
            {
                throw new ArgumentException("Specify --computed-nullable only once.");
            }
            shapes = arg switch
            {
                "--computed-nullable" => NullableComputedShape.All,
                "--computed-nullable=let" => NullableComputedShape.Let,
                "--computed-nullable=map" => NullableComputedShape.Map,
                "--computed-nullable=map-nonnull" => NullableComputedShape.NonNullMap,
                "--computed-nullable=select" => NullableComputedShape.Select,
                _ => throw new ArgumentException("Use --computed-nullable[=let|map|map-nonnull|select].")
            };
        }
        return shapes;
    }

    public static void ExplainMissingNullableInference(ImmutableArray<Diagnostic> diagnostics)
    {
        if (!diagnostics.IsEmpty && diagnostics.All(d => d.Id == "CS8603"))
        {
            Console.Error.WriteLine("--computed-nullable: compilation reports CS8603; these shapes need a generator that keeps the nullable annotations of computed values.");
            Environment.Exit(1);
        }
    }

    public static CSharpCompilation Apply(CSharpCompilation input, int count, NullableComputedShape nullableShapes)
    {
        var output = input;
        var compositions = 0;
        var rewritten = 0;
        var nullableCounts = new int[6];
        var useNonNullMap = nullableShapes == NullableComputedShape.NonNullMap;
        var nonNullMaps = 0;
        foreach (var tree in input.SyntaxTrees)
        {
            var text = tree.GetText();
            var changes = new List<TextChange>();
            foreach (Match match in Composition().Matches(text.ToString()))
            {
                // Start at Read9 so the existing CompositionBody edit still hits the same root.
                if (compositions++ % 5 == 1)
                {
                    var shape = rewritten++ % 6;
                    var nullableShape = shape switch
                    {
                        1 => NullableComputedShape.Select,
                        3 => NullableComputedShape.Let,
                        5 => NullableComputedShape.Map,
                        _ => NullableComputedShape.None
                    };
                    var useNullable = (nullableShapes & nullableShape) != 0;
                    if (useNullable)
                    {
                        nullableCounts[shape]++;
                    }
                    var nonNullMap = useNonNullMap && shape == 5;
                    if (nonNullMap)
                    {
                        nonNullMaps++;
                    }
                    changes.Add(new TextChange(new TextSpan(match.Index, match.Length), Rewrite(match, shape, useNullable, nonNullMap)));
                }
            }
            if (changes.Count > 0)
            {
                output = output.ReplaceSyntaxTree(tree, tree.WithChangedText(text.WithChanges(changes)));
            }
        }

        var expected = 2 * (count / 10) + (count % 10 == 9 ? 1 : 0);
        if (compositions != expected)
        {
            throw new InvalidOperationException($"Found {compositions} compositions, expected {expected}.");
        }
        Console.WriteLine($"Computed values: {rewritten:N0} compositions, {2 * rewritten:N0} values");
        if (useNonNullMap)
        {
            Console.WriteLine($"Intermediate non-null reference values: {nonNullMaps:N0} Map");
        }
        else if (nullableShapes != NullableComputedShape.None)
        {
            Console.WriteLine($"Intermediate nullable values: {nullableCounts[3]:N0} let, {nullableCounts[5]:N0} Map, {nullableCounts[1]:N0} select");
        }
        return output.AddSyntaxTrees(CSharpSyntaxTree.ParseText("""
            namespace ScaleWorkload;

            internal static class Projections
            {
                internal static string? Label(int value) => value > 0 ? "positive" : null;
            }
            """, (CSharpParseOptions)input.SyntaxTrees[0].Options, "Projections.cs"));
    }

    private static string Rewrite(Match match, int shape, bool useNullable, bool nonNullMap)
    {
        var source = match.Groups["source"].Value;
        var next = match.Groups["next"].Value;
        var last = match.Groups["last"].Value;
        var methodTail = last.Length == 0 ? "" : $".Then(y => {last}(y))";
        var queryTail = last.Length == 0 ? "" : $"from z in {last}(y) ";
        var result = last.Length == 0 ? "y" : "z";
        const string label = "global::ScaleWorkload.Projections.Label";
        var (type, body) = shape switch
        {
            0 => ("int", $"{source}.Map(x => x + 2).Then(x => {next}(x)){methodTail}.Map(y => System.Math.Abs(y))"),
            1 when useNullable => ("int", $"(from x in {source} select {label}(x)).Then(s => {next}((s ?? \"\").Length)){methodTail}.Map(y => y + 2)"),
            1 => ("int", $"from x in {source} let pair = (x, x + 1) from y in {next}(pair.Item1 + pair.Item2) "
                + $"{queryTail}select {result} + 2"),
            // Matches alternate Load/Read and the stride is odd, so even rewritten indexes are Read roots.
            // Only those roots can return a nullable projection: no other records use them as inputs.
            2 => ("string?", $"{source}.Map(x => x + 2).Then(x => {next}(x)){methodTail}.Map(y => {label}(y))"),
            3 when useNullable => ("int", $"from x in {source} let s = {label}(x) from y in {next}(x + (s ?? \"\").Length) "
                + $"{queryTail}select {result} + 2"),
            3 => ("int", $"from x in {source} let s = {label}(x) ?? \"\" from y in {next}(x + s.Length) "
                + $"{queryTail}select {result} + 2"),
            4 => ("string?", $"from x in {source} let offset = x + 2 from y in {next}(offset) {queryTail}select {label}({result})"),
            5 when useNullable => ("int", $"{source}.Map(x => {label}(x)).Then(s => {next}((s ?? \"\").Length)){methodTail}.Map(y => y + 2)"),
            5 when nonNullMap => ("int", $"{source}.Map(x => {label}(x) ?? \"\").Then(s => {next}(s.Length)){methodTail}.Map(y => y + 2)"),
            _ => ("int", $"{source}.Map(x => (x, x + 1)).Then(pair => {next}(pair.Item1 + pair.Item2)){methodTail}.Map(y => y + 2)")
        };
        return $"private IStep<{type}> Execute() => {body};";
    }

    [GeneratedRegex(
        @"private IStep<int> Execute\(\) => (?<source>Load\d+\(Id\))"
        + @"\.Then\([xy] => (?<next>(?:Area0\.Steps\.)?Load\d+)\([xy]\)\)"
        + @"(?:\.Then\([xy] => (?<last>Area0\.Steps\.Load1)\([xy]\)\))?;",
        RegexOptions.CultureInvariant)]
    private static partial Regex Composition();
}
