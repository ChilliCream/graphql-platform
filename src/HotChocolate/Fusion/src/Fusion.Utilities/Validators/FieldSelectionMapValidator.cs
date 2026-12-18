using System.Collections.Immutable;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Rewriters;
using HotChocolate.Language.Utilities;
using HotChocolate.Types;
using static HotChocolate.Fusion.FusionUtilitiesResources;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using FieldNode = HotChocolate.Language.FieldNode;
using InlineFragmentNode = HotChocolate.Language.InlineFragmentNode;
using ISelectionNode = HotChocolate.Language.ISelectionNode;
using SyntaxComparer = HotChocolate.Language.SyntaxComparer;

namespace HotChocolate.Fusion.Validators;

public sealed class FieldSelectionMapValidator(
    ISchemaDefinition schema,
    bool disallowNullableFieldsOnPathToNonNullInputType = false)
    : FieldSelectionMapSyntaxVisitor<FieldSelectionMapValidatorContext>(Continue)
{
    private static readonly IReadOnlyDictionary<string, ImmutableArray<ITypeDefinition>>
        s_noContextTypes = ImmutableDictionary<string, ImmutableArray<ITypeDefinition>>.Empty;

    public ImmutableArray<string> Validate(
        IValueSelectionNode choiceValueSelection,
        IType inputType,
        IType outputType)
        => Validate(choiceValueSelection, inputType, outputType, s_noContextTypes);

    /// <summary>
    /// Validates the field selection map against the input and output type.
    /// </summary>
    /// <param name="choiceValueSelection">The field selection map to validate.</param>
    /// <param name="inputType">The input type the selected value is assigned to.</param>
    /// <param name="outputType">The output type the paths of the selection start at.</param>
    /// <param name="contextTypes">
    /// The types that set each context, keyed by context name. A context that is missing or has
    /// no types is not set by any type.
    /// </param>
    /// <returns>The validation errors, or an empty array if the selection is valid.</returns>
    public ImmutableArray<string> Validate(
        IValueSelectionNode choiceValueSelection,
        IType inputType,
        IType outputType,
        IReadOnlyDictionary<string, ImmutableArray<ITypeDefinition>> contextTypes)
    {
        var context = new FieldSelectionMapValidatorContext(inputType, outputType, contextTypes);

        Visit(choiceValueSelection, context);

        return [.. context.Errors];
    }

    public ImmutableArray<string> Validate(
        IValueSelectionNode choiceValueSelection,
        IType inputType,
        IType outputType,
        out ImmutableHashSet<IOutputFieldDefinition> selectedFields)
        => Validate(
            choiceValueSelection,
            inputType,
            outputType,
            s_noContextTypes,
            out selectedFields);

    /// <summary>
    /// Validates the field selection map against the input and output type and returns the
    /// output fields it selects.
    /// </summary>
    /// <param name="choiceValueSelection">The field selection map to validate.</param>
    /// <param name="inputType">The input type the selected value is assigned to.</param>
    /// <param name="outputType">The output type the paths of the selection start at.</param>
    /// <param name="contextTypes">
    /// The types that set each context, keyed by context name. A context that is missing or has
    /// no types is not set by any type.
    /// </param>
    /// <param name="selectedFields">The output fields the selection selects.</param>
    /// <returns>The validation errors, or an empty array if the selection is valid.</returns>
    public ImmutableArray<string> Validate(
        IValueSelectionNode choiceValueSelection,
        IType inputType,
        IType outputType,
        IReadOnlyDictionary<string, ImmutableArray<ITypeDefinition>> contextTypes,
        out ImmutableHashSet<IOutputFieldDefinition> selectedFields)
    {
        var context = new FieldSelectionMapValidatorContext(inputType, outputType, contextTypes);

        Visit(choiceValueSelection, context);

        selectedFields = [.. context.SelectedFields];

        return [.. context.Errors];
    }

    protected override ISyntaxVisitorAction Enter(
        IFieldSelectionMapSyntaxNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (GetPath(node) is { } path && (path.ContextName is { } name
            ? !ValueSelectionToSelectionSetRewriter.IsParentContext(name.Value)
            : context.GetLambdaBinding(path) is { } binding
                ? binding.ElementType is null
                : context.OutputTypes.Count == 0))
        {
            var projection = node switch
            {
                PathObjectValueSelectionNode obj => (IValueSelectionNode)obj.ObjectValueSelection,
                PathListValueSelectionNode list => list.ListValueSelection,
                _ => null
            };

            if (projection is not null)
            {
                var opaqueContext = new FieldSelectionMapValidatorContext(context, null, null);
                Visit(projection, opaqueContext);
                context.Errors.AddRange(opaqueContext.Errors);
                context.SelectedFields.UnionWith(opaqueContext.SelectedFields);
            }

            return Skip;
        }

        if (context.OutputTypes.Count == 0 && node is PathSegmentNode)
        {
            return Skip;
        }

        if (TryGetContextPath(node, context) is { } contextPath
            && context.ContextTypes.TryGetValue(
                contextPath.ContextName!.Value,
                out var contextTypes)
            && !contextTypes.IsDefaultOrEmpty)
        {
            ValidateForEachContextType(node, contextPath, contextTypes, context);

            return Skip;
        }

        context.Nodes.Push(node);
        return base.Enter(node, context);
    }

    // Returns the context path without a type condition that the node owns, or null.
    private static PathNode? TryGetContextPath(
        IFieldSelectionMapSyntaxNode node,
        FieldSelectionMapValidatorContext context)
    {
        var path = node is PathNode
            && context.Nodes.TryPeek(out var parent)
            && parent is PathObjectValueSelectionNode or PathListValueSelectionNode
                ? null
                : GetPath(node);

        return path is { ContextName: not null, TypeName: null }
            && !ReferenceEquals(path, context.ResolvedContextPath)
            ? path
            : null;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        FunctionCallNode node,
        FieldSelectionMapValidatorContext context)
    {
        var enclosingReceiver = context.Receiver;
        var parent = GetProjectionParent(context.Nodes.Skip(1));
        var isLinkedReceiver = ReferenceEquals(enclosingReceiver?.Node, node);
        var isProjectionElement = isLinkedReceiver
            ? enclosingReceiver!.IsProjectionElement
            : parent is ListValueSelectionNode;
        var destinationCalls = parent switch
        {
            FunctionCallNode or FunctionCallListValueSelectionNode =>
                isLinkedReceiver ? enclosingReceiver!.DestinationCalls : null,
            FunctionCallPathNode or FunctionCallObjectValueSelectionNode or LambdaNode => null,
            _ => context.IgnoreInputType ? null : context.DestinationCalls ?? []
        };
        var receiver = new FieldSelectionMapValidatorContext.FunctionReceiver(
            node.Receiver,
            node.Name.Value switch
            {
                "first" or "last" => destinationCalls?.Push(node.Name.Value),
                "filter" when isLinkedReceiver || isProjectionElement
                    || HasProjectedListReceiver(node.Receiver) =>
                    destinationCalls?.Push(node.Name.Value),
                _ => null
            })
        {
            IsProjectionElement = isProjectionElement
        };
        var ignoreInputType = context.IgnoreInputType;
        var enclosingCalls = context.DestinationCalls;
        context.Receiver = receiver;
        context.DestinationCalls = null;
        context.IgnoreInputType |= enclosingCalls is not null && receiver.DestinationCalls is null;
        var action = Visit(node.Receiver, node, context);
        context.Receiver = enclosingReceiver;
        context.IgnoreInputType = ignoreInputType;
        context.DestinationCalls = enclosingCalls;

        if (action.Kind == SyntaxVisitorActionKind.Break)
        {
            return Break;
        }

        var argumentErrorBaseline = context.Errors.Count;
        var enclosingReceiverTypes = context.LambdaReceiverTypes;
        context.LambdaReceiverTypes = receiver.Types;
        context.DestinationCalls = null;
        context.IgnoreInputType |= enclosingCalls is not null || receiver.DestinationCalls is not null;

        foreach (var argument in node.Arguments)
        {
            action = Visit(argument, node, context);

            if (action.Kind == SyntaxVisitorActionKind.Break)
            {
                break;
            }
        }

        context.LambdaReceiverTypes = enclosingReceiverTypes;
        context.IgnoreInputType = ignoreInputType;
        context.DestinationCalls = enclosingCalls;

        if (action.Kind == SyntaxVisitorActionKind.Break)
        {
            return Break;
        }

        if (receiver.Types.Count == 0 && receiver.HasInvalidProjectedTerminal)
        {
            enclosingReceiver?.MarkInvalidTerminal(node, context.Nodes.Skip(1));
        }

        foreach (var type in receiver.Types)
        {
            var isProjected = receiver.ProjectedTypes.Contains(type);
            if (GetKnownCallResult(node.Name.Value, type) is { } resultType)
            {
                enclosingReceiver?.AddTerminalType(node, resultType, isProjected);
            }
            else if (isProjected && node.Name.Value is "first" or "last" or "filter")
            {
                if (context.Errors.Count == argumentErrorBaseline)
                {
                    context.Errors.Add(string.Format(
                        FieldSelectionMapValidator_ExpectedListInputType,
                        type.ToTypeNode().Print(indented: false)));
                }

                return Break;
            }
        }

        return Continue;
    }

    private static IFieldSelectionMapSyntaxNode? GetProjectionParent(
        IEnumerable<IFieldSelectionMapSyntaxNode> ancestors)
        => ancestors.FirstOrDefault(n => FieldSelectionMapValidatorContext.FunctionReceiver.GetBranches(n).IsDefault);

    private static bool HasProjectedListReceiver(IValueSelectionNode receiver)
    {
        while (receiver is FunctionCallNode call)
        {
            receiver = call.Receiver;
        }

        return receiver is PathListValueSelectionNode or FunctionCallListValueSelectionNode;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        FunctionCallListValueSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (node.Receiver is not FunctionCallNode { Name.Value: "filter" })
        {
            return base.VisitChildren(node, context);
        }

        var enclosingReceiver = context.Receiver;
        var receiver = new FieldSelectionMapValidatorContext.FunctionReceiver(node.Receiver, null);
        context.Receiver = receiver;
        var action = Visit(node.Receiver, node, context);
        context.Receiver = enclosingReceiver;

        if (action.Kind == SyntaxVisitorActionKind.Break)
        {
            return Break;
        }

        if (receiver.Types.Count == 0)
        {
            if (receiver.HasInvalidProjectedTerminal)
            {
                enclosingReceiver?.MarkInvalidTerminal(node, context.Nodes.Skip(1));
                return Continue;
            }

            return Visit(node.ListValueSelection, node, context);
        }

        foreach (var type in receiver.Types)
        {
            var outputDepth = context.OutputTypes.Count;
            var enclosingProjection = context.KnownFilterProjection;
            context.OutputTypes.Push(type);
            context.KnownFilterProjection = node.ListValueSelection;
            action = Visit(node.ListValueSelection, node, context);
            context.KnownFilterProjection = enclosingProjection;

            while (context.OutputTypes.Count > outputDepth)
            {
                context.OutputTypes.Pop();
            }

            if (action.Kind == SyntaxVisitorActionKind.Break)
            {
                return Break;
            }
        }

        return Continue;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        LambdaNode node,
        FieldSelectionMapValidatorContext context)
    {
        var enclosingBinding = context.Lambda;

        if (context.LambdaReceiverTypes is not { Count: > 0 } receiverTypes)
        {
            context.Lambda = new(node.Parameter.Value, null, enclosingBinding);
            var action = Visit(node.Body, node, context);
            context.Lambda = enclosingBinding;
            return action;
        }

        foreach (var receiverType in receiverTypes)
        {
            var elementType = receiverType.NullableType() is ListType list
                ? list.ElementType
                : receiverType;
            context.Lambda = new(node.Parameter.Value, elementType, enclosingBinding);
            var action = Visit(node.Body, node, context);
            context.Lambda = enclosingBinding;

            if (action.Kind == SyntaxVisitorActionKind.Break)
            {
                return Break;
            }
        }

        return Continue;
    }

    private static PathNode? GetPath(IFieldSelectionMapSyntaxNode node)
        => node switch
        {
            PathNode path => path,
            PathObjectValueSelectionNode pathObject => pathObject.Path,
            PathListValueSelectionNode pathList => pathList.Path,
            _ => null
        };

    private void ValidateForEachContextType(
        IFieldSelectionMapSyntaxNode node,
        PathNode contextPath,
        ImmutableArray<ITypeDefinition> contextTypes,
        FieldSelectionMapValidatorContext context)
    {
        foreach (var contextType in contextTypes)
        {
            var contextTypeContext =
                new FieldSelectionMapValidatorContext(context, contextType, contextPath);

            Visit(node, contextTypeContext);

            context.Errors.AddRange(contextTypeContext.Errors);
            context.SelectedFields.UnionWith(contextTypeContext.SelectedFields);
        }
    }

    protected override ISyntaxVisitorAction Leave(
        IFieldSelectionMapSyntaxNode node,
        FieldSelectionMapValidatorContext context)
    {
        context.Nodes.Pop();
        return base.Leave(node, context);
    }

    protected override ISyntaxVisitorAction Enter(
        PathNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (node.ContextName is { } contextName
            && !ReferenceEquals(node, context.ResolvedContextPath))
        {
            return EnterContextPath(node, contextName, context);
        }

        if (context.GetLambdaBinding(node)?.ElementType is { } elementType)
        {
            context.OutputTypes.Push(elementType);
        }

        if (node.TypeName is { } typeName)
        {
            if (!schema.Types.TryGetType(typeName.Value, out var conditionType))
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidTypeConditionInPath,
                        node,
                        typeName));

                return Break;
            }

            var type = context.OutputTypes.Peek();

            if (HasPossibleTypeOverlap(type.AsTypeDefinition(), conditionType))
            {
                context.OutputTypes.Push(conditionType);
            }
            else
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidTypeCondition,
                        conditionType.Name,
                        type.AsTypeDefinition().Name));

                return Break;
            }
        }

        return Continue;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        PathNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (context.GetLambdaBinding(node) is null)
        {
            return base.VisitChildren(node, context);
        }

        var parameter = node.PathSegment;
        var action = ApplySegmentTypeCondition(parameter, context);

        if (action.Kind == SyntaxVisitorActionKind.Break)
        {
            return Break;
        }

        if (parameter.PathSegment is { } member)
        {
            return Visit(member, node, context);
        }

        context.TerminalTypes.Push(context.OutputTypes.Peek());
        return Continue;
    }

    private ISyntaxVisitorAction EnterContextPath(
        PathNode node,
        NameNode contextName,
        FieldSelectionMapValidatorContext context)
    {
        if (!context.ContextTypes.TryGetValue(contextName.Value, out var contextTypes)
            || contextTypes.IsDefaultOrEmpty)
        {
            context.Errors.Add(
                string.Format(FieldSelectionMapValidator_ContextNotSet, contextName.Value));

            return Break;
        }

        // Context paths without a type condition are resolved per context type before this point.
        var typeName = node.TypeName!;

        if (!schema.Types.TryGetType(typeName.Value, out var conditionType))
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_InvalidTypeConditionInPath,
                    node,
                    typeName));

            return Break;
        }

        if (conditionType is not IObjectTypeDefinition conditionObject)
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_ContextTypeConditionNotObjectType,
                    conditionType.Name,
                    contextName.Value));

            return Break;
        }

        if (!contextTypes.Any(t => SetsContext(t, conditionObject)))
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_TypeDoesNotSetContext,
                    conditionObject.Name,
                    contextName.Value));

            return Break;
        }

        context.OutputTypes.Push(conditionObject);

        return Continue;
    }

    private bool SetsContext(ITypeDefinition contextType, IObjectTypeDefinition objectType)
        => contextType.Name.Equals(objectType.Name, StringComparison.Ordinal)
            || (contextType is not IObjectTypeDefinition
                && schema.GetPossibleTypes(contextType)
                    .Any(t => t.Name.Equals(objectType.Name, StringComparison.Ordinal)));

    protected override ISyntaxVisitorAction Leave(
        PathNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (node.TypeName is not null)
        {
            context.OutputTypes.Pop();
        }

        var isLambdaPath = context.GetLambdaBinding(node) is not null;

        if (isLambdaPath)
        {
            context.OutputTypes.Pop();
        }

        var terminalType = context.TerminalTypes.Pop();

        if (context.Nodes.TryPeek(out var parent)
            && parent is PathObjectValueSelectionNode or PathListValueSelectionNode)
        {
            context.OutputTypes.Push(terminalType);
        }
        else if (!isLambdaPath)
        {
            var fieldName = terminalType.IsComplexType()
                ? node.ToString(indented: false)
                : terminalType.NullableType() is ListType && !terminalType.NamedType().IsLeafType()
                    ? GetUnselectedProjectedListField(node, terminalType, context)
                    : null;

            if (fieldName is not null && context.ReportMissingSubselections(fieldName, node, context.Nodes))
            {
                // An invalid projected read cannot supply a receiver type to a downstream call.
                return Continue;
            }
        }

        if (context.Receiver is { } receiver)
        {
            receiver.AddTerminalType(
                node,
                terminalType,
                !isLambdaPath && receiver.IsProjectedTerminal(node));
        }

        return Continue;
    }

    private static string? GetUnselectedProjectedListField(
        PathNode path,
        IType type,
        FieldSelectionMapValidatorContext context)
    {
        using var parents = context.Nodes.SkipWhile(n =>
            !FieldSelectionMapValidatorContext.FunctionReceiver.GetBranches(n).IsDefault).GetEnumerator();

        if (!parents.MoveNext())
        {
            return null;
        }

        if (parents.Current is ListValueSelectionNode)
        {
            return path.ToString(indented: false);
        }

        if (parents.Current is ObjectFieldSelectionNode)
        {
            return IsProjectedObjectField(parents) ? GetLastFieldName(path) : null;
        }

        if (parents.Current is not FunctionCallNode firstCall
            || !ReferenceEquals(firstCall.Receiver, path)
            || GetKnownCallResult(firstCall.Name.Value, type) is null)
        {
            return null;
        }

        IValueSelectionNode receiver = firstCall;
        var hasArguments = !firstCall.Arguments.IsEmpty;
        var hasParent = parents.MoveNext();
        while (hasParent && parents.Current is FunctionCallNode call
            && ReferenceEquals(call.Receiver, receiver))
        {
            receiver = call;
            hasArguments |= !call.Arguments.IsEmpty;
            hasParent = parents.MoveNext();
        }

        var isProjectedObjectField = hasParent && IsProjectedObjectField(parents);
        if ((!isProjectedObjectField && context.Receiver?.IsProjectedTerminal(path) != true)
            || (hasArguments && HasReceiverSubselection(path, receiver)))
        {
            return null;
        }

        return isProjectedObjectField ? GetLastFieldName(path) : path.ToString(indented: false);
    }

    private static bool IsProjectedObjectField(FieldSelectionMapValidatorContext context)
    {
        using var ancestors = context.Nodes.AsEnumerable().GetEnumerator();
        return ancestors.MoveNext() && IsProjectedObjectField(ancestors);
    }

    private static bool IsProjectedObjectField(IEnumerator<IFieldSelectionMapSyntaxNode> ancestors)
    {
        while (!FieldSelectionMapValidatorContext.FunctionReceiver.GetBranches(ancestors.Current).IsDefault)
        {
            if (!ancestors.MoveNext())
            {
                return false;
            }
        }

        if (ancestors.Current is not ObjectFieldSelectionNode)
        {
            return false;
        }

        while (ancestors.MoveNext())
        {
            switch (ancestors.Current)
            {
                case ObjectFieldSelectionNode or ObjectValueSelectionNode or PathObjectValueSelectionNode:
                case ChoiceValueSelectionNode or CoalesceValueSelectionNode:
                    continue;
                case ListValueSelectionNode:
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    // Only the receiver dependency can supply the terminal's children, not a sibling argument.
    private static bool HasReceiverSubselection(PathNode path, IValueSelectionNode receiver)
    {
        ISelectionNode? selection;
        if (path.ContextName is { } name)
        {
            var selections = ValueSelectionToSelectionSetRewriter.CollectContextSelections([receiver]);
            selection = selections is not null && selections.TryGetValue(name.Value, out var contextSelections)
                ? contextSelections[^1]
                : null;
        }
        else
        {
            selection = ValueSelectionToSelectionSetRewriter.Visit(receiver);
        }

        for (var segment = path.PathSegment; ; segment = segment.PathSegment)
        {
            while (selection is InlineFragmentNode fragment)
            {
                selection = fragment.SelectionSet.Selections[0];
            }

            if (selection is not FieldNode { SelectionSet: { } children })
            {
                return false;
            }

            if (segment.PathSegment is null)
            {
                return true;
            }

            selection = children.Selections[0];
        }
    }

    protected override ISyntaxVisitorAction Enter(
        PathSegmentNode node,
        FieldSelectionMapValidatorContext context)
    {
        var outputType = context.OutputTypes.Peek();
        if (outputType.NullableType() is IComplexTypeDefinition complexType)
        {
            if (!complexType.Fields.TryGetField(node.FieldName.Value, out var field))
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_FieldDoesNotExistOnType,
                        node.FieldName.Value,
                        complexType.Name));

                return Break;
            }

            context.SelectedFields.Add(field);

            if (node.Arguments.Length > 0)
            {
                ConstantArgumentValidator.Validate(
                    FieldSelectionMapValueNodeConverter.Convert(node.Arguments),
                    field,
                    context.Errors);
            }

            var receiver = context.Receiver;
            var isDirectProjectionReceiver = receiver is { IsProjectionElement: true, Node: PathNode path }
                && ReferenceEquals(context.Nodes.SkipWhile(n => n is PathSegmentNode).FirstOrDefault(), path);
            var calls = isDirectProjectionReceiver ? receiver!.DestinationCalls : context.DestinationCalls;
            var fieldNullableType = field.Type.NullableType();

            if (fieldNullableType is IComplexTypeDefinition or IUnionTypeDefinition or ListType)
            {
                if (fieldNullableType is IUnionTypeDefinition && node.TypeName is null)
                {
                    context.Errors.Add(
                        string.Format(
                            FieldSelectionMapValidator_FieldMissingTypeCondition,
                            node.FieldName.Value));

                    return Break;
                }

                if (fieldNullableType is ListType
                    && field.Type.NamedType().IsLeafType()
                    && calls is not null
                    && !context.IgnoreInputType
                    && !IsLambdaPath(context)
                    && node.PathSegment is null
                    && (isDirectProjectionReceiver
                        || GetProjectionParent(context.Nodes.SkipWhile(n => n is PathSegmentNode).Skip(1))
                            is ListValueSelectionNode)
                    && !ValidateFieldType(node, field.Type, calls, context))
                {
                    return Break;
                }

                context.OutputTypes.Push(field.Type);
            }
            else
            {
                if (node.PathSegment is not null)
                {
                    context.Errors.Add(
                        string.Format(
                            FieldSelectionMapValidator_FieldInvalidSubselections,
                            node.FieldName));

                    return Break;
                }

                if (!context.IgnoreInputType
                    && !IsLambdaPath(context)
                    && (!isDirectProjectionReceiver || calls is not null)
                    && !ValidateFieldType(node, field.Type, calls ?? [], context))
                {
                    return Break;
                }

                context.OutputTypes.Push(field.Type);
            }

            if (field.Type.IsNullableType())
            {
                context.LastNullableField = field;
            }

            if (node.PathSegment is null)
            {
                context.TerminalTypes.Push(field.Type);
            }
        }
        else
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_InvalidFieldParentType,
                    node.FieldName.Value,
                    outputType));

            return Break;
        }

        return ApplySegmentTypeCondition(node, context);
    }

    private bool ValidateFieldType(
        PathSegmentNode node,
        IType fieldType,
        ImmutableStack<string> calls,
        FieldSelectionMapValidatorContext context)
    {
        var inputType = GetDestinationType(context);

        if (disallowNullableFieldsOnPathToNonNullInputType
            && inputType.IsNonNullType()
            && context.LastNullableField is { } nullableFieldOnPath)
        {
            var printedInputType = inputType.ToTypeNode().Print(indented: false);

            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_NullableFieldOnPathToNonNullType,
                    printedInputType,
                    nullableFieldOnPath.Name));

            return false;
        }

        while (!calls.IsEmpty && GetKnownCallResult(calls.Peek(), fieldType) is { } resultType)
        {
            fieldType = resultType;
            calls = calls.Pop();
        }

        // Projected calls report invalid operands after validating their arguments.
        if (!calls.IsEmpty
            && context.Receiver is { } receiver
            && context.Nodes.SkipWhile(n => n is PathSegmentNode).FirstOrDefault() is PathNode path
            && receiver.IsProjectedTerminal(path))
        {
            return true;
        }

        if (!calls.IsEmpty || !fieldType.IsCompatibleWith(inputType))
        {
            ReportFieldTypeMismatch(node.FieldName.Value, fieldType, inputType, context);
            return false;
        }

        return true;
    }

    private static IType GetDestinationType(FieldSelectionMapValidatorContext context)
    {
        var inputType = context.InputTypes.Peek();

        return inputType.IsNullableType()
            && context.InputTypes.ElementAtOrDefault(1) is IInputObjectTypeDefinition inputObjectType
            && inputObjectType.Directives.ContainsName(OneOf)
                ? new NonNullType(inputType)
                : inputType;
    }

    private static void ReportFieldTypeMismatch(
        string field,
        IType fieldType,
        IType inputType,
        FieldSelectionMapValidatorContext context)
        => context.Errors.Add(string.Format(
            FieldSelectionMapValidator_FieldTypeMismatch,
            field,
            fieldType.ToTypeNode().Print(indented: false),
            inputType.ToTypeNode().Print(indented: false)));

    private static IType? GetKnownCallResult(string name, IType type)
        => (name, type.NullableType()) switch
        {
            ("first" or "last", ListType list) => list.ElementType,
            ("first" or "last", IScalarTypeDefinition scalar) when scalar.Name == SpecScalarNames.String.Name => type,
            ("filter", ListType) => type,
            _ => null
        };

    private static bool IsLambdaPath(FieldSelectionMapValidatorContext context)
        => context.Lambda is not null
            && context.Nodes.OfType<PathNode>().FirstOrDefault() is { } path
            && context.GetLambdaBinding(path) is not null;

    private ISyntaxVisitorAction ApplySegmentTypeCondition(
        PathSegmentNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (node.TypeName is { } typeName)
        {
            if (!schema.Types.TryGetType(typeName.Value, out var conditionType))
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidTypeConditionInPath,
                        node,
                        typeName));

                return Break;
            }

            var type = context.OutputTypes.Peek();

            if (HasPossibleTypeOverlap(type.AsTypeDefinition(), conditionType))
            {
                context.OutputTypes.Pop();
                context.OutputTypes.Push(conditionType);
            }
            else
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidTypeCondition,
                        conditionType.Name,
                        type.AsTypeDefinition().Name));

                return Break;
            }
        }

        return Continue;
    }

    private bool HasPossibleTypeOverlap(
        ITypeDefinition currentType,
        ITypeDefinition conditionType)
    {
        if (ReferenceEquals(currentType, conditionType)
            || currentType.Name.Equals(conditionType.Name, StringComparison.Ordinal))
        {
            return true;
        }

        if (conditionType is IObjectTypeDefinition conditionObject)
        {
            return schema.GetPossibleTypes(currentType).Contains(conditionObject);
        }

        if (currentType is IObjectTypeDefinition currentObject)
        {
            return schema.GetPossibleTypes(conditionType).Contains(currentObject);
        }

        var possibleConditionTypes = schema.GetPossibleTypes(conditionType).ToHashSet();

        foreach (var possibleCurrentType in schema.GetPossibleTypes(currentType))
        {
            if (possibleConditionTypes.Contains(possibleCurrentType))
            {
                return true;
            }
        }

        return false;
    }

    protected override ISyntaxVisitorAction Leave(
        PathSegmentNode node,
        FieldSelectionMapValidatorContext context)
    {
        context.OutputTypes.Pop();
        context.LastNullableField = null;

        return Continue;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectValueSelectionNode selectionNode,
        FieldSelectionMapValidatorContext context)
    {
        if (context.IgnoreInputType
            || context.InputTypes.Peek().NullableType() is not IInputObjectTypeDefinition inputType)
        {
            return Continue;
        }

        var requiredFieldNames =
            inputType.Fields
                .AsEnumerable()
                .Where(f => f is { Type: NonNullType, DefaultValue: null })
                .Select(f => f.Name)
                .ToHashSet();

        var selectedFieldNames = selectionNode.Fields.Select(f => f.Name.Value).ToImmutableHashSet();

        // For an input type with the @oneOf directive, we need to ensure that exactly one of the
        // required fields is selected.
        if (inputType.Directives.ContainsName(OneOf))
        {
            if (selectedFieldNames.Count != 1)
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidOneOfFieldSelection,
                        inputType.Name));

                return Break;
            }
        }
        // Otherwise, we need to ensure that all required fields are selected.
        else if (!selectedFieldNames.IsSupersetOf(requiredFieldNames))
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_SelectionMissingRequiredFields,
                    inputType.Name));

            return Break;
        }

        return Continue;
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectFieldSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        var currentInputType = context.InputTypes.Peek();

        if (!context.IgnoreInputType)
        {
            if (currentInputType.NullableType() is not IInputObjectTypeDefinition inputType)
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_ExpectedInputObjectType,
                        currentInputType.ToTypeNode().ToString(indented: false)));

                return Break;
            }

            if (!inputType.Fields.TryGetField(node.Name.Value, out var inputField))
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_FieldDoesNotExistOnInputType,
                        node.Name,
                        inputType.Name));

                if (IsProjectedObjectField(context))
                {
                    // Skip bypasses Leave, and no destination type was pushed.
                    context.Nodes.Pop();
                }

                return Skip;
            }

            context.InputTypes.Push(inputField.Type);
        }

        if (node.ValueSelection is null && context.OutputTypes.TryPeek(out var outputType))
        {
            if (outputType.NullableType() is not IComplexTypeDefinition complexType)
            {
                if (context.KnownFilterProjection is not { } projection
                    || !context.Nodes.TakeWhile(n => n is ObjectValueSelectionNode
                        or ObjectFieldSelectionNode
                        or ChoiceValueSelectionNode
                        or CoalesceValueSelectionNode
                        or ListValueSelectionNode).Contains(projection))
                {
                    return Continue;
                }

                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_InvalidFieldParentType,
                        node.Name.Value,
                        outputType));

                return Break;
            }

            if (!complexType.Fields.TryGetField(node.Name.Value, out var field))
            {
                context.Errors.Add(
                    string.Format(
                        FieldSelectionMapValidator_FieldDoesNotExistOnType,
                        node.Name,
                        complexType.Name));

                return IsProjectedObjectField(context) ? SkipAndLeave : Skip;
            }

            if (field.Type.IsNullableType())
            {
                context.LastNullableField = field;
            }

            context.SelectedFields.Add(field);

            if (node.Arguments.Length > 0)
            {
                ConstantArgumentValidator.Validate(
                    FieldSelectionMapValueNodeConverter.Convert(node.Arguments),
                    field,
                    context.Errors);
            }

            if (!field.Type.NamedType().IsLeafType() && IsProjectedObjectField(context))
            {
                var read = new PathNode(new PathSegmentNode(null, node.Name, node.Arguments, null, null));
                context.ReportMissingSubselections(field.Name, read, context.Nodes.Skip(1), node);
                return SkipAndLeave;
            }
        }

        return Continue;
    }

    protected override ISyntaxVisitorAction Leave(
        ObjectFieldSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        if (!context.IgnoreInputType)
        {
            context.InputTypes.Pop();
        }

        context.LastNullableField = null;

        return Continue;
    }

    protected override ISyntaxVisitorAction Leave(
        PathObjectValueSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        context.OutputTypes.Pop();

        return Continue;
    }

    protected override ISyntaxVisitorAction Leave(
        PathListValueSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        context.OutputTypes.Pop();

        return Continue;
    }

    protected override ISyntaxVisitorAction Enter(
        ListValueSelectionNode selectionNode,
        FieldSelectionMapValidatorContext context)
    {
        context.OutputTypes.TryPeek(out var outputType);
        var pathList = context.Nodes.ElementAtOrDefault(1) as PathListValueSelectionNode;

        if (pathList is not null
            && outputType?.NullableType() is ListType leafList
            && leafList.ElementType().NamedType().IsLeafType())
        {
            context.Errors.Add(
                string.Format(
                    FieldSelectionMapValidator_FieldInvalidSubselections,
                    GetLastFieldName(pathList.Path)));

            return Break;
        }

        ListType? inputList = null;
        if (UsesListDestination(selectionNode, context))
        {
            var inputType = context.InputTypes.Peek();
            inputList = inputType.NullableType() as ListType;
            if (inputList is null)
            {
                context.Errors.Add(string.Format(
                    FieldSelectionMapValidator_ExpectedListInputType,
                    inputType.ToTypeNode().Print(indented: false)));
                return Break;
            }
        }

        if (outputType is not null)
        {
            if (outputType.NullableType() is not ListType outputList)
            {
                var printedType = outputType.ToTypeNode().Print(indented: false);
                context.Errors.Add(pathList is null
                    ? string.Format(FieldSelectionMapValidator_ExpectedListOutputType, printedType)
                    : string.Format(
                        FieldSelectionMapValidator_FieldExpectedListType,
                        GetLastFieldName(pathList.Path),
                        printedType));
                return Break;
            }

            context.OutputTypes.Push(outputList.ElementType());
        }

        if (inputList is not null)
        {
            context.InputTypes.Push(inputList.ElementType());
        }

        return Continue;
    }

    protected override ISyntaxVisitorAction VisitChildren(
        ListValueSelectionNode node,
        FieldSelectionMapValidatorContext context)
    {
        var ignoreInputType = context.IgnoreInputType;
        var enclosingCalls = context.DestinationCalls;
        if (IsReceiverProjection(node, context))
        {
            context.DestinationCalls = context.Receiver!.DestinationCalls;
            context.IgnoreInputType |= context.DestinationCalls is null;
        }

        if (context.DestinationCalls is { IsEmpty: false } calls)
        {
            context.DestinationCalls = GetCallsAfterListEndpoint(calls) ?? [];
        }

        var action = base.VisitChildren(node, context);
        context.DestinationCalls = enclosingCalls;
        context.IgnoreInputType = ignoreInputType;
        return action;
    }

    private static bool UsesListDestination(ListValueSelectionNode node, FieldSelectionMapValidatorContext context)
    {
        if (context.IgnoreInputType)
        {
            return false;
        }

        return IsReceiverProjection(node, context)
            ? context.Receiver!.DestinationCalls is { } calls && GetCallsAfterListEndpoint(calls) is null
            : GetCallsAfterListEndpoint(context.DestinationCalls) is null;
    }

    // Filters retain the projected list. An endpoint consumes it and passes the remaining calls to its elements.
    private static ImmutableStack<string>? GetCallsAfterListEndpoint(ImmutableStack<string>? calls)
    {
        while (calls is { IsEmpty: false })
        {
            if (calls.Peek() is "first" or "last")
            {
                return calls.Pop();
            }

            calls = calls.Pop();
        }

        return null;
    }

    private static bool IsReceiverProjection(ListValueSelectionNode node, FieldSelectionMapValidatorContext context)
        => context.Receiver?.Node switch
        {
            PathListValueSelectionNode projection => ReferenceEquals(projection.ListValueSelection, node),
            FunctionCallListValueSelectionNode projection => ReferenceEquals(projection.ListValueSelection, node),
            _ => false
        };

    private static string GetLastFieldName(PathNode path)
    {
        var segment = path.PathSegment;

        while (segment.PathSegment is { } next)
        {
            segment = next;
        }

        return segment.FieldName.Value;
    }

    protected override ISyntaxVisitorAction Leave(
        ListValueSelectionNode selectionNode,
        FieldSelectionMapValidatorContext context)
    {
        if (UsesListDestination(selectionNode, context))
        {
            context.InputTypes.Pop();
        }

        context.OutputTypes.TryPop(out _);

        return Continue;
    }
}

