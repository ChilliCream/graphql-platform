using System.Runtime.Loader;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedPrivateConditionTests
{
    [Fact]
    public void Explain_Should_ShowInputConditions_When_TheReferencedConditionIsPrivate()
    {
        // arrange
        var library = Library("private");
        var test = Caller(
            Reference(library, metadata: true),
            """
            from client in new Clients.Find(Id)
            from check in Clients.Check(client)
            select Ops.Write(Clients.Change.Delete(client))
            """,
            withImplementationOutput: true);

        // act
        var (lines, contracts) = ReadPlan(test, library);

        // assert
        Assert.Equal(
            ["establishes: MayDelete on client", "requires: MayDelete on client"],
            lines.Where(static line => line.Contains("MayDelete", StringComparison.Ordinal)));
        Assert.Equal(["global::Shop.Clients.MayDelete"], Assert.Single(contracts["Check"].InputConditions).Ensures);
        Assert.Equal(["global::Shop.Clients.MayDelete"], Assert.Single(contracts["Delete"].InputConditions).Requires);
    }

    [Fact]
    public void Explain_Should_ShowScopeAndResultConditions_When_TheReferencedConditionsAreInternal()
    {
        // arrange
        var library = InternalLibrary(grouped: false, friend: false, "Hidden");
        var test = InternalConsumer(
            library,
            "reference",
            """
            new Lib.Find(Id)
                .Then(id => new Lib.Save(id))
                .Then(_ => new Lib.InScope<int>(new Lib.SaveScoped(Id)))
            """);

        // act
        var (lines, contracts) = ReadPlan(test, library);

        // assert
        Assert.Equal(
            [
                "establishes: Hidden on the result",
                "requires: Hidden on Id",
                "needs in scope: HiddenScope",
                "with HiddenScope in scope"
            ],
            lines.Where(static line => line.Contains("Hidden", StringComparison.Ordinal)));
        Assert.Equal(["global::Lib.Hidden"], contracts["Find"].EnsuresResult);
        Assert.Equal(["global::Lib.HiddenScope"], contracts["SaveScoped"].RequiresScope);
        Assert.Equal(["global::Lib.HiddenScope"], contracts["InScope`1"].ProvidesResources);
    }

    private static (IEnumerable<string> Lines, Dictionary<string, CallContract> Contracts) ReadPlan(
        CompilationTest test,
        RunResult library)
    {
        test.Add(
            """
            using Foam;
            namespace App;

            public static class Inspect
            {
                public static string Explain() => Run.Plan.Explain();
                public static PlanNode ReadRoot() => Run.Plan.Root;
            }
            """,
            "Inspect.cs");
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(ReferencedPrivateConditionTests), isCollectible: true);
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType("App.Inspect", throwOnError: true)!;
            var text = (string)probe.GetMethod("Explain")!.Invoke(null, null)!;
            var visitor = new ContractVisitor();
            visitor.Visit((PlanNode)probe.GetMethod("ReadRoot")!.Invoke(null, null)!);
            return (text.Split('\n').Select(static line => line.Trim()), visitor.Contracts);
        }
        finally
        {
            context.Unload();
        }
    }

    private sealed class ContractVisitor : PlanVisitor
    {
        public Dictionary<string, CallContract> Contracts { get; } = [];

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            if (node.Contract is { } contract)
            {
                Contracts[typeof(TStep).Name] = contract;
            }

            return base.VisitCall(node);
        }
    }
}
