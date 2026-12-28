using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Types;
using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

/// <summary>
/// Compares the type conditions of the requirements that an operation step and a field hold.
/// An entity for which a type condition of a requirement does not match is left out of the
/// operation, together with every other field of the operation.
/// </summary>
internal static class RequirementTypeConditions
{
    /// <summary>
    /// Determines whether a field with <paramref name="requirements"/> on the entity at
    /// <paramref name="path"/> can be added to <paramref name="step"/>, so that neither the field
    /// nor the fields of the step are left out for an entity they could be fetched for.
    /// </summary>
    public static bool CanAddField(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        ITypeDefinition declaringType,
        FieldRequirements? requirements)
    {
        if (!schema.HasTypeConditionsInRequirements)
        {
            return true;
        }

        var fieldHasConditions = requirements is not null && HasConditions(schema, declaringType, requirements);

        if (!fieldHasConditions && !HasConditionsFor(schema, step, path, path.Length))
        {
            return true;
        }

        if (AcceptsEveryEntity(schema, step.SchemaName!))
        {
            return true;
        }

        if (!fieldHasConditions)
        {
            return false;
        }

        return ContainsConditionsOfField(schema, step, path, declaringType, requirements!)
            ? ContainsConditionsOfStep(schema, step, path, declaringType, requirements!)
            : !HasSelections(step.Definition.SelectionSet);
    }

    /// <summary>
    /// Determines whether <paramref name="step"/> fetches every entity at the first
    /// <paramref name="pathLength"/> segments of <paramref name="path"/>, so that it can provide
    /// values of that entity for another step. Always <c>true</c> if
    /// <paramref name="hasDeferredFragments"/> is set.
    /// </summary>
    public static bool CanProvideValues(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        int pathLength,
        bool hasDeferredFragments)
        => hasDeferredFragments
            || !schema.HasTypeConditionsInRequirements
            || !HasConditionsFor(schema, step, path, pathLength)
            || AcceptsEveryEntity(schema, step.SchemaName!);

    /// <summary>
    /// Determines whether a field of <paramref name="sourceSchemaName"/> with
    /// <paramref name="requirements"/> is left out for an entity because of a type condition.
    /// </summary>
    public static bool HasConditions(
        FusionSchemaDefinition schema,
        string sourceSchemaName,
        ITypeDefinition declaringType,
        FieldRequirements requirements)
        => HasConditions(schema, declaringType, requirements) && !AcceptsEveryEntity(schema, sourceSchemaName);

    /// <summary>
    /// Determines whether <paramref name="path"/> passes, after its first <paramref name="start"/> segments, a
    /// fragment on a type that does not match every possible type there, while <paramref name="selectionSet"/>,
    /// the root selection set of <paramref name="step"/>, selects fields for other types at that place.
    /// </summary>
    public static bool IsLimitedToFragmentType(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionSetNode selectionSet,
        SelectionPath path,
        int start)
    {
        if (AcceptsEveryEntity(schema, step.SchemaName!))
        {
            return false;
        }

        var type = step.Type;

        for (var i = start; i < path.Length; i++)
        {
            var segment = path[i];

            if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
            {
                if (!schema.Types.TryGetType<IOutputTypeDefinition>(
                    segment.Name,
                    allowInaccessibleFields: true,
                    out var fragmentType))
                {
                    return false;
                }

                if (!CoversEveryType(schema, fragmentType, type)
                    && SelectsForOtherTypes(schema, selectionSet, fragmentType))
                {
                    return true;
                }

                type = fragmentType;
                continue;
            }

            if (type is not FusionComplexTypeDefinition complexType
                || FindField(selectionSet, segment.Name) is not { SelectionSet: { } child } field
                || !complexType.Fields.TryGetField(
                    field.Name.Value,
                    allowInaccessibleFields: true,
                    out var compositeField))
            {
                return false;
            }

            type = compositeField.Type.NamedType();
            selectionSet = child;
        }

        return false;
    }

    private static bool CoversEveryType(
        FusionSchemaDefinition schema,
        IOutputTypeDefinition fragmentType,
        ITypeDefinition type)
    {
        foreach (var possibleType in schema.GetPossibleTypes(type, includeInaccessible: true))
        {
            if (!fragmentType.IsAssignableFrom(possibleType))
            {
                return false;
            }
        }

        return true;
    }

