using static Foam.Analyzers.Generators.PlanLowering;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    private const string NoInlining =
        "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]";
    private const string SiteContext = "global::Foam.StepContext context";

    public override string? VisitCall(CallNode node)
    {
        if (!node.HasCompiledForm)
        {
            return null;
        }

        var name = _name ?? CallName(node);
        var target = node.Target;
        var location = node.Call.MappedLocation;
        var create = Compute(node.Factory);
        CheckCancellation(_admission, _isPart ? location : null);
        if (target.FactoryMethod == "CallRecursive")
        {
            if (location is { } authored)
            {
                Map(authored);
            }
            Line($"{_context}.Runtime.EnsureRecursionStack(typeof({target.StepType}), {Location(location)});");
        }

        var value = _names.Take(name);
        var operation = node.Call.Call?.Step.PrivateOwnerArity is not null
            ? $"{create}.__FoamRunPrivate({_context}).ConfigureAwait(false)"
            : $"{_context}.CallAsync<{node.Type}, {target.ReturnType}>"
                + FormattableString.Invariant($"({create}, typeof({_caller}), {node.Number}).ConfigureAwait(false)");
        return Await(operation, value, node.CanFail ? Name(value + "Result") : null, location);
    }

    public override string? VisitInvoke(InvokeNode node)
    {
        var admission = _admission;
        var state = new SiteState("__FoamChild_" + node.Name, _owner, new());
        if (CompilePart(state.Captures, new("Run", node.Child, node.Type)) is not { } method)
        {
            return null;
        }
        WriteWrapperChild(Members, state, method);
        CheckCancellation(admission);
        return Local("child", state.Create(this));
    }

    // A call without an authored variable takes the name of its step.
    private static string CallName(CallNode node)
        => node.Call.Call is { Step.Name: { Length: > 0 } step } ? LowerFirst(step) : "value";

    private static string LowerFirst(string name) => char.ToLowerInvariant(name[0]) + name.Substring(1);

    private static void WriteWrapperChild(List<string> members, SiteState state, CompiledPart method)
    {
        WritePart(members, state.Name, method);
        var contract = InterfaceName(Step(method.Part.Type), state.Owner);
        members.Add(Hidden);
        members.Add(
            $"private sealed class {state.Name}({state.Parameters}) : "
                + $"{contract}, {FoamType}IUnobservedStep");
        members.Add("{");
        foreach (var field in state.Fields)
        {
            members.Add("    " + field);
        }
        var type = method.Part.Type;
        var plan = $"{FoamType}Plan<{state.Name}, {type}>";
        var leaf = $"{FoamType}PlanNode.LeafAsync<{state.Name}, {type}>";
        members.Add($"    private static readonly {plan} s_plan = new(");
        members.Add($"        {leaf}({Hidden} static (ref {state.Name} child, {SiteContext}) => {Call("child")},");
        members.Add($"            {FoamType}CallContract.Empty, []));");
        members.Add($"    {FoamType}IPlan<{type}> {contract}.Plan => s_plan;");
        members.Add("    " + EditorBrowsableNever);
        members.Add($"    public {PartType(type)} RunAsync({SiteContext}) => {Call("this")};");
        members.Add("}");

        string Call(string receiver) => $"{state.Name}_Run({receiver}, context)";
    }
}
