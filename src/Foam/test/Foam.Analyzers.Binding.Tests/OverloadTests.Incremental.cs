using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class OverloadTests
{
    [Fact]
    public async Task Link_Should_EqualAFreshBuild_When_TheOverloadsAreEdited()
    {
        const string imports =
            "using static A.SExtensions;\nusing static B.SExtensions;\nusing static Unused.SExtensions;\n";
        const string relay = "namespace M; [Step] public sealed partial record Relay(Project V)";
        const string usings = "using Foam;\nusing Model;\n" + imports;
        const string empty =
            "namespace A { public static partial class SExtensions; }\n"
            + "namespace B { public static partial class SExtensions; }\n"
            + "namespace Unused { public static partial class SExtensions; }";
        var test = new CompilationTest(OverloadObservation.Model);
        test.Add(empty, "Empty.cs");
        test.Add(DeclareLoad("A", "Entity V"), "A.cs");
        test.Add(
            DeclareCaller("from a in Load(Project) from b in new M.Relay(Project) select a + b", "string", imports),
            "Caller.cs");
        test.Add($"{usings}{relay} {{ private IStep<string> Execute() => Load(V); }}", "Relay.cs");
        await CheckAsync("one step", "A.S.Load");

        test.Add(DeclareLoad("B", "Project V"), "B.cs");
        await CheckAsync("add a better overload", "B.S.Load");

        test.Replace("B.cs", DeclareLoad("B", "Initiative V"));
        await CheckAsync("change its input type", "A.S.Load");

        test.Replace("B.cs", DeclareLoad("B", "IReadable V"));
        await CheckAsync("change its input type to one that ties", null, "FOAM202, FOAM202");

        test.Replace("A.cs", DeclareLoad("A", "object V"));
        await CheckAsync("make the other one worse", "B.S.Load");

        test.Replace(
            "B.cs",
            DeclareLoad("B", "IReadable V", body: "Flow.Ok(1)").Replace("<string>", "<int>", StringComparison.Ordinal));
        var (changed, _) = await CheckEqualsFreshAsync("change the value of the chosen step");
        Assert.Equal(("B.S.Load, M.Relay", "-"), (changed.Foam, changed.FoamDiagnostics));

        test.Replace("B.cs", DeclareLoad("B", "IReadable V"));
        await CheckAsync("change the value back", "B.S.Load");

        test.Replace("A.cs", DeclareLoad("A", "Project V", name: "Other"));
        await CheckAsync("rename the other one", "B.S.Load");

        test.Replace("A.cs", DeclareLoad("A", "Project V"));
        await CheckAsync("name it back", "A.S.Load");

        test.Replace("A.cs", DeclareLoad("Q", "Project V"));
        await CheckAsync("move it to a namespace that is not imported", "B.S.Load");

        test.Replace("A.cs", DeclareLoad("A", "Project V"));
        test.Remove("B.cs");
        test.Add(DeclareLoad("B", "IReadable V"), "C.cs");
        await CheckAsync("move an overload to another file", "A.S.Load");

        // The declaration stays the same, but the step has no factory anymore.
        test.Replace("A.cs", DeclareLoad("A", "Project V", body: "Flow.Error(1 switch { _ => new object() })"));
        await CheckEqualsFreshAsync("break the body of the chosen step");

        test.Replace(
            "A.cs",
            "using Foam; using Model; namespace A; public static partial class S { [Step] public sealed partial record Load(Project V); }");
        await CheckEqualsFreshAsync("remove Execute of the chosen step");

        test.Replace("A.cs", DeclareLoad("A", "Project V", body: "Flow.Error(new Missing())"));
        await CheckAsync("repair the body with a new error", "A.S.Load");

        test.Replace("Relay.cs", $"{usings}{relay} {{ private IStep<string> Execute() => Load((IReadable)V); }}");
        await CheckAsync("change the argument in one caller", "A.S.Load", relay: "B.S.Load");

        test.Remove("A.cs");
        await CheckAsync("remove the chosen overload", "B.S.Load");

        async Task CheckAsync(string edit, string? chosen, string diagnostics = "-", string? relay = null)
        {
            var (caller, other) = await CheckEqualsFreshAsync(edit);
            Assert.Equal(
                (edit, diagnostics, chosen is null ? "M.Relay" : chosen + ", M.Relay", relay ?? chosen ?? "-"),
                (edit, caller.FoamDiagnostics, caller.Foam, other.Foam));
        }

        async Task<(OverloadObservation Caller, OverloadObservation Relay)> CheckEqualsFreshAsync(string edit)
        {
            var fork = test.Fork();
            var edited = test.Run(allowAuthoredErrors: true);
            var fresh = test.RunFresh();
            Assert.Equal(ReadFiles(fresh), ReadFiles(edited));
            Assert.Equal(
                fresh.GeneratorDiagnostics.Select(static item => item.ToString()),
                edited.GeneratorDiagnostics.Select(static item => item.ToString()));
            var caller = await OverloadObservation.ReadAsync(fork);
            var token = TestContext.Current.CancellationToken;
            var tree = edited.Output.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs");
            var creation = tree.GetRoot(token)
                .DescendantNodes()
                .OfType<ObjectCreationExpressionSyntax>()
                .Single(static creation => creation.Type.ToString() == "M.Relay");
            var constructor =
                Assert.IsType<IMethodSymbol>(
                    edited.Output.GetSemanticModel(tree).GetSymbolInfo(creation, token).Symbol,
                    exactMatch: false);
            caller = caller with
            {
                CSharp =
                    (caller.CSharp == OverloadObservation.None ? "" : caller.CSharp + ", ")
                    + constructor.ContainingType.ToDisplayString()
            };
            var other = await OverloadObservation.ReadAsync(test.Fork(), "M.Relay");
            Assert.False(caller.HasSilentDifference || other.HasSilentDifference, $"{edit}: {caller} / {other}");
            return (caller, other);
        }

        static IEnumerable<(string Name, string Source)> ReadFiles(RunResult run)
            => run.Result.GeneratedSources.Select(static file => (file.HintName, file.SourceText.ToString()));
    }

    private static string DeclareLoad(string ns, string inputs, string name = "Load", string? body = null)
        => $$"""
            using Foam;
            using Model;
            namespace {{ns}};
            public static partial class S
            {
                [Step] public sealed partial record {{name}}({{inputs}})
                {
                    private Result<string> Execute() => {{body ?? $"Flow.Ok(Ran.Add(\"{ns}.S.{name}\", \"\"))"}};
                }
            }
            """;
}