    // Determines whether the selection set selects a field outside of the fragments on the type.
    private static bool SelectsForOtherTypes(
        FusionSchemaDefinition schema,
        SelectionSetNode selectionSet,
        IOutputTypeDefinition fragmentType)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode { Name.Value: IntrospectionFieldNames.TypeName }:
                case FieldNode { Directives: [{ Name.Value: "fusion__empty" }] }:
                    break;

                case FieldNode:
                    return true;

                case InlineFragmentNode { TypeCondition: { } typeCondition }
                    when schema.Types.TryGetType<IOutputTypeDefinition>(
                            typeCondition.Name.Value,
                            allowInaccessibleFields: true,
                            out var conditionType)
                        && fragmentType.IsAssignableFrom(conditionType):
                    break;

                case InlineFragmentNode fragment when SelectsForOtherTypes(schema, fragment.SelectionSet, fragmentType):
                    return true;
            }
        }

        return false;
    }

    // Finds the field with the response name in the selection set or in one of its fragments.
    private static FieldNode? FindField(SelectionSetNode selectionSet, string responseName)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode field
                    when responseName.Equals(field.Alias?.Value ?? field.Name.Value, StringComparison.Ordinal):
                    return field;

                case InlineFragmentNode fragment when FindField(fragment.SelectionSet, responseName) is { } found:
                    return found;
            }
        }

        return null;
    }

    // An Apollo Federation source schema receives the entity with the values that are available.
    private static bool AcceptsEveryEntity(FusionSchemaDefinition schema, string sourceSchemaName)
        => schema.GetSourceSchemaConnectorKind(sourceSchemaName) == ConnectorKindNames.ApolloFederation;

    private static bool HasConditions(
        FusionSchemaDefinition schema,
        ITypeDefinition declaringType,
        FieldRequirements requirements)
    {
        for (var i = 0; i < requirements.Fields.Length; i++)
        {
            if (requirements.Fields[i] is { } map
                && HasConditions(schema, declaringType, map, requirements.Arguments[i].Type))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasConditions(
        FusionSchemaDefinition schema,
        ITypeDefinition? anchorType,
        IValueSelectionNode map,
        ITypeNode type)
        => HasTypeCondition(map, type)
            && AnySelection(
                map,
                (schema, anchorType, type),
                static (selection, s) => IsCondition(s.schema, s.anchorType, selection, s.type));

    // Determines whether the step holds a requirement with a type condition that decides whether
    // the entity at the first segments of the path is fetched.
    private static bool HasConditionsFor(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        int pathLength)
    {
        if (step.Requirements.IsEmpty)
        {
            return false;
        }

        foreach (var (_, requirement) in step.Requirements)
        {
            if (HasTypeCondition(requirement.Map, requirement.Type)
                && !IsAbove(requirement.Path, path, pathLength)
                && !IsLookupKey(step, requirement)
                && HasConditions(schema, GetAnchorType(schema, step, requirement), requirement.Map, requirement.Type))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsConditionsOfField(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        ITypeDefinition declaringType,
        FieldRequirements requirements)
    {
        for (var i = 0; i < requirements.Fields.Length; i++)
        {
            if (requirements.Fields[i] is { } map
                && AnySelection(
                    map,
                    (schema, step, path, declaringType, requirements.Arguments[i].Type),
                    static (selection, s) => IsCondition(s.schema, s.declaringType, selection, s.Type)
                        && !HoldsCondition(s.step, s.path, selection, s.Type)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsConditionsOfStep(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        SelectionPath path,
        ITypeDefinition declaringType,
        FieldRequirements requirements)
    {
        foreach (var (_, requirement) in step.Requirements)
        {
            if (IsAbove(requirement.Path, path, path.Length) || IsLookupKey(step, requirement))
            {
                continue;
            }

            if (!requirement.Path.Equals(path))
            {
                if (HasConditions(schema, GetAnchorType(schema, step, requirement), requirement.Map, requirement.Type))
                {
                    return false;
                }

                continue;
            }

            if (AnySelection(
                requirement.Map,
                (schema, declaringType, requirements, requirement.Type),
                static (selection, s) => IsCondition(s.schema, s.declaringType, selection, s.Type)
                    && !HoldsCondition(s.requirements, selection, s.Type)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HoldsCondition(
        OperationPlanStep step,
        SelectionPath path,
        IValueSelectionNode condition,
        ITypeNode type)
    {
        foreach (var (_, requirement) in step.Requirements)
        {
            if (requirement.Path.Equals(path)
                && !IsLookupKey(step, requirement)
                && HoldsCondition(requirement.Map, requirement.Type, condition, type))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HoldsCondition(FieldRequirements requirements, IValueSelectionNode condition, ITypeNode type)
    {
        for (var i = 0; i < requirements.Fields.Length; i++)
        {
            if (requirements.Fields[i] is { } map
                && HoldsCondition(map, requirements.Arguments[i].Type, condition, type))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HoldsCondition(
        IValueSelectionNode map,
        ITypeNode mapType,
        IValueSelectionNode condition,
        ITypeNode type)
        => AnySelection(
            map,
            (mapType, condition, type),
            static (selection, s) => HasTypeCondition(selection, s.mapType)
                && HaveSameConditions(selection, s.condition, s.type));

    // Determines whether the predicate holds for the map or, for an object map, for the selection of
    // one of its fields. Each of them has to select a value.
    private static bool AnySelection<TState>(
        IValueSelectionNode map,
        TState state,
        Func<IValueSelectionNode, TState, bool> predicate)
    {
        if (map is not ObjectValueSelectionNode objectMap)
        {
            return predicate(map, state);
        }

        foreach (var field in objectMap.Fields)
        {
            if (field.ValueSelection is not null && AnySelection(field.ValueSelection, state, predicate))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCondition(
        FusionSchemaDefinition schema,
        ITypeDefinition? anchorType,
        IValueSelectionNode selection,
        ITypeNode type)
        => HasTypeCondition(selection, type)
            && (anchorType is null || !MatchesEveryType(schema, anchorType, selection));

    private static bool HaveSameConditions(IValueSelectionNode left, IValueSelectionNode right, ITypeNode type)
        => TryGetConditionPath(left, type, out var leftPath) && TryGetConditionPath(right, type, out var rightPath)
            ? HaveSameConditions(leftPath, rightPath)
            : AreEqual(left, right);

    // Gets the path that holds all type conditions of the selection.
    private static bool TryGetConditionPath(IValueSelectionNode node, ITypeNode type, out PathNode path)
    {
        switch (node)
        {
            case PathNode pathNode:
                path = pathNode;
                return true;

            case PathObjectValueSelectionNode pathObject
                when !HasTypeCondition(pathObject.ObjectValueSelection, type):
                path = pathObject.Path;
                return true;

            case PathListValueSelectionNode pathList
                when !HasTypeCondition(pathList.ListValueSelection, type):
                path = pathList.Path;
                return true;

            default:
                path = null!;
                return false;
        }
    }

    // Compares two paths up to their last type condition.
    private static bool HaveSameConditions(PathNode left, PathNode right)
    {
        if (!AreEqual(left.ContextName, right.ContextName) || !AreEqual(left.TypeName, right.TypeName))
        {
            return false;
        }

        var leftSegment = left.PathSegment;
        var rightSegment = right.PathSegment;

        while (HasTypeCondition(leftSegment))
        {
            if (!HasTypeCondition(rightSegment) || !AreEqualSegments(leftSegment!, rightSegment!))
            {
                return false;
            }

            leftSegment = leftSegment!.PathSegment;
            rightSegment = rightSegment!.PathSegment;
        }

        return !HasTypeCondition(rightSegment);
    }

    // The type condition on a context does not count for a nullable argument, which receives null
    // for a context of another type.
    private static bool HasTypeCondition(IValueSelectionNode node, ITypeNode type)
    {
        switch (node)
        {
            case PathNode path:
                return (path.TypeName is not null
                        && (path.ContextName is null || type.Kind is SyntaxKind.NonNullType))
                    || HasTypeCondition(path.PathSegment);

            case PathObjectValueSelectionNode pathObject:
                return HasTypeCondition(pathObject.Path, type)
                    || HasTypeCondition(pathObject.ObjectValueSelection, type);

            case PathListValueSelectionNode pathList:
                return HasTypeCondition(pathList.Path, type)
                    || HasTypeCondition(pathList.ListValueSelection, type);

            case ListValueSelectionNode list:
                return HasTypeCondition(list.ElementSelection, type);

            case ObjectValueSelectionNode objectValue:
                foreach (var field in objectValue.Fields)
                {
                    if (field.ValueSelection is not null && HasTypeCondition(field.ValueSelection, type))
                    {
                        return true;
                    }
                }

                return false;

            case ChoiceValueSelectionNode choice:
                foreach (var branch in choice.Branches)
                {
                    if (HasTypeCondition(branch, type))
                    {
                        return true;
                    }
                }

                return false;

            default:
                return false;
        }
    }

    private static bool HasTypeCondition(PathSegmentNode? segment)
    {
        while (segment is not null)
        {
            if (segment.TypeName is not null)
            {
                return true;
            }

            segment = segment.PathSegment;
        }

        return false;
    }

    // Determines whether the selection is a path, or a choice of paths, whose only type condition is
    // at the same field, and the conditions match every possible type of that field.
    private static bool MatchesEveryType(
        FusionSchemaDefinition schema,
        ITypeDefinition anchorType,
        IValueSelectionNode selection)
    {
        var branches = selection is ChoiceValueSelectionNode choice ? choice.Branches.AsSpan() : [selection];

        if (branches[0] is not PathNode first)
        {
            return false;
        }

        var type = anchorType;
        var typeName = first.TypeName;
        var segment = first.PathSegment;
        var depth = 0;

        while (typeName is null)
        {
            if (segment is null
                || type is not FusionComplexTypeDefinition complexType
                || !complexType.Fields.TryGetField(
                    segment.FieldName.Value,
                    allowInaccessibleFields: true,
                    out var field))
            {
                return false;
            }

            type = field.Type.NamedType();
            typeName = segment.TypeName;
            segment = segment.PathSegment;
            depth++;
        }

        foreach (var branch in branches)
        {
            if (branch is not PathNode path || !HasOnlyConditionAt(path, first, depth))
            {
                return false;
            }
        }

        foreach (var possibleType in schema.GetPossibleTypes(type, includeInaccessible: true))
        {
            var isMatched = false;

            foreach (var branch in branches)
            {
                if (MatchesType(schema, (PathNode)branch, depth, possibleType))
                {
                    isMatched = true;
                    break;
                }
            }

            if (!isMatched)
            {
                return false;
            }
        }

        return true;
    }

    // Determines whether the path selects the same fields as the other path up to the depth, and
    // has its only type condition there.
    private static bool HasOnlyConditionAt(PathNode path, PathNode other, int depth)
    {
        if (path.ContextName is not null || (path.TypeName is not null) != (depth == 0))
        {
            return false;
        }

        var segment = path.PathSegment;
        var otherSegment = other.PathSegment;

        for (var i = 1; i <= depth; i++)
        {
            if (segment is null
                || !AreEqual(segment.FieldName, otherSegment!.FieldName)
                || !AreEqualArguments(segment, otherSegment)
                || (segment.TypeName is not null) != (i == depth))
            {
                return false;
            }

            segment = segment.PathSegment;
            otherSegment = otherSegment.PathSegment;
        }

        return !HasTypeCondition(segment);
    }

    private static bool MatchesType(
        FusionSchemaDefinition schema,
        PathNode path,
        int depth,
        FusionObjectTypeDefinition type)
    {
        var typeName = path.TypeName;
        var segment = path.PathSegment;

        for (var i = 1; i <= depth; i++)
        {
            typeName = segment!.TypeName;
            segment = segment.PathSegment;
        }

        return schema.Types.TryGetType<IOutputTypeDefinition>(
                typeName!.Value,
                allowInaccessibleFields: true,
                out var condition)
            && condition.IsAssignableFrom(type);
    }

    private static bool AreEqual(IValueSelectionNode? left, IValueSelectionNode? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        switch (left, right)
        {
            case (PathNode leftPath, PathNode rightPath):
                return AreEqual(leftPath.ContextName, rightPath.ContextName)
                    && AreEqual(leftPath.TypeName, rightPath.TypeName)
                    && AreEqual(leftPath.PathSegment, rightPath.PathSegment);

            case (PathObjectValueSelectionNode leftObject, PathObjectValueSelectionNode rightObject):
                return AreEqual(leftObject.Path, rightObject.Path)
                    && AreEqual(leftObject.ObjectValueSelection, rightObject.ObjectValueSelection);

            case (PathListValueSelectionNode leftList, PathListValueSelectionNode rightList):
                return AreEqual(leftList.Path, rightList.Path)
                    && AreEqual(leftList.ListValueSelection, rightList.ListValueSelection);

            case (ListValueSelectionNode leftList, ListValueSelectionNode rightList):
                return AreEqual(leftList.ElementSelection, rightList.ElementSelection);

            case (ObjectValueSelectionNode leftObject, ObjectValueSelectionNode rightObject):
                if (leftObject.Fields.Length != rightObject.Fields.Length)
                {
                    return false;
                }

                for (var i = 0; i < leftObject.Fields.Length; i++)
                {
                    if (!AreEqual(leftObject.Fields[i].Name, rightObject.Fields[i].Name)
                        || !AreEqual(leftObject.Fields[i].ValueSelection, rightObject.Fields[i].ValueSelection))
                    {
                        return false;
                    }
                }

                return true;

            case (ChoiceValueSelectionNode leftChoice, ChoiceValueSelectionNode rightChoice):
                if (leftChoice.Branches.Length != rightChoice.Branches.Length)
                {
                    return false;
                }

                for (var i = 0; i < leftChoice.Branches.Length; i++)
                {
                    if (!AreEqual(leftChoice.Branches[i], rightChoice.Branches[i]))
                    {
                        return false;
                    }
                }

                return true;

            default:
                return false;
        }
    }

    private static bool AreEqual(PathSegmentNode? left, PathSegmentNode? right)
    {
        while (left is not null && right is not null)
        {
            if (!AreEqualSegments(left, right))
            {
                return false;
            }

            left = left.PathSegment;
            right = right.PathSegment;
        }

        return left is null && right is null;
    }

    private static bool AreEqualSegments(PathSegmentNode left, PathSegmentNode right)
        => AreEqual(left.FieldName, right.FieldName)
            && AreEqual(left.TypeName, right.TypeName)
            && AreEqualArguments(left, right);

    private static bool AreEqualArguments(PathSegmentNode left, PathSegmentNode right)
        => ReferenceEquals(left, right) || (left.Arguments.IsEmpty && right.Arguments.IsEmpty);

    private static bool AreEqual(Language.NameNode? left, Language.NameNode? right)
        => string.Equals(left?.Value, right?.Value, StringComparison.Ordinal);

    // The fields below a field with a type condition only exist where the condition matched.
    private static bool IsAbove(SelectionPath requirementPath, SelectionPath path, int pathLength)
        => requirementPath.Length < pathLength && requirementPath.IsParentOfOrSame(path);

    // The key decides for the whole step whether an entity is fetched. The step holds the maps of
    // its lookup as they are, so they are told apart from the maps of its fields by reference.
    private static bool IsLookupKey(OperationPlanStep step, OperationRequirement requirement)
    {
        if (step.Lookup is not null)
        {
            foreach (var key in step.Lookup.Fields)
            {
                if (ReferenceEquals(key, requirement.Map))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static ITypeDefinition? GetAnchorType(
        FusionSchemaDefinition schema,
        OperationPlanStep step,
        OperationRequirement requirement)
        => OperationPlanner.TryLocateDeferRequirementTarget(schema, step, requirement.Path, out _, out var type)
            ? type
            : null;

    // Selection sets that hold no field yet are left behind when all of their fields have requirements.
    private static bool HasSelections(SelectionSetNode selectionSet)
    {
        for (var i = 0; i < selectionSet.Selections.Count; i++)
        {
            var hasSelections = selectionSet.Selections[i] switch
            {
                FieldNode { SelectionSet: { } child } => HasSelections(child),
                InlineFragmentNode fragment => HasSelections(fragment.SelectionSet),
                FieldNode { Directives: [{ Name.Value: "fusion__empty" }] } => false,
                _ => true
            };

            if (hasSelections)
            {
                return true;
            }
        }

        return false;
    }
}