public sealed class FieldSelectionMapValidatorContext
{
    public FieldSelectionMapValidatorContext(
        IType inputType,
        IType outputType,
        IReadOnlyDictionary<string, ImmutableArray<ITypeDefinition>> contextTypes)
    {
        InputTypes.Push(inputType);
        OutputTypes.Push(outputType);
        ContextTypes = contextTypes;
    }

    // A null output type starts validation in an opaque projection.
    internal FieldSelectionMapValidatorContext(
        FieldSelectionMapValidatorContext parent,
        ITypeDefinition? contextType,
        PathNode? resolvedContextPath)
    {
        foreach (var inputType in parent.InputTypes.Reverse())
        {
            InputTypes.Push(inputType);
        }

        if (contextType is not null)
        {
            OutputTypes.Push(contextType);
        }

        ContextTypes = parent.ContextTypes;
        ResolvedContextPath = resolvedContextPath;
        Lambda = parent.Lambda;
        LambdaReceiverTypes = parent.LambdaReceiverTypes;
        Receiver = parent.Receiver;
        IgnoreInputType = parent.IgnoreInputType;
        DestinationCalls = parent.DestinationCalls;
    }

    internal LambdaBinding? Lambda { get; set; }

    internal HashSet<IType>? LambdaReceiverTypes { get; set; }

