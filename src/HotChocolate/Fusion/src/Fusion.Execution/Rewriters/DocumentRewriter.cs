using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Planning;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution.Rewriters;

public sealed partial class DocumentRewriter(
    FusionSchemaDefinition schema,
    bool removeStaticallyExcludedSelections = false)
{
    private static readonly FieldNode s_typeNameField =
        new(
            null,
            new NameNode(IntrospectionFieldNames.TypeName),
            null,
            [new DirectiveNode("fusion__empty")],
            ImmutableArray<ArgumentNode>.Empty,
            null);

    internal static ClientConditionDocument? CaptureClientConditions(DocumentNode document, string? operationName)
    {
        var operation = document.GetOperation(operationName);
        List<string>? variables = null;
        foreach (var variable in operation.VariableDefinitions)
        {
            if (variable.Type is NamedTypeNode { Name.Value: "Boolean" })
            {
                (variables ??= []).Add(variable.Variable.Name.Value);
            }
        }

        if (variables is null)
        {
            return null;
        }

        var fragments = CreateFragmentLookup(document);
        var candidates = new HashSet<string>(variables, StringComparer.Ordinal);
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        FindConditionVariables(operation.SelectionSet);
        return referenced.Count == 0 ? null : new ClientConditionDocument(operation.SelectionSet, fragments, referenced);

        void FindConditionVariables(SelectionSetNode set)
        {
            foreach (var selection in set.Selections)
            {
                if (selection.Directives.Any(d => d is
                    { Name.Value: "skip", Arguments: [{ Value: BooleanValueNode { Value: true } }] }))
                {
                    continue;
                }

                foreach (var directive in selection.Directives)
                {
                    if (directive is { Name.Value: "skip" or "include", Arguments: [{ Value: VariableNode variable }] }
                        && candidates.Contains(variable.Name.Value))
                    {
                        referenced.Add(variable.Name.Value);
                    }
                }

                if (selection is FieldNode { SelectionSet: { } children })
                {
                    FindConditionVariables(children);
                }
                else if (selection is InlineFragmentNode inline)
                {
                    FindConditionVariables(inline.SelectionSet);
                }
                else if (selection is FragmentSpreadNode spread && visited.Add(spread.Name.Value))
                {
                    FindConditionVariables(fragments[spread.Name.Value].SelectionSet);
                }
            }
        }
    }

    public DocumentNode RewriteDocument(DocumentNode document, string? operationName = null)
    {
        var operation = document.GetOperation(operationName);
        var operationType = schema.GetOperationType(operation.Operation);
        var fragmentLookup = CreateFragmentLookup(document);

        var newSelectionSet = operation.Operation is OperationType.Mutation
            ? RewriteMutationSelectionSet(operation.SelectionSet, operationType, fragmentLookup)
            : RewriteSelectionSet(operation.SelectionSet, operationType, fragmentLookup);

        var newOperation = new OperationDefinitionNode(
            null,
            operation.Name,
            operation.Description,
            operation.Operation,
            operation.VariableDefinitions,
            RewriteDirectives(operation.Directives),
            newSelectionSet);

        return new DocumentNode([newOperation]);
    }

    private SelectionSetNode RewriteSelectionSet(
        SelectionSetNode selectionSetNode,
        ITypeDefinition type,
        Dictionary<string, FragmentDefinitionNode>? fragmentLookup)
    {
        var context = new Context(null, null, null, type, null, null, fragmentLookup ?? []);

        CollectSelections(selectionSetNode, context);

        var newSelections = RewriteSelections(context) ?? [s_typeNameField];

        return new SelectionSetNode(newSelections);
    }

    #region Collecting

    private void CollectSelections(SelectionSetNode selectionSet, Context context)
    {
        foreach (var selection in selectionSet.Selections)
        {
            if (removeStaticallyExcludedSelections && IsStaticallySkipped(selection))
            {
                continue;
            }

            switch (selection)
            {
                case FieldNode field:
                    CollectField(field, context);
                    break;

                case InlineFragmentNode inlineFragment:
                    CollectInlineFragment(inlineFragment, context);
                    break;

                case FragmentSpreadNode fragmentSpread:
                    CollectFragmentSpread(fragmentSpread, context);
                    break;
            }
        }
    }

    private void CollectField(FieldNode fieldNode, Context context)
    {
        var (conditional, _, directives) = DivideDirectives(
            fieldNode,
            HotChocolate.Types.DirectiveLocation.Field);

        if (conditional is not null)
        {
            if (IsStaticallySkipped(conditional, context, out conditional))
            {
                return;
            }

            if (conditional is not null)
            {
                context = context.GetOrAddConditionalContext(conditional);
            }
        }

        var fieldName = fieldNode.Name.Value;
        ITypeDefinition? fieldType = null;

        if (fieldNode.SelectionSet is not null && context.Type is IComplexTypeDefinition complexType)
        {
            if (!complexType.Fields.TryGetField(fieldName, out var field))
            {
                throw ThrowHelper.FieldDoesNotExistOnType(fieldNode, complexType.Name);
            }

            fieldType = field.Type.AsTypeDefinition();
        }

        fieldNode = new FieldNode(
            fieldNode.Name,
            fieldNode.Alias,
            directives ?? [],
            RewriteArguments(fieldNode.Arguments),
            fieldNode.SelectionSet);

        var fieldContext = GetOrAddContextForField(context, fieldNode, fieldType);

        if (fieldContext is not null && fieldNode.SelectionSet is not null)
        {
            CollectSelections(fieldNode.SelectionSet, fieldContext);
        }
    }

    private void CollectInlineFragment(InlineFragmentNode inlineFragment, Context context)
    {
        ITypeDefinition? typeCondition;

        if (inlineFragment.TypeCondition is null)
        {
            typeCondition = context.Type;
        }
        else
        {
            var typeConditionName = inlineFragment.TypeCondition.Name.Value;

            if (!schema.Types.TryGetType(
                typeConditionName,
                allowInaccessibleFields: true,
                out typeCondition))
            {
                throw ThrowHelper.InvalidTypeConditionOnInlineFragment(
                    inlineFragment,
                    context.Type.Name);
            }
        }

        var (conditional, defer, directives) = DivideDirectives(
            inlineFragment,
            HotChocolate.Types.DirectiveLocation.InlineFragment);

        CollectFragment(
            inlineFragment.SelectionSet,
            typeCondition,
            conditional,
            defer,
            directives,
            context);
    }

    private void CollectFragmentSpread(FragmentSpreadNode fragmentSpread, Context context)
    {
        var fragmentDefinition = context.GetFragmentDefinition(fragmentSpread);
        var typeConditionName = fragmentDefinition.TypeCondition.Name.Value;

        if (!schema.Types.TryGetType(
            typeConditionName,
            allowInaccessibleFields: true,
            out var typeCondition))
        {
            throw ThrowHelper.InvalidTypeConditionOnFragment(
                fragmentSpread,
                typeConditionName);
        }

        var (conditional, defer, directives) = DivideDirectives(
            fragmentSpread,
            HotChocolate.Types.DirectiveLocation.InlineFragment);

        CollectFragment(
            fragmentDefinition.SelectionSet,
            typeCondition,
            conditional,
            defer,
            directives,
            context);
    }

    private void CollectFragment(
        SelectionSetNode selectionSet,
        ITypeDefinition typeCondition,
        Conditional? conditional,
        Defer? defer,
        IReadOnlyList<DirectiveNode>? otherDirectives,
        Context context)
    {
        if (conditional is not null)
        {
            if (IsStaticallySkipped(conditional, context, out conditional))
            {
                return;
            }

            if (conditional is not null)
            {
                context = context.GetOrAddConditionalContext(conditional);
            }
        }

        if (defer is not null)
        {
            context = context.AddDeferContext(defer);
        }

        var isTypeRefinement = !typeCondition.IsAssignableFrom(context.Type);

        var fragmentContext = context;
        if (isTypeRefinement || otherDirectives is not null)
        {
            var inlineFragment = new InlineFragmentNode(
                null,
                isTypeRefinement
                    ? new NamedTypeNode(typeCondition.Name)
                    : null,
                otherDirectives ?? [],
                selectionSet);

            fragmentContext = GetOrAddContextForFragment(context, inlineFragment, typeCondition);
        }

        // A deferred fragment produces its own payload and is never merged with another, so each
        // occurrence is collected. Outside a defer, collecting the same fragment body into the same
        // context again is redundant, so we follow it only the first time.
        if (defer is null && !fragmentContext.TryMarkSelectionSetCollected(selectionSet))
        {
            return;
        }

        CollectSelections(selectionSet, fragmentContext);
    }

    private static Context? GetOrAddContextForField(Context context, FieldNode fieldNode, ITypeDefinition? fieldType)
    {
        if (context.IsDeferContext)
        {
            // Walk the full ancestor chain (through defer/conditional scopes, up to and
            // including the nearest non-scope ancestor) and check whether any of them
            // already contains the field.
            var ancestor = context.Parent;
            while (ancestor is not null)
            {
                if (ancestor.HasField(fieldNode, out var ancestorFieldContext))
                {
                    if (fieldNode.SelectionSet is null)
                    {
                        return null;
                    }

                    if (ancestorFieldContext is null)
                    {
                        throw new InvalidOperationException("Expected to have a field context");
                    }

                    var deferredContextBelowAncestorFieldContext =
                        RecreateScopeHierarchy(ancestorFieldContext, context, ancestor);

                    return deferredContextBelowAncestorFieldContext;
                }

                if (!ancestor.IsConditionalContext && !ancestor.IsDeferContext)
                {
                    // The non-scope boundary has been checked. Stop walking.
                    break;
                }

                ancestor = ancestor.Parent;
            }

            if (!context.HasField(fieldNode, out var fieldContext))
            {
                fieldContext = context.AddField(fieldNode, fieldType);

                context.NonDeferredContext.RecordReferenceInDeferContext(fieldNode, context);
            }

            return fieldContext;
        }

        if (context.IsConditionalContext)
        {
            var unconditionalContext = context.UnconditionalContext;

            if (unconditionalContext.HasField(fieldNode, out var unconditionalFieldContext))
            {
                if (fieldNode.SelectionSet is null)
                {
                    return null;
                }

                if (unconditionalFieldContext is null)
                {
                    throw new InvalidOperationException("Expected to have a field context");
                }

                var conditionalContextBelowUnconditionalFieldContext =
                    RecreateScopeHierarchy(unconditionalFieldContext, context, unconditionalContext);

                return conditionalContextBelowUnconditionalFieldContext;
            }

            if (!context.HasField(fieldNode, out var fieldContext))
            {
                fieldContext = context.AddField(fieldNode, fieldType);

                unconditionalContext.RecordReferenceInConditionalContext(fieldNode, context);
            }

            // Even though this is a conditional context, defer back-refs may have been
            // registered here when a nested defer's NonDeferredContext was this conditional.
            if (context.TryGetDeferContextsWithReferences(fieldNode, out var deferContextsInConditional))
            {
                foreach (var deferContext in deferContextsInConditional)
                {
                    if (fieldContext is not null
                        && deferContext.HasField(fieldNode, out var deferFieldContext)
                        && deferFieldContext is not null)
                    {
                        var deferContextBelowField =
                            RecreateScopeHierarchy(fieldContext, deferContext, context);

                        MergeContexts(deferFieldContext, deferContextBelowField);
                    }

                    deferContext.RemoveField(fieldNode);
                }

                context.RemoveReferenceToDeferContext(fieldNode);
            }

            return fieldContext;
        }
        else
        {
            if (!context.HasField(fieldNode, out var fieldContext))
            {
                fieldContext = context.AddField(fieldNode, fieldType);
            }

            if (context.TryGetConditionalContextsWithReferences(fieldNode, out var conditionalContexts))
            {
                foreach (var conditionalContext in conditionalContexts)
                {
                    if (fieldContext is not null
                        && conditionalContext.HasField(fieldNode, out var conditionalFieldContext)
                        && conditionalFieldContext is not null)
                    {
                        var conditionalContextBelowUnconditionalField =
                            RecreateScopeHierarchy(fieldContext, conditionalContext, context);

                        MergeContexts(conditionalFieldContext, conditionalContextBelowUnconditionalField);
                    }

                    conditionalContext.RemoveField(fieldNode);
                }

                context.RemoveReferenceToConditionalContext(fieldNode);
            }

            if (context.TryGetDeferContextsWithReferences(fieldNode, out var deferContexts))
            {
                foreach (var deferContext in deferContexts)
                {
                    if (fieldContext is not null
                        && deferContext.HasField(fieldNode, out var deferFieldContext)
                        && deferFieldContext is not null)
                    {
                        var deferContextBelowField =
                            RecreateScopeHierarchy(fieldContext, deferContext, context);

                        MergeContexts(deferFieldContext, deferContextBelowField);
                    }

                    deferContext.RemoveField(fieldNode);
                }

                context.RemoveReferenceToDeferContext(fieldNode);
            }

            return fieldContext;
        }
    }

    private static Context GetOrAddContextForFragment(
        Context context,
        InlineFragmentNode inlineFragmentNode,
        ITypeDefinition typeCondition)
    {
        if (context.IsDeferContext)
        {
            var ancestor = context.Parent;
            while (ancestor is not null)
            {
                if (ancestor.HasFragment(inlineFragmentNode, out var ancestorFragmentContext))
                {
                    var deferredContextBelowAncestorFragmentContext =
                        RecreateScopeHierarchy(ancestorFragmentContext, context, ancestor);

                    return deferredContextBelowAncestorFragmentContext;
                }

                if (!ancestor.IsConditionalContext && !ancestor.IsDeferContext)
                {
                    break;
                }

                ancestor = ancestor.Parent;
            }

            if (!context.HasFragment(inlineFragmentNode, out var fragmentContext))
            {
                fragmentContext = context.AddFragment(inlineFragmentNode, typeCondition);

                context.NonDeferredContext.RecordReferenceInDeferContext(inlineFragmentNode, context);
            }

            return fragmentContext;
        }

        if (context.IsConditionalContext)
        {
            var unconditionalContext = context.UnconditionalContext;

            if (unconditionalContext.HasFragment(inlineFragmentNode, out var unconditionalFragmentContext))
            {
                var conditionalContextBelowUnconditionalFragmentContext =
                    RecreateScopeHierarchy(unconditionalFragmentContext, context, unconditionalContext);

                return conditionalContextBelowUnconditionalFragmentContext;
            }

            if (!context.HasFragment(inlineFragmentNode, out var fragmentContext))
            {
                fragmentContext = context.AddFragment(inlineFragmentNode, typeCondition);

                unconditionalContext.RecordReferenceInConditionalContext(inlineFragmentNode, context);
            }

            // Even though this is a conditional context, defer back-refs may have been
            // registered here when a nested defer's NonDeferredContext was this conditional.
            if (context.TryGetDeferContextsWithReferences(inlineFragmentNode, out var deferContextsInConditional))
            {
                foreach (var deferContext in deferContextsInConditional)
                {
                    if (deferContext.HasFragment(inlineFragmentNode,
                        out var deferFragmentContext))
                    {
                        var deferContextBelowFragment =
                            RecreateScopeHierarchy(fragmentContext, deferContext, context);

                        MergeContexts(deferFragmentContext, deferContextBelowFragment);
                    }

                    deferContext.RemoveFragment(inlineFragmentNode);
                }

                context.RemoveReferenceToDeferContext(inlineFragmentNode);
            }

            return fragmentContext;
        }
        else
        {
            if (!context.HasFragment(inlineFragmentNode, out var fragmentContext))
            {
                fragmentContext = context.AddFragment(inlineFragmentNode, typeCondition);
            }

            if (context.TryGetConditionalContextsWithReferences(inlineFragmentNode, out var conditionalContexts))
            {
                foreach (var conditionalContext in conditionalContexts)
                {
                    if (conditionalContext.HasFragment(inlineFragmentNode,
                        out var conditionalFragmentContext))
                    {
                        var conditionalContextBelowUnconditionalFragment =
                            RecreateScopeHierarchy(fragmentContext, conditionalContext, context);

                        MergeContexts(conditionalFragmentContext, conditionalContextBelowUnconditionalFragment);
                    }

                    conditionalContext.RemoveFragment(inlineFragmentNode);
                }

                context.RemoveReferenceToConditionalContext(inlineFragmentNode);
            }

            if (context.TryGetDeferContextsWithReferences(inlineFragmentNode, out var deferContexts))
            {
                foreach (var deferContext in deferContexts)
                {
                    if (deferContext.HasFragment(inlineFragmentNode,
                        out var deferFragmentContext))
                    {
                        var deferContextBelowFragment =
                            RecreateScopeHierarchy(fragmentContext, deferContext, context);

                        MergeContexts(deferFragmentContext, deferContextBelowFragment);
                    }

                    deferContext.RemoveFragment(inlineFragmentNode);
                }

                context.RemoveReferenceToDeferContext(inlineFragmentNode);
            }

            return fragmentContext;
        }
    }

    /// <summary>
    /// Rebuilds the conditional and defer scope hierarchy of <paramref name="sourceContext"/>
    /// up to (but not including) <paramref name="boundary"/> into <paramref name="targetContext"/>,
    /// returning the innermost rebuilt scope context. Each defer layer becomes a fresh defer
    /// context (defers do not merge); each conditional layer is reused or created via the
    /// existing conditional dictionary on the target.
    /// </summary>
    private static Context RecreateScopeHierarchy(Context targetContext, Context sourceContext, Context boundary)
    {
        var stack = new Stack<Context>();
        var current = sourceContext;

        while (current is not null
            && !ReferenceEquals(current, boundary)
            && (current.IsConditionalContext || current.IsDeferContext))
        {
            stack.Push(current);
            current = current.Parent;
        }

        while (stack.TryPop(out var scopeContext))
        {
            if (scopeContext.IsConditionalContext)
            {
                targetContext = targetContext.GetOrAddConditionalContext(scopeContext.Conditional);
            }
            else if (scopeContext.IsDeferContext)
            {
                targetContext = targetContext.AddDeferContext(scopeContext.Defer);
            }
        }

        return targetContext;
    }

    private static void MergeContexts(Context source, Context target)
    {
        if (source.Conditionals is not null)
        {
            foreach (var (conditional, conditionalContext) in source.Conditionals)
            {
                var targetConditionalContext = target.GetOrAddConditionalContext(conditional);

                MergeContexts(conditionalContext, targetConditionalContext);
            }
        }

        if (source.Defers is not null)
        {
            foreach (var deferContext in source.Defers)
            {
                var targetDeferContext = target.AddDeferContext(deferContext.Defer!);

                MergeContexts(deferContext, targetDeferContext);
            }
        }

        if (source.Fields is not null)
        {
            foreach (var (_, fieldContextLookup) in source.Fields)
            {
                foreach (var (fieldNode, fieldContext) in fieldContextLookup)
                {
                    if (!target.HasField(fieldNode, out var targetFieldContext))
                    {
                        targetFieldContext = GetOrAddContextForField(target, fieldNode, fieldContext?.Type);
                    }

                    if (fieldContext is not null && targetFieldContext is not null)
                    {
                        MergeContexts(fieldContext, targetFieldContext);
                    }
                }
            }
        }

        if (source.Fragments is not null)
        {
            foreach (var (_, fragmentContextLookup) in source.Fragments)
            {
                foreach (var (inlineFragmentNode, fragmentContext) in fragmentContextLookup)
                {
                    if (!target.HasFragment(inlineFragmentNode, out var targetFragmentContext))
                    {
                        targetFragmentContext = GetOrAddContextForFragment(
                            target,
                            inlineFragmentNode,
                            fragmentContext.Type);
                    }

                    MergeContexts(fragmentContext, targetFragmentContext);
                }
            }
        }
    }

    private (Conditional? Conditional, Defer? Defer, IReadOnlyList<DirectiveNode>? Directives) DivideDirectives(
        IHasDirectives directiveProvider,
        HotChocolate.Types.DirectiveLocation targetLocation)
    {
        if (directiveProvider.Directives.Count == 0)
        {
            return (null, null, null);
        }

        Conditional? conditional = null;
        Defer? defer = null;
        List<DirectiveNode>? directives = null;

        foreach (var directive in directiveProvider.Directives)
        {
            if (schema.DirectiveDefinitions.TryGetDirective(directive.Name.Value, out var directiveDefinition)
                && !directiveDefinition.Locations.HasFlag(targetLocation))
            {
                continue;
            }

            var rewrittenDirective = RewriteDirective(directive);

            if (directive.Name.Value.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal))
            {
                if (directive.Arguments is [{ Value: BooleanValueNode }])
                {
                    continue;
                }

                conditional ??= new Conditional();
                conditional.Skip = rewrittenDirective;

                continue;
            }

            if (directive.Name.Value.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal))
            {
                if (directive.Arguments is [{ Value: BooleanValueNode }])
                {
                    continue;
                }

                conditional ??= new Conditional();
                conditional.Include = rewrittenDirective;

                continue;
            }

            if (directive.Name.Value.Equals(DirectiveNames.Defer.Name, StringComparison.Ordinal))
            {
                StringValueNode? label = null;
                IValueNode? ifValue = null;
                var dropDirective = false;

                foreach (var argument in directive.Arguments)
                {
                    if (argument.Name.Value.Equals(DirectiveNames.Defer.Arguments.If, StringComparison.Ordinal))
                    {
                        if (argument.Value is BooleanValueNode { Value: false })
                        {
                            dropDirective = true;
                            break;
                        }

                        if (argument.Value is BooleanValueNode { Value: true })
                        {
                            // Canonicalize: @defer(if: true) keeps its identity but the
                            // redundant `if` argument is dropped from the emitted directive.
                            continue;
                        }

                        ifValue = argument.Value;
                    }
                    else if (argument.Name.Value.Equals(DirectiveNames.Defer.Arguments.Label, StringComparison.Ordinal)
                        && argument.Value is StringValueNode labelValue)
                    {
                        label = labelValue;
                    }
                }

                if (dropDirective)
                {
                    continue;
                }

                defer = new Defer { Label = label, If = ifValue };

                continue;
            }

            directives ??= [];
            directives.Add(rewrittenDirective);
        }

        return (conditional, defer, directives);
    }

    /// <summary>
    /// Checks whether a parent context already contains an opposite conditional part
    /// with the same variable value, e.g. <c>@skip(if: $value) :: @include(if: $value)</c>.
    /// <br/>
    /// If that's the case, the child conditional will always be skipped, so we can statically
    /// skip the selection this conditional is on.
    /// <br/>
    /// Additionally, we check whether a part of the conditional already exists in a parent context.
    /// <br/>
    /// In a hierarchy like <c>@skip(if: $skip) -> something -> @skip(if: $skip)</c>,
    /// we can get rid of the second @skip, since it will always be included.
    /// </summary>
    private static bool IsStaticallySkipped(
        Conditional conditional,
        Context context,
        out Conditional? newConditional)
    {
        newConditional = conditional;

        var current = context;
        do
        {
            if (current.Conditional is { } parentConditional)
            {
                if (parentConditional.Skip is not null)
                {
                    if (newConditional.Skip?.Equals(parentConditional.Skip, SyntaxComparison.Syntax) == true)
                    {
                        // If the parent has exactly the same @skip, we can remove the new one.
                        newConditional.Skip = null;
                    }
                    else if (ConditionalDirectiveHasSameVariable(parentConditional.Skip, newConditional.Include))
                    {
                        // If the parent has a @skip with the same variable as the new @include,
                        // the new @include will never be included, so the selection its on
                        // can be statically removed.
                        return true;
                    }
                }

                if (parentConditional.Include is not null)
                {
                    if (newConditional.Include?.Equals(parentConditional.Include, SyntaxComparison.Syntax) == true)
                    {
                        // If the parent has exactly the same @include, we can remove the new one.
                        newConditional.Include = null;
                    }
                    else if (ConditionalDirectiveHasSameVariable(parentConditional.Include, newConditional.Skip))
                    {
                        // If the parent has a @include with the same variable as the new @skip,
                        // the new @skip will never be included, so the selection its on
                        // can be statically removed.
                        return true;
                    }
                }

                if (newConditional.Skip is null && newConditional.Include is null)
                {
                    // Both of the @skip and @include in the new conditional have already
                    // appeared on a parent, so we can get rid of the entire conditional.
                    newConditional = null;
                    break;
                }
            }

            current = current.Parent;
        } while (current is not null);

        return false;
    }

    private static bool ConditionalDirectiveHasSameVariable(DirectiveNode directive1, DirectiveNode? directive2)
    {
        if (directive2 is null)
        {
            return false;
        }

        var if1 = directive1.Arguments[0];
        var if2 = directive2.Arguments[0];

        return if1.Value.Equals(if2.Value, SyntaxComparison.Syntax);
    }

    private static bool IsStaticallySkipped(IHasDirectives directiveProvider)
    {
        if (directiveProvider.Directives.Count == 0)
        {
            return false;
        }

        foreach (var directive in directiveProvider.Directives)
        {
            if (directive.Name.Value.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal)
                && directive.Arguments is [{ Value: BooleanValueNode { Value: true } }])
            {
                return true;
            }

            if (directive.Name.Value.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal)
                && directive.Arguments is [{ Value: BooleanValueNode { Value: false } }])
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, FragmentDefinitionNode> CreateFragmentLookup(DocumentNode document)
    {
        var lookup = new Dictionary<string, FragmentDefinitionNode>();

        foreach (var definition in document.Definitions)
        {
            if (definition is FragmentDefinitionNode fragmentDef)
            {
                lookup.Add(fragmentDef.Name.Value, fragmentDef);
            }
        }

        return lookup;
    }

    #endregion

    #region Rewriting

    private List<ISelectionNode>? RewriteSelections(Context context)
    {
        List<ISelectionNode>? selections = null;

        if (context.Fields is not null)
        {
            foreach (var (_, fieldContextLookup) in context.Fields)
            {
                foreach (var (fieldNode, fieldContext) in fieldContextLookup)
                {
                    selections ??= [];
                    selections.Add(RewriteField(fieldNode, fieldContext));
                }
            }
        }

        if (context.Fragments is not null)
        {
            foreach (var (_, fragmentContextLookup) in context.Fragments)
            {
                foreach (var (inlineFragmentNode, fragmentContext) in fragmentContextLookup)
                {
                    selections ??= [];
                    selections.Add(RewriteInlineFragment(inlineFragmentNode, fragmentContext));
                }
            }
        }

        if (context.Conditionals is not null)
        {
            foreach (var (conditional, conditionalContext) in context.Conditionals)
            {
                var conditionalSelection = RewriteConditional(conditional, conditionalContext);

                if (conditionalSelection is null)
                {
                    continue;
                }

                selections ??= [];
                selections.Add(conditionalSelection);
            }
        }

        if (context.Defers is not null)
        {
            foreach (var deferContext in context.Defers)
            {
                var deferSelection = RewriteDeferred(deferContext);

                if (deferSelection is null)
                {
                    continue;
                }

                selections ??= [];
                selections.Add(deferSelection);
            }
        }

        return selections;
    }

    private ISelectionNode? RewriteConditional(
        Conditional conditional,
        Context context)
    {
        var conditionalSelections = RewriteSelections(context);

        if (conditionalSelections is null)
        {
            return null;
        }

        var conditionalDirectives = conditional.ToDirectives();

        // If we only have a single selection and this selection does not have directives of its own,
        // we can push the conditional directives down on it.
        // Otherwise we return an inline fragment with all the conditional selections.
        return conditionalSelections switch
        {
            [FieldNode { Directives.Count: 0 } fieldNode] => fieldNode
                .WithDirectives([.. fieldNode.Directives, .. conditionalDirectives]),
            [InlineFragmentNode { Directives.Count: 0 } inlineFragmentNode] => inlineFragmentNode
                .WithDirectives([.. inlineFragmentNode.Directives, .. conditionalDirectives]),
            _ => new InlineFragmentNode(
                null,
                null,
                conditionalDirectives.ToArray(),
                new SelectionSetNode(conditionalSelections))
        };
    }

    private InlineFragmentNode? RewriteDeferred(Context deferContext)
    {
        var deferSelections = RewriteSelections(deferContext);

        if (deferSelections is null)
        {
            return null;
        }

        var deferDirective = deferContext.Defer!.ToDirective();

        // If we only have a single type-refining inline fragment without other directives,
        // we can push the @defer directive down onto it. @defer is only valid on fragments,
        // so we never push it onto a FieldNode.
        if (deferSelections is [InlineFragmentNode { Directives.Count: 0 } inlineFragmentNode])
        {
            return inlineFragmentNode.WithDirectives([deferDirective]);
        }

        return new InlineFragmentNode(
            null,
            null,
            [deferDirective],
            new SelectionSetNode(deferSelections));
    }

    private FieldNode RewriteField(
        FieldNode fieldNode,
        Context? fieldContext)
    {
        if (fieldNode.SelectionSet is null)
        {
            return fieldNode;
        }

        if (fieldContext is null)
        {
            throw new InvalidOperationException("Expected to have field context");
        }

        var fieldSelections = RewriteSelections(fieldContext) ?? [s_typeNameField];

        return fieldNode.WithSelectionSet(new SelectionSetNode(fieldSelections));
    }

    private InlineFragmentNode RewriteInlineFragment(
        InlineFragmentNode inlineFragmentNode,
        Context fragmentContext)
    {
        var fragmentSelections = RewriteSelections(fragmentContext) ?? [s_typeNameField];

        return inlineFragmentNode.WithSelectionSet(new SelectionSetNode(fragmentSelections));
    }

    private static IReadOnlyList<DirectiveNode> RewriteDirectives(IReadOnlyList<DirectiveNode> directives)
    {
        if (directives.Count == 0)
        {
            return directives;
        }

        if (directives.Count == 1)
        {
            return ImmutableArray<DirectiveNode>.Empty.Add(RewriteDirective(directives[0]));
        }

        var buffer = new DirectiveNode[directives.Count];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = RewriteDirective(directives[i]);
        }

        return ImmutableArray.Create(buffer);
    }

    private static DirectiveNode RewriteDirective(DirectiveNode directive)
    {
        return new DirectiveNode(directive.Name.Value, RewriteArguments(directive.Arguments));
    }

    private static IReadOnlyList<ArgumentNode> RewriteArguments(IReadOnlyList<ArgumentNode> arguments)
    {
        if (arguments.Count == 0)
        {
            return arguments;
        }

        if (arguments.Count == 1)
        {
            return ImmutableArray<ArgumentNode>.Empty.Add(arguments[0].WithLocation(null));
        }

        var buffer = new ArgumentNode[arguments.Count];
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] = arguments[i].WithLocation(null);
        }

        return ImmutableArray.Create(buffer);
    }

    #endregion

    [DebuggerDisplay(
        "{Type.Name}, Fields: {Fields?.Count}, Fragments: {Fragments?.Count}, "
        + "Conditionals: {Conditionals?.Count}, Defers: {Defers?.Count}")]
    private sealed class Context(
        Context? parent,
        Context? unconditionalContext,
        Context? nonDeferredContext,
        ITypeDefinition type,
        Conditional? conditional,
        Defer? defer,
        Dictionary<string, FragmentDefinitionNode> fragmentLookup)
    {
        /// <summary>
        /// Points to the parent of this context.
        /// Null for the root context.
        /// </summary>
        public Context? Parent { get; set; } = parent;

        /// <summary>
        /// The type selections in this context are on.
        /// </summary>
        public ITypeDefinition Type { get; } = type;

        /// <summary>
        /// The selection sets already collected into this context, by reference. A fragment has
        /// the same body wherever it is spread, so collecting it into a context a second time only
        /// adds selections that merge away; skipping it keeps the work proportional to the result.
        /// Most contexts collect zero or one fragment, so the first is kept in a field and the set
        /// is only allocated once a second, different fragment is collected into the same context.
        /// </summary>
        private SelectionSetNode? _firstCollectedSelectionSet;
        private HashSet<SelectionSetNode>? _collectedSelectionSets;

        /// <summary>
        /// Records that <paramref name="selectionSet"/> is being collected into this context and
        /// returns <c>true</c> if it had not been collected here before.
        /// </summary>
        public bool TryMarkSelectionSetCollected(SelectionSetNode selectionSet)
        {
            if (_firstCollectedSelectionSet is null)
            {
                _firstCollectedSelectionSet = selectionSet;
                return true;
            }

            if (ReferenceEquals(_firstCollectedSelectionSet, selectionSet))
            {
                return false;
            }

            _collectedSelectionSets ??= new HashSet<SelectionSetNode>(ReferenceEqualityComparer.Instance);
            return _collectedSelectionSets.Add(selectionSet);
        }

        [MemberNotNullWhen(true, nameof(Conditional))]
        [MemberNotNullWhen(true, nameof(UnconditionalContext))]
        public bool IsConditionalContext { get; } = conditional is not null;

        /// <summary>
        /// Contains the conditional, if this context is conditional.
        /// </summary>
        public Conditional? Conditional { get; } = conditional;

        /// <summary>
        /// If this context is conditional, this points to the unconditional version
        /// of the context.
        /// </summary>
        public Context? UnconditionalContext { get; } = unconditionalContext;

        /// <summary>
        /// The context for a specific <see cref="DocumentRewriter.Conditional"/>.
        /// </summary>
        public Dictionary<Conditional, Context>? Conditionals { get; private set; }

        /// <summary>
        /// Provides a way to find all conditional contexts a given selection node is referenced in.
        /// </summary>
        private Dictionary<ISelectionNode, List<Context>>? ReferencesInConditionalContexts { get; set; }

        [MemberNotNullWhen(true, nameof(Defer))]
        [MemberNotNullWhen(true, nameof(NonDeferredContext))]
        public bool IsDeferContext { get; } = defer is not null;

        /// <summary>
        /// Contains the defer, if this context is a defer context.
        /// </summary>
        public Defer? Defer { get; } = defer;

        /// <summary>
        /// If this context is a defer context, this points to the nearest enclosing
        /// context that is not itself a defer (the transitive non-defer ancestor).
        /// </summary>
        public Context? NonDeferredContext { get; } = nonDeferredContext;

        /// <summary>
        /// The contexts for each <see cref="DocumentRewriter.Defer"/> occurrence.
        /// Each occurrence produces a distinct entry; defers are never merged by identity.
        /// </summary>
        public List<Context>? Defers { get; private set; }

        /// <summary>
        /// Provides a way to find all defer contexts a given selection node is referenced in.
        /// </summary>
        private Dictionary<ISelectionNode, List<Context>>? ReferencesInDeferContexts { get; set; }

        /// <summary>
        /// Provides a fast way to get all FieldNodes for the same response name.
        /// The key is the response name.
        /// </summary>
        public Dictionary<string, Dictionary<FieldNode, Context?>>? Fields { get; private set; }

        /// <summary>
        /// Provides a fast way to get all InlineFragmentNodes of the same type refinement.
        /// The key is the name of the type being refined to or an empty string
        /// for an inline fragment without type refinement.
        /// </summary>
        public Dictionary<string, Dictionary<InlineFragmentNode, Context>>? Fragments { get; private set; }

        public FragmentDefinitionNode GetFragmentDefinition(FragmentSpreadNode fragmentSpread)
        {
            if (!fragmentLookup.TryGetValue(fragmentSpread.Name.Value, out var fragmentDefinition))
            {
                throw ThrowHelper.FragmentDoesNotExist(fragmentSpread);
            }

            return fragmentDefinition;
        }

        public Context GetOrAddConditionalContext(Conditional conditional)
        {
            Conditionals ??= [];

            if (!Conditionals.TryGetValue(conditional, out var conditionalContext))
            {
                conditionalContext = new Context(
                    this,
                    GetUnconditionalContext(),
                    GetNonDeferredContext(),
                    Type,
                    conditional,
                    null,
                    fragmentLookup);

                Conditionals[conditional] = conditionalContext;
            }

            return conditionalContext;
        }

        public Context AddDeferContext(Defer defer)
        {
            var deferContext = new Context(
                this,
                GetUnconditionalContext(),
                GetNonDeferredContext(),
                Type,
                null,
                defer,
                fragmentLookup);

            Defers ??= [];
            Defers.Add(deferContext);

            return deferContext;
        }

        /// <summary>
        /// Records that <paramref name="selectionNode"/> is referenced in <paramref name="conditionalContext"/>,
        /// so we can later quickly jump there.
        /// </summary>
        public void RecordReferenceInConditionalContext(ISelectionNode selectionNode, Context conditionalContext)
        {
            ReferencesInConditionalContexts ??= new(SyntaxNodeComparer.Instance);

            if (!ReferencesInConditionalContexts.TryGetValue(selectionNode, out var conditionalContexts))
            {
                conditionalContexts = [];
                ReferencesInConditionalContexts[selectionNode] = conditionalContexts;
            }

            conditionalContexts.Add(conditionalContext);
        }

        public bool TryGetConditionalContextsWithReferences(
            ISelectionNode selectionNode,
            [NotNullWhen(true)] out List<Context>? conditionalContexts)
        {
            conditionalContexts = null;

            if (ReferencesInConditionalContexts is null)
            {
                return false;
            }

            return ReferencesInConditionalContexts.TryGetValue(selectionNode, out conditionalContexts);
        }

        public void RemoveReferenceToConditionalContext(ISelectionNode selectionNode)
        {
            ReferencesInConditionalContexts?.Remove(selectionNode);
        }

        /// <summary>
        /// Records that <paramref name="selectionNode"/> is referenced in <paramref name="deferContext"/>,
        /// so we can later quickly jump there.
        /// </summary>
        public void RecordReferenceInDeferContext(ISelectionNode selectionNode, Context deferContext)
        {
            ReferencesInDeferContexts ??= new(SyntaxNodeComparer.Instance);

            if (!ReferencesInDeferContexts.TryGetValue(selectionNode, out var deferContexts))
            {
                deferContexts = [];
                ReferencesInDeferContexts[selectionNode] = deferContexts;
            }

            deferContexts.Add(deferContext);
        }

        public bool TryGetDeferContextsWithReferences(
            ISelectionNode selectionNode,
            [NotNullWhen(true)] out List<Context>? deferContexts)
        {
            deferContexts = null;

            if (ReferencesInDeferContexts is null)
            {
                return false;
            }

            return ReferencesInDeferContexts.TryGetValue(selectionNode, out deferContexts);
        }

        public void RemoveReferenceToDeferContext(ISelectionNode selectionNode)
        {
            ReferencesInDeferContexts?.Remove(selectionNode);
        }

        public bool HasField(FieldNode fieldNode, out Context? fieldContext)
        {
            fieldContext = null;

            if (Fields is null)
            {
                return false;
            }

            var responseName = fieldNode.Alias?.Value ?? fieldNode.Name.Value;

            if (!Fields.TryGetValue(responseName, out var existingFieldContextLookup))
            {
                return false;
            }

            return existingFieldContextLookup.TryGetValue(fieldNode, out fieldContext);
        }

        public Context? AddField(FieldNode fieldNode, ITypeDefinition? fieldType)
        {
            Context? fieldContext = null;

            if (fieldNode.SelectionSet is not null && fieldType is not null)
            {
                fieldContext = new Context(
                    this,
                    GetUnconditionalContext(),
                    GetNonDeferredContext(),
                    fieldType,
                    null,
                    null,
                    fragmentLookup);
            }

            AddField(fieldNode, fieldContext);

            return fieldContext;
        }

        public void AddField(FieldNode fieldNode, Context? fieldContext)
        {
            Fields ??= [];

            var responseName = fieldNode.Alias?.Value ?? fieldNode.Name.Value;

            if (!Fields.TryGetValue(responseName, out var existingFieldContextLookup))
            {
                existingFieldContextLookup = new(FieldNodeComparer.Instance);
                Fields[responseName] = existingFieldContextLookup;
            }

            existingFieldContextLookup.Add(fieldNode, fieldContext);
        }

        public void RemoveField(FieldNode fieldNode)
        {
            if (Fields is null)
            {
                return;
            }

            var responseName = fieldNode.Alias?.Value ?? fieldNode.Name.Value;

            if (!Fields.TryGetValue(responseName, out var existingFieldContextLookup))
            {
                return;
            }

            existingFieldContextLookup.Remove(fieldNode);
        }

        public bool HasFragment(
            InlineFragmentNode inlineFragmentNode,
            [NotNullWhen(true)] out Context? fragmentContext)
        {
            fragmentContext = null;

            if (Fragments is null)
            {
                return false;
            }

            var typeName = inlineFragmentNode.TypeCondition?.Name.Value ?? string.Empty;

            if (!Fragments.TryGetValue(typeName, out var existingFragmentContextLookup))
            {
                return false;
            }

            return existingFragmentContextLookup.TryGetValue(inlineFragmentNode, out fragmentContext);
        }

        public Context AddFragment(InlineFragmentNode inlineFragmentNode, ITypeDefinition typeCondition)
        {
            var fragmentContext = new Context(
                this,
                GetUnconditionalContext(),
                GetNonDeferredContext(),
                typeCondition,
                null,
                null,
                fragmentLookup);

            AddFragment(inlineFragmentNode, fragmentContext);

            return fragmentContext;
        }

        public void AddFragment(InlineFragmentNode inlineFragmentNode, Context fragmentContext)
        {
            Fragments ??= [];

            var typeName = inlineFragmentNode.TypeCondition?.Name.Value ?? string.Empty;

            if (!Fragments.TryGetValue(typeName, out var existingFragmentContextLookup))
            {
                existingFragmentContextLookup = new(InlineFragmentNodeComparer.Instance);
                Fragments[typeName] = existingFragmentContextLookup;
            }

            existingFragmentContextLookup.Add(inlineFragmentNode, fragmentContext);
        }

        public void RemoveFragment(InlineFragmentNode inlineFragmentNode)
        {
            if (Fragments is null)
            {
                return;
            }

            var typeName = inlineFragmentNode.TypeCondition?.Name.Value ?? string.Empty;

            if (!Fragments.TryGetValue(typeName, out var existingFragmentContextLookup))
            {
                return;
            }

            existingFragmentContextLookup.Remove(inlineFragmentNode);
        }

        private Context GetUnconditionalContext()
        {
            if (IsConditionalContext)
            {
                return UnconditionalContext;
            }

            return this;
        }

        private Context GetNonDeferredContext()
        {
            if (IsDeferContext)
            {
                return NonDeferredContext;
            }

            return this;
        }
    }

    /// <summary>
    /// Holds a combination of @skip and @include.
    /// </summary>
    private sealed class Conditional
    {
        private static readonly IEqualityComparer<ISyntaxNode> s_comparer = SyntaxComparer.BySyntax;

        public DirectiveNode? Skip { get; set; }

        public DirectiveNode? Include { get; set; }

        public IEnumerable<DirectiveNode> ToDirectives()
        {
            if (Skip is not null)
            {
                yield return Skip;
            }

            if (Include is not null)
            {
                yield return Include;
            }
        }

        public override bool Equals(object? obj)
        {
            if (obj is not Conditional other)
            {
                return false;
            }

            return s_comparer.Equals(Skip, other.Skip) && s_comparer.Equals(Include, other.Include);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(GetDirectiveHashCode(Skip), GetDirectiveHashCode(Include));
        }

        public override string ToString()
        {
            var skipDirective = Skip?.ToString();
            var includeDirective = Include?.ToString();

            if (skipDirective is not null && includeDirective is not null)
            {
                return $"{skipDirective} {includeDirective}";
            }

            if (skipDirective is not null)
            {
                return skipDirective;
            }

            if (includeDirective is not null)
            {
                return includeDirective;
            }

            throw new InvalidOperationException();
        }

        private static int GetDirectiveHashCode(DirectiveNode? node)
        {
            return node is null ? 0 : s_comparer.GetHashCode(node);
        }
    }

    /// <summary>
    /// Represents a single occurrence of <c>@defer</c>. Defer instances are identity-bearing
    /// data carriers without structural equality; sibling defers are never merged.
    /// </summary>
    private sealed class Defer
    {
        public StringValueNode? Label { get; init; }

        /// <summary>
        /// The <c>if</c> argument of the directive, or <c>null</c> when the defer is
        /// unconditional. <c>@defer(if: true)</c> is canonicalized to <c>null</c>.
        /// </summary>
        public IValueNode? If { get; init; }

        public DirectiveNode ToDirective()
        {
            List<ArgumentNode>? arguments = null;

            if (If is not null)
            {
                arguments ??= [];
                arguments.Add(new ArgumentNode(DirectiveNames.Defer.Arguments.If, If));
            }

            if (Label is not null)
            {
                arguments ??= [];
                arguments.Add(new ArgumentNode(DirectiveNames.Defer.Arguments.Label, Label));
            }

            return new DirectiveNode(DirectiveNames.Defer.Name, arguments?.ToArray() ?? []);
        }
    }

    #region Comparers

    private sealed class SyntaxNodeComparer : IEqualityComparer<ISyntaxNode>
    {
        public bool Equals(ISyntaxNode? x, ISyntaxNode? y)
        {
            if (x is FieldNode xField && y is FieldNode yField)
            {
                return FieldNodeComparer.Instance.Equals(xField, yField);
            }

            if (x is InlineFragmentNode xFragment && y is InlineFragmentNode yFragment)
            {
                return InlineFragmentNodeComparer.Instance.Equals(xFragment, yFragment);
            }

            return false;
        }

        public int GetHashCode(ISyntaxNode obj)
        {
            if (obj is FieldNode field)
            {
                return FieldNodeComparer.Instance.GetHashCode(field);
            }

            if (obj is InlineFragmentNode inlineFragment)
            {
                return InlineFragmentNodeComparer.Instance.GetHashCode(inlineFragment);
            }

            throw new NotImplementedException();
        }

        public static SyntaxNodeComparer Instance { get; } = new();
    }

    private sealed class InlineFragmentNodeComparer : IEqualityComparer<InlineFragmentNode>
    {
        public bool Equals(InlineFragmentNode? x, InlineFragmentNode? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null)
            {
                return false;
            }

            if (y is null)
            {
                return false;
            }

            return SyntaxComparer.BySyntax.Equals(x.TypeCondition, y.TypeCondition)
                && Equals(x.Directives, y.Directives);
        }

        private static bool Equals(IReadOnlyList<ISyntaxNode> a, IReadOnlyList<ISyntaxNode> b)
        {
            if (a.Count == 0 && b.Count == 0)
            {
                return true;
            }

            return a.SequenceEqual(b, SyntaxComparer.BySyntax);
        }

        public int GetHashCode(InlineFragmentNode obj)
        {
            var hashCode = new HashCode();

            if (obj.TypeCondition is not null)
            {
                hashCode.Add(obj.TypeCondition.Name.Value);
            }

            for (var i = 0; i < obj.Directives.Count; i++)
            {
                hashCode.Add(SyntaxComparer.BySyntax.GetHashCode(obj.Directives[i]));
            }

            return hashCode.ToHashCode();
        }

        public static InlineFragmentNodeComparer Instance { get; } = new();
    }

    private sealed class FieldNodeComparer : IEqualityComparer<FieldNode>
    {
        public bool Equals(FieldNode? x, FieldNode? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null)
            {
                return false;
            }

            if (y is null)
            {
                return false;
            }

            return Equals(x.Alias, y.Alias)
                && x.Name.Equals(y.Name)
                && Equals(x.Directives, y.Directives)
                && Equals(x.Arguments, y.Arguments);
        }

        private static bool Equals(IReadOnlyList<ISyntaxNode> a, IReadOnlyList<ISyntaxNode> b)
        {
            if (a.Count == 0 && b.Count == 0)
            {
                return true;
            }

            return a.SequenceEqual(b, SyntaxComparer.BySyntax);
        }

        public int GetHashCode(FieldNode obj)
        {
            var hashCode = new HashCode();

            if (obj.Alias is not null)
            {
                hashCode.Add(obj.Alias.Value);
            }

            hashCode.Add(obj.Name.Value);

            for (var i = 0; i < obj.Directives.Count; i++)
            {
                hashCode.Add(SyntaxComparer.BySyntax.GetHashCode(obj.Directives[i]));
            }

            for (var i = 0; i < obj.Arguments.Count; i++)
            {
                hashCode.Add(SyntaxComparer.BySyntax.GetHashCode(obj.Arguments[i]));
            }

            return hashCode.ToHashCode();
        }

        public static FieldNodeComparer Instance { get; } = new();
    }

    #endregion
}

