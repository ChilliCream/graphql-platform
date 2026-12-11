using System.Globalization;
using System.Runtime.CompilerServices;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Types;

namespace HotChocolate.Fusion.Planning.Search;

public sealed class PlannerSearchTests(ITestOutputHelper output) : FusionTestBase
{
    internal const int SeedCount = 1_000;
    private const int FastExpansionLimit = 5_000;
    private const int FuzzExpansionLimit = 2_000_000;
    private const string Header = "seed\tcomposed\tplanned\toperations\tdepth\trepeated_lookups\texpanded_nodes";
    private static readonly string s_baselinePath = GetBaselinePath();

    [Fact]
    public void Fuzz_Should_MatchBaseline_When_PlannerIsUnchanged()
    {
        // arrange
        var options = new OperationPlannerOptions { MaxExpandedNodes = FuzzExpansionLimit };
        var writeBaseline = Environment.GetEnvironmentVariable("PLANNER_BASELINE_WRITE") == "1";

        // act
        if (writeBaseline)
        {
            WriteBaseline(options);
        }

        // assert
        AssertNoWorseThanBaseline(options);
    }

    [Fact]
    public void Fuzz_Should_NotExceedBaseline_When_CostingKeptSteps()
    {
        // arrange
        var options = KeptStepCostTests.CreateOptions();

        // act and assert
        AssertNoWorseThanBaseline(options);
    }