    internal FunctionReceiver? Receiver { get; set; }

    internal ListValueSelectionNode? KnownFilterProjection { get; set; }

    internal bool IgnoreInputType { get; set; }

    private Dictionary<IFieldSelectionMapSyntaxNode, List<(
        IFieldSelectionMapSyntaxNode Arm,
        ListValueSelectionNode Projection,
        ITypeDefinition? Scope,
        LambdaBinding? Lambda,
        ImmutableStack<string> Slot,
        ImmutableStack<PathNode> Source)>>? _missingSubselections;

    // Returns whether the invalid read belongs to a projected element.
    internal bool ReportMissingSubselections(
        string fieldName,
        PathNode read,
        IEnumerable<IFieldSelectionMapSyntaxNode> ancestors,
        ObjectFieldSelectionNode? shorthand = null)
    {
        var child = (IFieldSelectionMapSyntaxNode?)shorthand ?? read;
        var slot = ImmutableStack<string>.Empty;
        if (shorthand is not null)
        {
            slot = slot.Push(shorthand.Name.Value);
        }

        var source = ImmutableStack<PathNode>.Empty.Push(read);
        var scopeDepth = 0;
        List<(IFieldSelectionMapSyntaxNode Group,
            IFieldSelectionMapSyntaxNode Arm,
            int ScopeDepth,
            ImmutableStack<string> Slot,
            ImmutableStack<PathNode> Source)>? alternatives = null;

        foreach (var parent in ancestors)
        {
            switch (parent)
            {
                case ListValueSelectionNode projection:
                    if (alternatives is null || !IsRepeatedProjectedRead(alternatives, projection))
                    {
                        AddError();
                    }

                    Receiver?.MarkInvalidTerminal(read, ancestors);
                    return true;
                case ChoiceValueSelectionNode or CoalesceValueSelectionNode:
                    (alternatives ??= []).Add((parent, child, scopeDepth, slot, source));
                    break;
                case ObjectFieldSelectionNode field:
                    slot = slot.Push(field.Name.Value);
                    break;
                case PathObjectValueSelectionNode pathObject:
                    source = source.Push(pathObject.Path);
                    scopeDepth++;
                    break;
                case ObjectValueSelectionNode:
                case FunctionCallNode call when ReferenceEquals(call.Receiver, child):
                    break;
                default:
                    AddError();
                    return false;
            }

            child = parent;
        }

        AddError();
        return false;

        void AddError()
            => Errors.Add(string.Format(FieldSelectionMapValidator_FieldMissingSubselections, fieldName));
    }

