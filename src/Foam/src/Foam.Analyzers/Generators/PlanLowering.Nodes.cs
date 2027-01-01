using System.Collections.Immutable;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private (
        ImmutableArray<string> Statements,
        ImmutableArray<string> Members,
        ImmutableArray<CompiledSiteField> SiteFields) LowerMethod(LoweredNode root)
    {
        var owner = Owner;
        var printer = new CompiledMethodPrinter(
            owner,
            record.Shape.PrivateCompositionOwner ?? owner,
            source.Path,
            _names.Taken,
            source.MemberNames.Contains("_"));
        var statements = printer.Build(root, record.Contract.Value);
        return statements.IsDefault ? default : (statements, [.. printer.Members], [.. printer.SiteFields]);
    }

    private LoweredNode AddSequence(
        string kind,
        LoweredNode first,
        Slot slot,
        LoweredNode second,
        (LocationInfo? Node, LocationInfo? Lambda) site)
        => Add(new SequenceNode(kind, first, slot, second, site.Node, site.Lambda));

    private LoweredNode AddScalar(string type, ScopedCompute compute, LocationInfo? location)
        => Add(new ValueNode(type, compute, IsLocated: true, location));

    private LoweredNode AddComputed(string type, ScopedCompute compute)
        => Add(new ValueNode(type, compute, IsLocated: false, null));

    private LoweredNode AddFailure(string type, ScopedCompute compute, LocationInfo? location)
        => Add(new FailNode(type, compute, location));

    private LoweredNode AddConditional(
        string type,
        LoweredNode test,
        (LoweredNode Yes, LoweredNode No) branches,
        LocationInfo? site)
        => Add(new ConditionalNode(type, test, branches.Yes, branches.No, site));

    private LoweredNode AddSwitch(string type, LoweredNode test, List<LoweredNode> arms, LocationInfo? site)
        => Add(
            new SwitchNode(
                type,
                test,
                [.. arms],
                Delegate("throw new global::System.Diagnostics.UnreachableException()"),
                site));

    private LoweredNode AddFallback(
        string type,
        LoweredNode source,
        RecoveryArm arm,
        LocationInfo? site,
        bool readmit = false)
    {
        if (readmit && arm.Body is FailNode)
        {
            // The OrElse node dispatches a bare Fail without admission. Route OrElse through a
            // synchronous step boundary even when its handler just returns a failure.
            var enter = Add(new UnitNode(IsLocated: true, arm.Site));
            var ignored = Parameter(UniqueName("__ignored"), Unit, arm.Site);
            var admitted = Add(
                new SequenceNode("Map", enter, ignored, arm.Body, arm.Site, arm.Site) { IsAdmission = true });
            arm = arm with { Body = admitted };
        }

        return Add(new OrElseNode(type, source, arm.Slot, arm.Body, arm.Site, site));
    }

    private readonly record struct RecoveryArm(Slot Slot, LoweredNode Body, LocationInfo? Site);

    private LoweredNode AddFinally(string type, LoweredNode body, LoweredNode cleanup, LocationInfo? location)
        => Add(new FinallyNode(type, body, cleanup, location));

    private LoweredNode AddInvoke(LoweredNode child, string type, LocationInfo? location)
        => Add(new InvokeNode(type, child, location));
}