    [Fact]
    public void Fuzz_Should_ReachSameKeptCost_When_UsingTheCoverBound()
    {
        // arrange
        var full = Environment.GetEnvironmentVariable("PLANNER_FUZZ_FULL") == "1";
        var seeds = GetBaselineSeeds(full ? int.MaxValue : FastExpansionLimit).ToArray();
        var bounded = KeptStepCostTests.CreateOptions();
        var reference = KeptStepCostTests.CreateOptions();
        reference.DisableKeptStepCoverBound = true;
        var boundedExpansions = 0L;
        var referenceExpansions = 0L;
        var failures = new List<string>();

        // act
        foreach (var seed in seeds)
        {
            var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
            var schema = ComposeSchema(schemas);
            var (expectedPlan, expected) = DependencyDepthTests.PlanWithCost(schema, operation, reference);
            var (actualPlan, actual) = DependencyDepthTests.PlanWithCost(schema, operation, bounded);
            referenceExpansions += expectedPlan.ExpandedNodes;
            boundedExpansions += actualPlan.ExpandedNodes;
            if (!expected.PathCost.Equals(actual.PathCost))
            {
                failures.Add($"Seed {seed}: kept cost {expected.PathCost:R} -> {actual.PathCost:R}.");
            }
        }

        // assert
        output.WriteLine($"Compared winning kept costs for {seeds.Length} seeds: "
            + $"expanded nodes {referenceExpansions} -> {boundedExpansions}.");
        Assert.NotEmpty(seeds);
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    internal void AssertNoWorseThanBaseline(OperationPlannerOptions options)
    {
        var lines = File.ReadAllLines(s_baselinePath);
        Assert.Equal(Header, lines[0]);
        Assert.Equal(SeedCount, lines.Length - 1);
        var full = Environment.GetEnvironmentVariable("PLANNER_FUZZ_FULL") == "1";
        var failures = new List<string>();
        var increasedExpansions = new List<int>();
        var completed = 0;
        var baselineTotal = 0L;
        var actualTotal = 0L;

        for (var seed = 0; seed < SeedCount; seed++)
        {
            var baseline = BaselineRow.Parse(lines[seed + 1], seed);
            if (!baseline.Composed || !baseline.Planned || (!full && baseline.ExpandedNodes > FastExpansionLimit))
            {
                continue;
            }

            var actual = RunSeed(seed, options, out var error);
            if (!actual.Planned)
            {
                failures.Add($"Seed {seed} failed to {(actual.Composed ? "plan" : "compose")}: {error}");
                continue;
            }

            var expectedMeasures = baseline.Measures;
            var actualMeasures = actual.Measures;
            if (actualMeasures.Operations > expectedMeasures.Operations
                || actualMeasures.Depth > expectedMeasures.Depth
                || actualMeasures.RepeatedLookups > expectedMeasures.RepeatedLookups)
            {
                failures.Add($"Seed {seed}: {expectedMeasures} -> {actualMeasures}");
            }

            if (actual.ExpandedNodes > baseline.ExpandedNodes)
            {
                increasedExpansions.Add(seed);
            }

            completed++;
            baselineTotal += baseline.ExpandedNodes;
            actualTotal += actual.ExpandedNodes;
        }

        if (actualTotal > baselineTotal)
        {
            failures.Add($"Expanded nodes: {baselineTotal} -> {actualTotal}; increased seeds: "
                + string.Join(", ", increasedExpansions));
        }

        output.WriteLine($"Compared {completed} finished plans: expanded nodes {baselineTotal} -> {actualTotal}.");
        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Shapes_Should_ReportExpandedNodes()
    {
        // arrange
        (string Name, Func<int, (string[] Schemas, string Operation)> Build)[] shapes =
        [
            ("Independent", PlannerShapes.Independent),
            ("Shareable", PlannerShapes.Shareable),
            ("Nested", PlannerShapes.Nested),
            ("With requirement", PlannerShapes.WithRequirement),
            ("With alternate key", PlannerShapes.WithAlternateKey),
            ("With shared field", PlannerShapes.WithSharedField)
        ];
        int[] sizes = [4, 6, 8];
        var minimumExpandedNodes = int.MaxValue;

        // act
        foreach (var (name, build) in shapes)
        {
            foreach (var count in sizes)
            {
                var (schemas, operation) = build(count);
                var plan = PlanOperation(ComposeSchema(schemas), operation);
                output.WriteLine($"{name}, N = {count}: {plan.ExpandedNodes} expanded nodes");
                minimumExpandedNodes = Math.Min(minimumExpandedNodes, plan.ExpandedNodes);
            }
        }

        // assert
        Assert.True(minimumExpandedNodes > 0);
    }

    internal static IEnumerable<int> GetBaselineSeeds(int expansionLimit)
    {
        var lines = File.ReadAllLines(s_baselinePath);
        for (var seed = 0; seed < SeedCount; seed++)
        {
            var baseline = BaselineRow.Parse(lines[seed + 1], seed);
            if (baseline.Composed && baseline.Planned && baseline.ExpandedNodes <= expansionLimit)
            {
                yield return seed;
            }
        }
    }

    private void WriteBaseline(OperationPlannerOptions options)
    {
        var lines = new string[SeedCount + 1];
        lines[0] = Header;
        var planned = 0;
        var expandedNodes = 0L;

        for (var seed = 0; seed < SeedCount; seed++)
        {
            var row = RunSeed(seed, options, out _);
            lines[seed + 1] = row.ToTsv(seed);
            planned += row.Planned ? 1 : 0;
            expandedNodes += row.ExpandedNodes;
        }

        output.WriteLine($"Baseline: {planned}/{SeedCount} planned; {expandedNodes} expanded nodes.");
        Assert.True(planned >= 700, $"Only {planned}/{SeedCount} seeds planned.");
        File.WriteAllText(s_baselinePath, string.Join('\n', lines) + '\n');
    }

    private static BaselineRow RunSeed(int seed, OperationPlannerOptions options, out string? error)
    {
        var (schemas, operation) = PlannerFuzzGenerator.Generate(seed);
        FusionSchemaDefinition schema;
        try
        {
            schema = ComposeSchema(schemas);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return default;
        }

        OperationPlan plan;
        try
        {
            plan = PlanOperation(schema, operation, options);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return new BaselineRow(true, false, default, 0);
        }

        error = null;
        return new BaselineRow(true, true, PlanMeasures.Measure(plan), plan.ExpandedNodes);
    }

    private static string GetBaselinePath([CallerFilePath] string sourceFile = "")
        => System.IO.Path.Combine(System.IO.Path.GetDirectoryName(sourceFile)!, "__baseline__", "main.tsv");

    private readonly record struct BaselineRow(bool Composed, bool Planned, PlanMeasures Measures, int ExpandedNodes)
    {
        public static BaselineRow Parse(string line, int seed)
        {
            var fields = line.Split('\t');
            Assert.True(fields.Length == 7 && ParseInt(fields[0]) == seed, $"Invalid baseline row for seed {seed}.");
            return new BaselineRow(
                bool.Parse(fields[1]),
                bool.Parse(fields[2]),
                new PlanMeasures(ParseInt(fields[3]), ParseInt(fields[4]), ParseInt(fields[5])),
                ParseInt(fields[6]));

            static int ParseInt(string field) => int.Parse(field, CultureInfo.InvariantCulture);
        }

        public string ToTsv(int seed)
            => string.Create(CultureInfo.InvariantCulture,
                $"{seed}\t{Composed}\t{Planned}\t{Measures.Operations}\t{Measures.Depth}\t{Measures.RepeatedLookups}\t{ExpandedNodes}");
    }
}