/// <summary>
/// Client collection input, independent of the syntax used for routing and rendering.
/// </summary>
internal sealed class ClientConditionDocument(
    SelectionSetNode root,
    Dictionary<string, FragmentDefinitionNode> fragments,
    HashSet<string> variables)
{
    internal ClientConditionScope? Bind(
        SelectionSetNode rewritten,
        IComplexTypeDefinition rootType,
        FusionSchemaDefinition schema)
    {
        var affectedVariables = new HashSet<string>(StringComparer.Ordinal);
        var relevantSubtrees = new Dictionary<SelectionSetNode, bool>(ReferenceEqualityComparer.Instance);
        var comparisons = new Dictionary<ComparisonKey, ClientConditionScope?>();
        var scope = Compare([new(root, null)], [new(rewritten, null)], rootType);
        scope?.RequestVariables = affectedVariables.ToArray();

        return scope;

        ClientConditionScope? Compare(
            IReadOnlyList<CollectionScope.Occurrence> originalOccurrences,
            IReadOnlyList<CollectionScope.Occurrence> compiledOccurrences,
            IComplexTypeDefinition type)
        {
            // Memoize input pairs within this bind, without using node identity to map client selections to compiled selections.
            var comparison = new ComparisonKey(originalOccurrences, compiledOccurrences, type.Name);
            if (comparisons.TryGetValue(comparison, out var existing))
            {
                return existing;
            }

            var original = new CollectionScope(originalOccurrences, fragments, type, schema);
            var compiled = new CollectionScope(compiledOccurrences, null, type, schema);
            var originalChecks = original.Local.Where(CanBeInvalid).ToArray();
            var compiledChecks = compiled.Local.Where(CanBeInvalid).ToArray();
            CollectionScope.Guard[]? local = null;
            if (!originalChecks.AsSpan().SequenceEqual(compiledChecks))
            {
                local = originalChecks;
                var originalSet = originalChecks.ToHashSet();
                var compiledSet = compiledChecks.ToHashSet();
                foreach (var check in originalChecks)
                {
                    if (!compiledSet.Contains(check))
                    {
                        TrackVariables(check);
                    }
                }

                foreach (var check in compiledChecks)
                {
                    if (!originalSet.Contains(check))
                    {
                        TrackVariables(check);
                    }
                }

                // Shared guards can change precedence even when neither side lost a guard.
                var originalShared = originalChecks.Where(compiledSet.Contains);
                var compiledShared = compiledChecks.Where(originalSet.Contains);
                foreach (var (before, after) in originalShared.Zip(compiledShared))
                {
                    if (before != after)
                    {
                        TrackVariables(before);
                        TrackVariables(after);
                    }
                }
            }

            Dictionary<(string ResponseName, string FieldName, string Type), ClientConditionScope>? children = null;
            foreach (var (key, occurrences) in compiled.Children)
            {
                var originalChildren = original.Children.GetValueOrDefault(key);
                if (originalChildren?.Any(ContainsRelevantCheck) != true && !occurrences.Any(ContainsRelevantCheck))
                {
                    continue;
                }

                var field = ((FusionComplexTypeDefinition)type).Fields.GetField(key.FieldName, allowInaccessibleFields: true);
                var childType = field.Type.NamedType();
                if (childType is IComplexTypeDefinition complexType)
                {
                    AddChild(complexType);
                }

                if (childType.IsAbstractType())
                {
                    foreach (var possibleType in schema.GetPossibleTypes(childType, includeInaccessible: true))
                    {
                        AddChild(possibleType);
                    }
                }

                void AddChild(IComplexTypeDefinition concreteType)
                {
                    if (Compare(originalChildren ?? [], occurrences, concreteType) is { } child)
                    {
                        (children ??= []).Add((key.ResponseName, key.FieldName, concreteType.Name), child);
                    }
                }
            }

            var result = local is null && children is null ? null : new ClientConditionScope(local, children);
            comparisons.Add(comparison, result);
            return result;
        }

        bool ContainsRelevantCheck(CollectionScope.Occurrence occurrence) => IsRelevant(occurrence.SelectionSet);

        bool IsRelevant(SelectionSetNode set)
        {
            if (!relevantSubtrees.TryGetValue(set, out var relevant))
            {
                relevant = set.Selections.Any(IsRelevantSelection);
                relevantSubtrees.Add(set, relevant);
            }

            return relevant;
        }

        bool IsRelevantSelection(ISelectionNode selection)
        {
            foreach (var directive in selection.Directives)
            {
                if (directive is { Name.Value: "skip" or "include", Arguments: [{ Value: VariableNode variable }] }
                    && variables.Contains(variable.Name.Value))
                {
                    return true;
                }
            }

            return selection switch
            {
                FieldNode { SelectionSet: { } children } => IsRelevant(children),
                InlineFragmentNode inline => IsRelevant(inline.SelectionSet),
                FragmentSpreadNode spread => IsRelevant(fragments[spread.Name.Value].SelectionSet),
                _ => false
            };
        }

        void TrackVariables(CollectionScope.Guard guard)
        {
            if (guard.Condition.Skip is { } skip && variables.Contains(skip))
            {
                affectedVariables.Add(skip);
            }

            if (guard.Condition.Include is { } include && variables.Contains(include))
            {
                affectedVariables.Add(include);
            }
        }

        bool CanBeInvalid(CollectionScope.Guard guard)
            => (guard.Condition.Skip is { } skip && variables.Contains(skip))
                || (guard.Condition.Include is { } include && variables.Contains(include));
    }

    private readonly record struct ComparisonKey(
        IReadOnlyList<CollectionScope.Occurrence> Original,
        IReadOnlyList<CollectionScope.Occurrence> Compiled,
        string Type)
    {
        public bool Equals(ComparisonKey other)
            => Type.Equals(other.Type, StringComparison.Ordinal)
                && OccurrencesEqual(Original, other.Original)
                && OccurrencesEqual(Compiled, other.Compiled);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Type, StringComparer.Ordinal);
            AddOccurrences(ref hash, Original);
            AddOccurrences(ref hash, Compiled);
            return hash.ToHashCode();
        }

        private static bool OccurrencesEqual(
            IReadOnlyList<CollectionScope.Occurrence> left,
            IReadOnlyList<CollectionScope.Occurrence> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (var i = 0; i < left.Count; i++)
            {
                if (!ReferenceEquals(left[i].SelectionSet, right[i].SelectionSet) || left[i].Guard != right[i].Guard)
                {
                    return false;
                }
            }

            return true;
        }

        private static void AddOccurrences(ref HashCode hash, IReadOnlyList<CollectionScope.Occurrence> occurrences)
        {
            hash.Add(occurrences.Count);
            for (var i = 0; i < occurrences.Count; i++)
            {
                var occurrence = occurrences[i];
                hash.Add(RuntimeHelpers.GetHashCode(occurrence.SelectionSet));
                hash.Add(occurrence.Guard);
            }
        }
    }
}