    private bool IsRepeatedProjectedRead(
        List<(IFieldSelectionMapSyntaxNode Group,
            IFieldSelectionMapSyntaxNode Arm,
            int ScopeDepth,
            ImmutableStack<string> Slot,
            ImmutableStack<PathNode> Source)> alternatives,
        ListValueSelectionNode projection)
    {
        _missingSubselections ??= [with(ReferenceEqualityComparer.Instance)];
        var repeated = false;

        foreach (var (group, arm, scopeDepth, slot, source) in alternatives)
        {
            // Each enclosing path object contributes one output type below the alternative.
            var scope = OutputTypes.ElementAtOrDefault(scopeDepth)?.AsTypeDefinition();
            if (!_missingSubselections.TryGetValue(group, out var reads))
            {
                _missingSubselections[group] = reads = [];
            }

            repeated |= reads.Any(previous => !ReferenceEquals(previous.Arm, arm)
                && ReferenceEquals(previous.Projection, projection)
                && ReferenceEquals(previous.Scope, scope)
                && ReferenceEquals(previous.Lambda, Lambda)
                && previous.Slot.SequenceEqual(slot, StringComparer.Ordinal)
                && SameRead(previous.Source, source));
            reads.Add((arm, projection, scope, Lambda, slot, source));
        }

        return repeated;
    }

