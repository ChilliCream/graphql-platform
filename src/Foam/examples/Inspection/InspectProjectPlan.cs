using Foam;

namespace ProjectTracker.Inspection;

internal static class InspectProjectPlan
{
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        var plan = PreviewProject.Plan.Root;
        switch (args)
        {
            case ["json"]:
                output.WriteLine(PlanTools.ToJson(plan));
                return 0;
            case ["mermaid"]:
                output.Write(PlanTools.ToMermaid(plan));
                return 0;
            case []:
            case ["check"]:
                var registrations = new Dictionary<Type, Func<object>>
                {
                    [typeof(ProjectStore)] = static () => new ProjectStore()
                };
                var serviceMessages = PlanTools.CheckServices(plan, registrations.ContainsKey);
                foreach (var message in CheckPreview(plan).Concat(serviceMessages))
                {
                    output.WriteLine(message);
                }
                return 0;
            default:
                error.WriteLine("Usage: [json|mermaid|check]");
                return 2;
        }
    }

    // Application rule: each visible preview arm must handle ProjectNotFound.
    internal static IEnumerable<string> CheckPreview(PlanNode root)
    {
        if (root is not ConditionalNode<PreviewProject, Project> choice)
        {
            yield return "Unknown preview alternatives.";
            yield break;
        }

        foreach (var (name, arm) in new[] { ("True", choice.IfTrue), ("False", choice.IfFalse) })
        {
            var evidence = new PreviewErrors();
            evidence.Visit(arm);
            var site = $"{name} at {PlanTools.FormatSource(arm.Location)}";
            yield return evidence.HasProjectNotFound
                ? $"{site} can return ProjectNotFound."
                : evidence.HasUnknownErrors
                    ? $"{site} has incomplete error metadata."
                    : $"{site} passes the ProjectNotFound rule.";
        }
    }

    private sealed class PreviewErrors : PlanVisitor
    {
        public bool HasProjectNotFound { get; private set; }
        public bool HasUnknownErrors { get; private set; }

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
        {
            if (node.Contract is null)
            {
                HasUnknownErrors = true;
                return base.VisitCall(node);
            }

            // Read the linked step's contract, not the implementation of an error switch.
            HasProjectNotFound |= node.DeclaredErrors.Contains(typeof(ProjectNotFound));
            return node;
        }
    }
}