internal sealed class ClientConditionScope(
    CollectionScope.Guard[]? local,
    Dictionary<(string ResponseName, string FieldName, string Type), ClientConditionScope>? children)
{
    internal string[] RequestVariables { get; set; } = [];

    internal bool HasLocalChecks => local is not null;

    internal ClientConditionScope? ForField(Selection selection, IComplexTypeDefinition type)
        => children?.GetValueOrDefault((selection.ResponseName, selection.Field.Name, type.Name));

    internal bool HasNullVariable(IVariableValueCollection values)
    {
        foreach (var variable in RequestVariables)
        {
            if (IncludeCondition.IsNull(values, variable))
            {
                return true;
            }
        }

        return false;
    }

    internal IncludeCondition? FindInvalid(IVariableValueCollection values)
    {
        foreach (var guard in local.AsSpan())
        {
            if ((guard.Parent is null || guard.Parent.IsIncluded(values))
                && guard.Condition.Evaluate(values, out _) is ConditionState.Invalid)
            {
                return guard.Condition;
            }
        }

        return null;
    }
}

internal sealed class CollectionScope
{
    private readonly Dictionary<string, FragmentDefinitionNode>? _fragments;
    private readonly HashSet<(string Name, Guard? Guard)> _visitedFragments = [];
    private readonly HashSet<Guard> _guards = [];