    private bool SameRead(ImmutableStack<PathNode> left, ImmutableStack<PathNode> right)
    {
        using var x = GetSourceSegments(left).GetEnumerator();
        using var y = GetSourceSegments(right).GetEnumerator();

        while (x.MoveNext())
        {
            if (!y.MoveNext())
            {
                return false;
            }

            var (a, leftContext, leftInputCondition, leftBinding) = x.Current;
            var (b, rightContext, rightInputCondition, rightBinding) = y.Current;
            if (leftContext != rightContext
                || leftInputCondition != rightInputCondition
                || !ReferenceEquals(leftBinding, rightBinding)
                || a.FieldName.Value != b.FieldName.Value
                || a.Arguments.Length != b.Arguments.Length
                || (a.Arguments.Length > 0 && !FieldSelectionMapValueNodeConverter.Convert(a.Arguments)
                    .OrderBy(argument => argument.Name.Value, StringComparer.Ordinal)
                    .SequenceEqual(
                        FieldSelectionMapValueNodeConverter.Convert(b.Arguments)
                            .OrderBy(argument => argument.Name.Value, StringComparer.Ordinal),
                        SyntaxComparer.BySyntax)))
            {
                return false;
            }
        }

        return !y.MoveNext();
    }

    private IEnumerable<(PathSegmentNode Segment, string? Context, string? InputCondition, LambdaBinding? Binding)>
        GetSourceSegments(ImmutableStack<PathNode> source)
    {
        while (!source.IsEmpty)
        {
            source = source.Pop(out var path);
            var segment = path.PathSegment;
            // The terminal read is either outside a lambda binding or synthesized from shorthand.
            var binding = source.IsEmpty ? null : GetLambdaBinding(path);
            yield return (segment, path.ContextName?.Value, path.TypeName?.Value, binding);

            while (segment.PathSegment is { } next)
            {
                yield return (next, null, segment.TypeName?.Value, null);
                segment = next;
            }
        }
    }

