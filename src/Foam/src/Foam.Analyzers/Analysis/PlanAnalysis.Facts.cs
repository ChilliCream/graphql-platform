using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

internal sealed partial class PlanAnalysis
{
    /// <summary>
    /// Returns the result with the node that analysis built, annotated on the operation it analyzed: what readers of the
    /// tree need to know about the site, the call and the value.
    /// </summary>
    internal FlowResult RecordSite(PlanOperationInfo operation, FlowResult result, StepContract? target = null)
    {
        var node = result.Node;
        var owner = _state.Plan.Owner;
        var authored = owner.Body?.Authored;
        var syntax = operation.Syntax;
        result.Node = operation with
        {
            FlowKind = node.FlowKind,
            FlowName = node.FlowName,
            FlowChildren = node.FlowChildren,
            SourceErrors = node.SourceErrors,
            HasOpenErrors = result.HasOpenErrors || result.HasOpenErrorContract || node.FlowKind == Unknown,
            ValueType = result.Value.Type,
            StaticValueType = result.Value.StaticType,
            Target = target,
            ChildInputIndex = authored is null
                ? -1
                : node.FlowKind switch
                {
                    Variable => FindChildInput(owner.Contract, node.FlowName),
                    Call when HasChildArgument(node) => node.ChildInputIndex,
                    _ => -1
                },
            Site = authored is null
                ? null
                : new TextSpan(operation.Location.Span.Start - authored.Start, operation.Location.Span.Length),
            LocalNames = syntax is null ? default : new(syntax.Locals.Select(static local => local.Name)),
            LocalDeclarations =
                authored is null || syntax is null
                    ? default
                    : new(syntax.Locals.Select(static local => local.Position)),
            ImportedArgumentTypes =
                authored is not null && operation is CallOperationInfo call
                    ? ReadImportedArgumentTypes(call, authored.Start)
                    : default,
            Call = target is not null ? ReadCall(target, node, result, authored is not null) : null
        };
        return result;
    }

    // Analysis keeps the authored kind of a call that has a child argument; the normalizer makes it a wrapper.
    private static bool HasChildArgument(PlanOperationInfo node) => node is { FlowKind: Call, FlowChildren.Count: 1 };

    private static PlanCallInfo ReadCall(StepContract target, PlanOperationInfo node, FlowResult result, bool authored)
        => new(target.Identity, target.ExternAlias, GetCallDependencies(target, node.FlowChildren))
        {
            IsReferenced = target.IsReferenced,
            ImportedMetadataName = target.ImportedMetadataName,
            ImportedTypeName = target.ImportedTypeName,
            HasUnresolvedFactoryType = target.HasUnresolvedFactoryType,
            OmitTypeArgumentsExample = target.OmitTypeArgumentsExample,
            IsInvalid = target.IsPlanUnavailable,
            IsSynchronous = authored && target.IsSynchronous,
            HasUnsubstitutedChildResult =
                authored
                && HasChildArgument(node)
                && target.UsesChildResultParameter(node.ChildInputIndex)
                && result.Value.StaticType is { } value
                && value.Name == target.ResultType!.Name,
            CanFail = CanFail(target)
        };

    private static bool CanFail(StepContract target)
        => target.Return switch
        {
            ExecutionReturn.Value or ExecutionReturn.Nothing => false,
            ExecutionReturn.Composition => target.HasChild
                || target.Errors.Count != 0
                || target.HasOpenErrorContract
                || target.HasUnknownCalleeErrors
                || target.HasUnreliableErrors,
            _ => true
        };

    private static PlanDependencyInfo GetCallDependencies(
        StepContract contract,
        EquatableArray<PlanOperationInfo> children)
    {
        var dependencies = PlanDependencyInfo.From(contract);
        return children.Count == 1 && children[0].HasOpenErrors
            ? dependencies with { HasUnknownServices = true }
            : dependencies;
    }

    private static int FindChildInput(StepContract contract, string? name)
    {
        const string receiver = "this.";
        if (name?.StartsWith(receiver, StringComparison.Ordinal) == true)
        {
            name = name.Substring(receiver.Length);
        }

        for (var i = 0; i < contract.Inputs.Count; i++)
        {
            var input = contract.Inputs[i];
            if (input.IsChild && name == input.Name)
            {
                return i;
            }
        }
        return -1;
    }

    private static EquatableArray<PlanNodeTypedExpressionInfo> ReadImportedArgumentTypes(
        CallOperationInfo call,
        int start)
    {
        List<PlanNodeTypedExpressionInfo>? types = null;
        for (var i = 0; i < call.Arguments.Count; i++)
        {
            var argument = call.Arguments[i];
            var span = argument.Location.Span;
            var relative = new TextSpan(span.Start - start, span.Length);
            if (argument.Computation is CallOperationInfo
                {
                    Imported: { ImportedTypeName: { } type, HasUnresolvedFactoryType: false } contract
                })
            {
                if (contract.ExternAlias is { } alias)
                {
                    type = CSharpIdentifier.Escape(alias) + "::" + type.Substring("global::".Length);
                }
                (types ??= []).Add(new(relative, type));
            }
            else if (argument.Computation is CallOperationInfo { FactoryName: not null, Imported: null }
                && call.Imported is { HasUnresolvedFactoryType: false } wrapper
                && wrapper.FindInput(argument, i)
                    is { ChildValue: { } childValue, ChildResultType.ContainsTypeParameter: false } input)
            {
                // The child factory is generated later. Capture it using the verified receiving interface.
                SortedSet<string>? aliases = null;
                GeneratedAliasMap.Collect(childValue, ref aliases);
                if (aliases is not null)
                {
                    (types ??= []).Add(new(relative, input.Type));
                }
            }
        }
        return types is null ? default : new(types);
    }
}