    internal CollectionScope(
        IReadOnlyList<Occurrence> occurrences,
        Dictionary<string, FragmentDefinitionNode>? fragments,
        IComplexTypeDefinition type,
        FusionSchemaDefinition schema)
    {
        _fragments = fragments;
        foreach (var occurrence in occurrences)
        {
            Collect(occurrence.SelectionSet, occurrence.Guard, type, schema);
        }
    }

    internal List<Guard> Local { get; } = [];

    internal Dictionary<(string ResponseName, string FieldName), List<Occurrence>> Children { get; } = [];

    private void Collect(
        SelectionSetNode selectionSet,
        Guard? parent,
        IComplexTypeDefinition type,
        FusionSchemaDefinition schema)
    {
        foreach (var selection in selectionSet.Selections)
        {
            var directives = selection.Directives;
            if (selection is FragmentSpreadNode spread)
            {
                var fragment = _fragments![spread.Name.Value];
                if (TryCollect(directives, parent, out var guard)
                    && Applies(fragment.TypeCondition)
                    && _visitedFragments.Add((spread.Name.Value, guard)))
                {
                    Collect(fragment.SelectionSet, guard, type, schema);
                }
            }
            else if (selection is InlineFragmentNode inline)
            {
                // The compiled check tests the type first; client collection tests the directive first.
                var applies = Applies(inline.TypeCondition);
                if ((_fragments is not null || applies)
                    && TryCollect(directives, parent, out var guard)
                    && applies)
                {
                    Collect(inline.SelectionSet, guard, type, schema);
                }
            }
            else if (selection is FieldNode field
                && TryCollect(directives, parent, out var guard)
                && field.SelectionSet is { } children)
            {
                var key = (field.Alias?.Value ?? field.Name.Value, field.Name.Value);
                if (!Children.TryGetValue(key, out var childOccurrences))
                {
                    childOccurrences = [];
                    Children.Add(key, childOccurrences);
                }

                childOccurrences.Add(new Occurrence(children, guard));
            }
        }

        bool Applies(NamedTypeNode? condition)
            => condition is null
                || condition.Name.Value.Equals(type.Name, StringComparison.Ordinal)
                || (schema.Types.TryGetType(condition.Name.Value, allowInaccessibleFields: true, out var conditionType)
                    && conditionType.IsAssignableFrom(type));
    }