    // Known calls in receiver order. Null denotes an opaque result.
    internal ImmutableStack<string>? DestinationCalls { get; set; }

    internal LambdaBinding? GetLambdaBinding(PathNode path)
    {
        if (path.ContextName is null)
        {
            for (var binding = Lambda; binding is not null; binding = binding.Enclosing)
            {
                if (path.PathSegment.FieldName.Value.Equals(binding.Parameter, StringComparison.Ordinal))
                {
                    return binding;
                }
            }
        }

        return null;
    }

    internal sealed record LambdaBinding(string Parameter, IType? ElementType, LambdaBinding? Enclosing);

    internal sealed class FunctionReceiver(IValueSelectionNode node, ImmutableStack<string>? destinationCalls)
    {
        public IValueSelectionNode Node { get; } = node;

        public ImmutableStack<string>? DestinationCalls { get; } = destinationCalls;

        public bool IsProjectionElement { get; init; }

        public HashSet<IType> ProjectedTypes { get; } = [];

        public HashSet<IType> Types { get; } = [];

        public bool HasInvalidProjectedTerminal { get; private set; }

        public void MarkInvalidTerminal(
            IValueSelectionNode selection,
            IEnumerable<IFieldSelectionMapSyntaxNode> ancestors)
        {
            if (HasInvalidProjectedTerminal || GetTerminalListDepth(Node, selection, 0) is not null)
            {
                HasInvalidProjectedTerminal = true;
                return;
            }

            foreach (var ancestor in ancestors)
            {
                switch (ancestor)
                {
                    case ObjectValueSelectionNode or PathObjectValueSelectionNode
                        or PathListValueSelectionNode or FunctionCallListValueSelectionNode:
                        if (GetTerminalListDepth(Node, (IValueSelectionNode)ancestor, 0) is not null)
                        {
                            HasInvalidProjectedTerminal = true;
                            return;
                        }

                        break;
                    case ObjectFieldSelectionNode or ChoiceValueSelectionNode
                        or CoalesceValueSelectionNode or ListValueSelectionNode:
                        break;
                    default:
                        return;
                }
            }
        }

