using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    /// <summary>
    /// Determines whether <paramref name="dependency"/> delivers to <paramref name="dependent"/> only
    /// requirement values that are below a type condition. A dependency that delivers a lookup key, any other
    /// requirement value, or no requirement value does not qualify.
    /// </summary>
    internal static bool IsPartialProviderDependency(IOperationPlanNode dependent, IOperationPlanNode dependency)
    {
        var requirements = dependent switch
        {
            OperationExecutionNode operation => operation.Requirements,
            ApolloOperationExecutionNode operation => operation.Requirements,
            SingleOperationDefinition operation => operation.Requirements,
            _ => []
        };

        if (requirements.IsEmpty)
        {
            return false;
        }

        var providers = GetProviders(dependency);

        if (!providers.Any(provider => HasTypeCondition(provider.Target, start: 0)))
        {
            return false;
        }

        foreach (var requirement in requirements)
        {
            if (!requirement.ContextRoots.IsDefaultOrEmpty || OperationRequirement.UsesExtendedSyntax(requirement.Map))
            {
                return false;
            }
        }

        var isProvider = false;

        foreach (var requirement in requirements)
        {
            foreach (var fieldPath in GetFieldPaths(requirement.Map, [], requirement.InternalAlias))
            {
                foreach (var provider in providers)
                {
                    if (!Delivers(provider, requirement.Path, fieldPath))
                    {
                        continue;
                    }

                    if (!HasTypeCondition(provider.Target, requirement.Path.Length))
                    {
                        return false;
                    }

                    isProvider = true;
                }
            }
        }

        return isProvider;
    }

    private static (SelectionPath Target, ResultSelectionSet Selections)[] GetProviders(IOperationPlanNode node)
        => node switch
        {
            OperationExecutionNode operation => [(operation.Target, operation.ResultSelectionSet)],
            ApolloOperationExecutionNode operation => [(operation.Target, operation.ResultSelectionSet)],
            SingleOperationDefinition operation => [(operation.Target, operation.ResultSelectionSet)],
            BatchOperationDefinition operation
                => [.. operation.Targets.ToArray().Select(target => (target, operation.ResultSelectionSet))],
            OperationBatchExecutionNode batch => [.. batch.Operations.ToArray().SelectMany(GetProviders)],
            ApolloOperationBatchExecutionNode batch => [.. batch.Operations.ToArray().SelectMany(GetProviders)],
            _ => []
        };

    private static bool HasTypeCondition(SelectionPath path, int start)
    {
        for (var i = start; i < path.Length; i++)
        {
            if (path[i].Kind is SelectionPathSegmentKind.InlineFragment)
            {
                return true;
            }
        }

        return false;
    }

    // Determines whether the provider selects the field that leads from its target to the field path below root.
    private static bool Delivers(
        (SelectionPath Target, ResultSelectionSet Selections) provider,
        SelectionPath root,
        ImmutableArray<string> fieldPath)
    {
        if (!provider.Target.IsParentOfOrSame(root) && !root.IsParentOfOrSame(provider.Target))
        {
            return false;
        }

        var targetFields = GetFieldNames(provider.Target);
        ImmutableArray<string> fields = [.. GetFieldNames(root), .. fieldPath];

        return targetFields.Length < fields.Length
            && fields.AsSpan().StartsWith(targetFields.AsSpan())
            && provider.Selections.ResponseNames.Contains(fields[targetFields.Length]);
    }

    private static ImmutableArray<string> GetFieldNames(SelectionPath path)
    {
        var names = ImmutableArray.CreateBuilder<string>(path.Length);

        for (var i = 0; i < path.Length; i++)
        {
            if (path[i].Kind is SelectionPathSegmentKind.Field)
            {
                names.Add(path[i].Name);
            }
        }

        return names.ToImmutable();
    }

    // Gets the path of field names to every value that the map reads below parent.
    private static IEnumerable<ImmutableArray<string>> GetFieldPaths(
        IValueSelectionNode map,
        ImmutableArray<string> parent,
        string? alias)
        => map switch
        {
            PathNode path => [AppendPath(parent, path, alias)],
            PathObjectValueSelectionNode pathObject
                => GetFieldPaths(pathObject.ObjectValueSelection, AppendPath(parent, pathObject.Path, alias), null),
            PathListValueSelectionNode pathList
                => GetFieldPaths(pathList.ListValueSelection, AppendPath(parent, pathList.Path, alias), null),
            ListValueSelectionNode list => GetFieldPaths(list.ElementSelection, parent, alias),
            ChoiceValueSelectionNode choice
                => choice.Branches.SelectMany(branch => GetFieldPaths(branch, parent, alias)),
            ObjectValueSelectionNode objectValue
                => objectValue.Fields.SelectMany(field => field.ValueSelection is { } value
                    ? GetFieldPaths(value, parent, alias)
                    : [parent.Add(alias ?? field.Name.Value)]),
            _ => []
        };

    private static ImmutableArray<string> AppendPath(ImmutableArray<string> parent, PathNode path, string? alias)
    {
        for (var segment = path.PathSegment; segment is not null; segment = segment.PathSegment)
        {
            parent = parent.Add(alias ?? segment.FieldName.Value);
            alias = null;
        }

        return parent;
    }
}