    private bool TryCollect(IReadOnlyList<DirectiveNode> directives, Guard? parent, out Guard? guard)
    {
        string? skip = null;
        string? include = null;
        var excluded = false;
        foreach (var directive in directives)
        {
            if (directive.Name.Value.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal))
            {
                if (directive.Arguments is [{ Value: BooleanValueNode { Value: true } }])
                {
                    guard = null;
                    return false;
                }

                if (directive.Arguments is [{ Value: VariableNode variable }])
                {
                    skip = variable.Name.Value;
                }
            }
            else if (directive.Name.Value.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal))
            {
                if (directive.Arguments is [{ Value: BooleanValueNode { Value: false } }])
                {
                    excluded = true;
                }
                else if (directive.Arguments is [{ Value: VariableNode variable }])
                {
                    include = variable.Name.Value;
                }
            }
        }

        guard = parent;
        if (skip is not null || include is not null)
        {
            guard = new Guard(new IncludeCondition(skip, include), parent);
            if (_guards.Add(guard))
            {
                Local.Add(guard);
            }
        }

        return !excluded;
    }

    internal sealed record Occurrence(SelectionSetNode SelectionSet, Guard? Guard);

    internal sealed record Guard(IncludeCondition Condition, Guard? Parent)
    {
        internal bool IsIncluded(IVariableValueCollection values)
        {
            for (var current = this; current is not null; current = current.Parent)
            {
                if (current.Condition.Evaluate(values, out _) is not ConditionState.Included)
                {
                    return false;
                }
            }

            return true;
        }
    }
}
