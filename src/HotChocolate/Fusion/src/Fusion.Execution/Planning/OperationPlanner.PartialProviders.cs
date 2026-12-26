using System.Collections.Immutable;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

public sealed partial class OperationPlanner
{
    /// <summary>
    /// Determines whether <paramref name="dependency"/> delivers to <paramref name="dependent"/> only
    /// requirement values that are below a type condition. A dependency does not qualify when it delivers a
    /// lookup key, any other requirement value or none, or when the client selects the object that a requirement
    /// with a value from <paramref name="dependency"/> reads.
    /// </summary>
    internal static bool IsPartialProviderDependency(
        Operation operation,
        IOperationPlanNode dependent,
        IOperationPlanNode dependency)
    {
        var requirements = dependent switch
        {
            OperationExecutionNode node => node.Requirements,
            ApolloOperationExecutionNode node => node.Requirements,
            SingleOperationDefinition definition => definition.Requirements,
            _ => []
        };

        if (!HasTargetBelowTypeCondition(dependency, requirements))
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

        var providers = GetProviders(dependency);
        var isProvider = false;

        foreach (var requirement in requirements)
        {
            var isDelivered = false;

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

                    isDelivered = true;
                }
            }

            if (isDelivered)
            {
                if (SelectsRequiredObject(operation, requirement))
                {
                    return false;
                }

                isProvider = true;
            }
        }

        return isProvider;
    }

    private static bool HasTargetBelowTypeCondition(
        IOperationPlanNode node,
        ReadOnlySpan<OperationRequirement> requirements)
    {
        switch (node)
        {
            case OperationExecutionNode operation:
                return IsBelowTypeCondition(operation.Target, requirements);

            case ApolloOperationExecutionNode operation:
                return IsBelowTypeCondition(operation.Target, requirements);

            case SingleOperationDefinition operation:
                return IsBelowTypeCondition(operation.Target, requirements);

            case BatchOperationDefinition operation:
                foreach (var target in operation.Targets)
                {
                    if (IsBelowTypeCondition(target, requirements))
                    {
                        return true;
                    }
                }

                return false;

            case OperationBatchExecutionNode batch:
                return HasTargetBelowTypeCondition(batch.Operations, requirements);

            case ApolloOperationBatchExecutionNode batch:
                return HasTargetBelowTypeCondition(batch.Operations, requirements);

            default:
                return false;
        }
    }

    private static bool HasTargetBelowTypeCondition(
        ReadOnlySpan<OperationDefinition> operations,
        ReadOnlySpan<OperationRequirement> requirements)
    {
        foreach (var operation in operations)
        {
            if (HasTargetBelowTypeCondition(operation, requirements))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsBelowTypeCondition(SelectionPath target, ReadOnlySpan<OperationRequirement> requirements)
    {
        foreach (var requirement in requirements)
        {
            if (HasTypeCondition(target, requirement.Path.Length))
            {
                return true;
            }
        }

        return false;
    }

    // Determines whether the client selects the first field of a path that leads the requirement into an object.
    private static bool SelectsRequiredObject(Operation operation, OperationRequirement requirement)
    {
        var schema = (FusionSchemaDefinition)operation.Schema;

        foreach (var fieldPath in GetFieldPaths(requirement.Map, [], alias: null))
        {
            if (fieldPath.Length > 1
                && IsSelectedByClient(
                    schema,
                    operation.Definition.SelectionSet,
                    requirement.Path,
                    index: 0,
                    fieldPath[0]))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSelectedByClient(
        FusionSchemaDefinition schema,
        SelectionSetNode selectionSet,
        SelectionPath path,
        int index,
        string fieldName)
    {
        ITypeDefinition? type = null;

        for (; index < path.Length && path[index].Kind is SelectionPathSegmentKind.InlineFragment; index++)
        {
            type = schema.Types.GetType(path[index].Name, allowInaccessibleFields: true);
        }

        return Visit(selectionSet);

        bool Visit(SelectionSetNode current)
        {
            foreach (var selection in current.Selections)
            {
                switch (selection)
                {
                    case InlineFragmentNode fragment:
                        if (Overlaps(fragment.TypeCondition) && Visit(fragment.SelectionSet))
                        {
                            return true;
                        }

                        break;

                    case FieldNode field
                        when !field.Directives.Any(
                            t => t.Name.Value.Equals("fusion__requirement", StringComparison.Ordinal)):
                        if (index == path.Length)
                        {
                            if (field.Name.Value.Equals(fieldName, StringComparison.Ordinal))
                            {
                                return true;
                            }
                        }
                        else if (field.SelectionSet is { } child
                            && (field.Alias ?? field.Name).Value.Equals(path[index].Name, StringComparison.Ordinal)
                            && IsSelectedByClient(schema, child, path, index + 1, fieldName))
                        {
                            return true;
                        }

                        break;
                }
            }

            return false;
        }

        bool Overlaps(NamedTypeNode? typeCondition)
        {
            if (type is null || typeCondition is null)
            {
                return true;
            }

            var conditionType = schema.Types.GetType(typeCondition.Name.Value, allowInaccessibleFields: true);
            var possibleTypes = schema.GetPossibleTypes(conditionType, includeInaccessible: true);

            return schema.GetPossibleTypes(type, includeInaccessible: true).Any(possibleTypes.Contains);
        }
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