        public bool IsProjectedTerminal(PathNode path)
            => GetTerminalListDepth(Node, path, 0) is { } depth && (depth > 0 || IsProjectionElement);

        public void AddTerminalType(IValueSelectionNode selection, IType type, bool isProjected)
        {
            if (GetTerminalListDepth(Node, selection, 0) is not { } depth)
            {
                return;
            }

            for (var i = 0; i < depth; i++)
            {
                type = new ListType(type);
            }

            Types.Add(type);

            if (isProjected)
            {
                ProjectedTypes.Add(type);
            }
        }

        internal static ImmutableArray<IValueSelectionNode> GetBranches(IFieldSelectionMapSyntaxNode node)
            => node switch
            {
                ChoiceValueSelectionNode choice => choice.Branches,
                CoalesceValueSelectionNode coalesce => coalesce.Branches,
                _ => default
            };

        private static int? GetTerminalListDepth(IValueSelectionNode node, IValueSelectionNode terminal, int depth)
        {
            while (true)
            {
                if (ReferenceEquals(node, terminal))
                {
                    return depth;
                }

                switch (node)
                {
                    case PathListValueSelectionNode projection:
                        node = projection.ListValueSelection;
                        break;
                    case FunctionCallListValueSelectionNode projection:
                        node = projection.ListValueSelection;
                        break;
                    case ListValueSelectionNode list:
                        node = list.ElementSelection;
                        depth++;
                        break;
                    default:
                        var branches = GetBranches(node);
                        if (branches.IsDefault)
                        {
                            return null;
                        }

                        foreach (var branch in branches)
                        {
                            if (GetTerminalListDepth(branch, terminal, depth) is { } branchDepth)
                            {
                                return branchDepth;
                            }
                        }

                        return null;
                }
            }
        }
    }

    public IReadOnlyDictionary<string, ImmutableArray<ITypeDefinition>> ContextTypes { get; }

    internal PathNode? ResolvedContextPath { get; }

    public Stack<IFieldSelectionMapSyntaxNode> Nodes { get; } = [];

    public Stack<IType> InputTypes { get; } = [];

    public Stack<IType> OutputTypes { get; } = [];

    public Stack<IType> TerminalTypes { get; } = [];

    public IOutputFieldDefinition? LastNullableField { get; set; }

    public HashSet<IOutputFieldDefinition> SelectedFields { get; } = [];

    public List<string> Errors { get; } = [];
}
