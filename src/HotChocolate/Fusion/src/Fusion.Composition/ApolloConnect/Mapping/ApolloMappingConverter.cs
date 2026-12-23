using System.Collections.Immutable;
using HotChocolate.Fusion.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Lowers a parsed Apollo connector mapping into native field selection map text.
/// </summary>
internal sealed class ApolloMappingConverter(
    string source,
    IReadOnlyDictionary<string, IValueSelectionNode> bindings)
{
    private const string Prefix = "fusion__apollo_";
    private const string SpreadGuard = "spread_guard";

    // The public methods of the Apollo mapping language: the 41 names of
    // apollographql/router v2.19.2 (d6c2dd756e), ArrowMethod::is_public in
    // apollo-federation/src/connectors/json_selection/methods.rs:280-328. The tag gates no method
    // by connect version, so one set serves v0.1 to v0.4.
    private static readonly HashSet<string> s_methods =
    [
        with(StringComparer.Ordinal),
        "as", "echo", "map", "match", "first", "last", "slice", "size", "entries", "jsonParse",
        "jsonStringify", "joinNotNull", "filter", "find", "gte", "lte", "eq", "ne", "or", "and",
        "gt", "lt", "not", "in", "contains", "get", "toString", "parseInt", "add", "sub", "mul",
        "div", "mod", "keysToCamelCase", "keysToCamelCaseDeep", "split", "trim", "trimStart",
        "trimEnd", "withWarning", "withError"
    ];

    private readonly HashSet<PathNode> _parameters = [];
    private int _nextParameter;
    private bool _lastObjectIsOrdered;

    /// <summary>
    /// Converts a mapping using the longest matching external variable path and the output type,
    /// if the caller knows it. Binding keys include the leading dollar sign.
    /// </summary>
    public static string Convert(
        ApolloMappingDocumentNode apolloAst,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        string source,
        IType? targetType)
        => ConvertCore(apolloAst, bindings, source, targetType, template: false);

    public static string ConvertTemplateExpression(
        ApolloMappingDocumentNode apolloAst,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        string source)
        => ConvertCore(apolloAst, bindings, source, null, template: true);

    private static string ConvertCore(
        ApolloMappingDocumentNode apolloAst,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        string source,
        IType? targetType,
        bool template)
    {
        var converter = new ApolloMappingConverter(source, bindings);
        var scope = new Scope(null, ImmutableDictionary.Create<string, PathNode>());
        IValueSelectionNode result;

        if (apolloAst.Selection is { } selection)
        {
            result = converter.ConvertObject(selection, targetType, scope);

            if ((result is ObjectValueSelectionNode or FunctionCallObjectValueSelectionNode
                || IsOrderedObjectMerge(result))
                && IsList(targetType))
            {
                result = WrapList(result, targetType!);
            }
        }
        else
        {
            result = converter.ConvertExpression(
                apolloAst.Value!, targetType, scope, allowRootList: !template);
        }

        if (template)
        {
            var receiver = result is FunctionCallListValueSelectionNode
                ? Group(result)
                : AsReceiver(result);
            result = Call(receiver, "template", []);
        }

        return result.ToString(indented: false);
    }

    private IValueSelectionNode ConvertExpression(
        IApolloExpressionNode expression,
        IType? type,
        Scope scope,
        bool allowRootList = false)
    {
        if (TryConvertLiteral(expression, out var literal))
        {
            return new LiteralValueSelectionNode(literal);
        }

        switch (expression)
        {
            case ApolloPathNode path:
                return ConvertPath(path, type, scope, allowRootList);

            case ApolloObjectNode obj:
                return ConvertObject(obj.Selection, type, scope);

            case ApolloArrayNode array:
                // The array operation retains a null slot when an element evaluates to missing.
                var itemType = (type?.NullableType() as ListType)?.ElementType;
                return Call(
                    Seed(),
                    "array",
                    array.Items.Select<IApolloExpressionNode, IFunctionArgumentNode>(
                        item => AsArgument(ConvertExpression(item, itemType, scope))).ToImmutableArray());

            case ApolloOperatorNode op:
                if (op.Operator is ApolloOperator.NullishCoalescing)
                {
                    return Call(
                        Seed(),
                        "coalesce",
                        op.Operands
                            .Select<IApolloExpressionNode, IFunctionArgumentNode>(
                                operand => AsArgument(ConvertExpression(operand, type, scope)))
                            .ToImmutableArray());
                }

                return new ChoiceValueSelectionNode(op.Operands
                    .Select(operand => ConvertExpression(operand, type, scope, allowRootList))
                    .ToImmutableArray());

            default:
                throw Fusion.ThrowHelper.ApolloExpressionNotSupported(
                    expression.Location,
                    TextAt(expression.Location));
        }
    }

    private IValueSelectionNode ConvertObject(ApolloSelectionListNode selection, IType? type, Scope scope)
    {
        // Only the object assembled by this call can be ordered, not objects nested in its values.
        // The native language cannot spell an empty key.
        var empty = selection.Items.FirstOrDefault(item => GetOutputKey(item) is { Length: 0 });
        if (empty is not null)
        {
            throw Fusion.ThrowHelper.ApolloEmptyOutputKeyNotSupported(empty.Location);
        }

        if (selection.Items is [ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Anonymous } item])
        {
            // The path converts the object this call returns, so it keeps its ordered state.
            _lastObjectIsOrdered = false;
            return ConvertPath(item.Path, type, scope);
        }

        var names = new List<string>();
        var contributions = new Dictionary<string, List<(int Index, IValueSelectionNode Value)>>(
            StringComparer.Ordinal);
        var spreadOperands = ImmutableArray.CreateBuilder<IFunctionArgumentNode>();
        var entries = new List<(string? Name, IValueSelectionNode Value, string[]? SpreadKeys)>();
        var guaranteedKeys = new HashSet<string>(StringComparer.Ordinal);
        var firstPositions = new Dictionary<string, int>(StringComparer.Ordinal);
        (string? Key, int Position) previousCandidate = (null, -1);
        var position = 0;
        var requiresOrderedMerge = false;

        for (var i = 0; i < selection.Items.Length; i++)
        {
            var member = selection.Items[i];
            if (member is ApolloPathSelectionNode
                { Kind: ApolloPathSelectionKind.Spread or ApolloPathSelectionKind.ImplicitSpread } spread)
            {
                // A spread consumes the operand's actual shape, not the output field's list shape.
                var ordinal = spreadOperands.Count;
                _lastObjectIsOrdered = false;
                var operand = AsArgument(ConvertPath(spread.Path, null, scope));
                spreadOperands.Add(operand);
                var keys = GetExpressionKeys(spread.Path)
                    .Distinct(StringComparer.Ordinal).ToArray();
                entries.Add((null, operand, keys));

                // The result of a selection or a match is the last object its path converts.
                if (GetSpreadSelection(spread.Path) is not null
                    || GetMatch(spread.Path) is not null)
                {
                    requiresOrderedMerge |= _lastObjectIsOrdered;
                }

                requiresOrderedMerge |= HasConflictingKeyOrder(spread.Path, keys);

                foreach (var key in keys)
                {
                    AddContribution(key, i, SpreadKey(ordinal, key));
                }

                // Keys that only the runtime operand supplies are not in the per-key spelling.
                requiresOrderedMerge |= HasUnknownExpressionKeys(spread.Path);

                continue;
            }

            var name = GetOutputKey(member)!;
            var fieldType = GetFieldType(type, name);
            var fieldValue = member switch
            {
                ApolloAliasedGroupNode group => Project(Root(), group.Selection, fieldType, scope),
                ApolloAliasedValueNode aliased => ConvertExpression(aliased.Value, fieldType, scope),
                ApolloPathSelectionNode field => ConvertPath(field.Path, fieldType, scope),
                _ => throw Fusion.ThrowHelper.ApolloObjectMemberNotSupported(
                    member.Location,
                    TextAt(member.Location))
            };
            entries.Add((name, fieldValue, null));
            AddContribution(name, i, fieldValue);
        }

        _lastObjectIsOrdered = requiresOrderedMerge;

        if (requiresOrderedMerge)
        {
            var ordered = ImmutableArray.CreateBuilder<IFunctionArgumentNode>(entries.Count);
            // A fixed value keeps the spread hint separate from a postfix list projection.
            foreach (var (name, value, spreadKeys) in entries)
            {
                if (name is null)
                {
                    ordered.Add(new FunctionArgumentListNode(
                        [value, new LiteralValueSelectionNode(new ListValueNode(
                            [.. spreadKeys!.Select(key => new StringValueNode(key))]))]));
                }
                else if (IsGraphQLName(name))
                {
                    ordered.Add(new FunctionArgumentObjectNode(
                        [new(new NameNode(name), AsArgument(value))]));
                }
                else
                {
                    // The fields of a function argument object are plain names, so an entry with a
                    // quoted name is a grouped object literal instead.
                    var field = new ObjectFieldSelectionNode(
                        null, new NameNode(name), [], AsArgument(value), isNameQuoted: true);
                    ordered.Add(AsArgument(new ObjectValueSelectionNode([field])));
                }
            }

            return Call(
                new LiteralValueSelectionNode(new ObjectValueNode([])),
                "merge",
                ordered.MoveToImmutable());
        }

        var fields = ImmutableArray.CreateBuilder<ObjectFieldSelectionNode>(names.Count);
        foreach (var name in names)
        {
            var values = contributions[name];
            var value = values.Count == 1
                ? values[0].Value
                : Call(Seed(), "merge", values.Select(entry => (IFunctionArgumentNode)AsArgument(entry.Value))
                    .ToImmutableArray());
            fields.Add(new ObjectFieldSelectionNode(
                null, new NameNode(name), [], value, isNameQuoted: !IsGraphQLName(name)));
        }

        // The guard evaluates its operands once against its receiver and returns that receiver unless a spread is null.
        // Spread keys resolve zero-based ordinals against the cached operands of their enclosing guard projection.
        var body = new ObjectValueSelectionNode(fields.MoveToImmutable());
        return spreadOperands.Count == 0
            ? body
            : new FunctionCallObjectValueSelectionNode(Call(Root(), SpreadGuard, spreadOperands.ToImmutable()), body);

        void AddContribution(string name, int index, IValueSelectionNode value)
        {
            if (!contributions.TryGetValue(name, out var values))
            {
                values = [];
                contributions.Add(name, values);
                names.Add(name);
            }

            // Only contributions that can insert a new key affect its position.
            if (!guaranteedKeys.Contains(name))
            {
                if (!firstPositions.TryAdd(name, position)
                    && previousCandidate.Key != name
                    && previousCandidate.Position > firstPositions[name])
                {
                    requiresOrderedMerge = true;
                }

                previousCandidate = (name, position++);

                if (value is LiteralValueSelectionNode)
                {
                    guaranteedKeys.Add(name);
                }
            }

            values.Add((index, value));
        }
    }

    /// <summary>
    /// Passes what a call that this converter generated contributes to an object, in order, to
    /// <paramref name="contribute"/>. An ordered object merge contributes each output key with
    /// the selection that provides its value, and a spread contributes the keys of its hint
    /// without a selection. A per-key merge contributes its operands, and a projection or grouping
    /// the object it wraps, without a key: they are read on the same object. Any other call
    /// contributes nothing.
    /// </summary>
    /// <param name="call">
    /// The call to inspect. A projection is followed into its lambda body, and lists in that
    /// body are followed into their elements.
    /// </param>
    /// <param name="state">
    /// The state that is passed on to <paramref name="contribute"/>.
    /// </param>
    /// <param name="contribute">
    /// Receives each contributed key, or <c>null</c> for a selection that is read on the same
    /// object, the selection and the state.
    /// </param>
    public static void ForEachGeneratedContribution<TState>(
        FunctionCallNode call,
        TState state,
        Action<string?, IValueSelectionNode?, TState> contribute)
    {
        if (FindOrderedMerge(call) is not { } merge)
        {
            if (call is
                {
                    Name.Value: Prefix + "merge",
                    Receiver: LiteralValueSelectionNode { Value: BooleanValueNode }
                })
            {
                foreach (var argument in call.Arguments)
                {
                    if (GetContributionSelection(argument) is { } operand)
                    {
                        contribute(null, operand, state);
                    }
                }
            }
            else if (GetContributionSelection(call) is { } wrapped
                && !ReferenceEquals(wrapped, call))
            {
                contribute(null, wrapped, state);
            }

            return;
        }

        foreach (var argument in merge.Arguments)
        {
            if (argument is FunctionArgumentObjectNode { Fields: [var field] })
            {
                contribute(field.Name.Value, GetContributionSelection(field.Value), state);
            }
            else if (argument is FunctionArgumentListNode spread
                && spread.Items is [IValueSelectionNode, LiteralValueSelectionNode hint]
                && hint.Value is ListValueNode keys
                && AreStrings(keys))
            {
                foreach (var key in keys.Items)
                {
                    contribute(((StringValueNode)key).Value, null, state);
                }
            }
        }
    }

    private static bool AreStrings(ListValueNode keys)
    {
        foreach (var key in keys.Items)
        {
            if (key is not StringValueNode)
            {
                return false;
            }
        }

        return true;
    }

    private static FunctionCallNode? FindOrderedMerge(IValueSelectionNode selection)
        => selection switch
        {
            FunctionCallNode merge when IsOrderedObjectMerge(merge) => merge,
            FunctionCallNode
            {
                Name.Value: Prefix + "project", Arguments: [LambdaNode lambda]
            } => FindOrderedMerge(lambda.Body),
            FunctionCallListValueSelectionNode
            {
                Receiver: FunctionCallNode
                {
                    Name.Value: Prefix + "as_list", Arguments.IsEmpty: true
                }
            } list => FindOrderedMerge(list.ListValueSelection),
            ListValueSelectionNode list => FindOrderedMerge(list.ElementSelection),
            _ => null
        };

    private static IValueSelectionNode? GetContributionSelection(IFunctionArgumentNode value)
        => value switch
        {
            FunctionCallNode
            {
                Name.Value: Prefix + "ungroup",
                Arguments.IsEmpty: true,
                Receiver: FunctionCallListValueSelectionNode
                {
                    Receiver: FunctionCallNode
                    {
                        Name.Value: Prefix + "group", Arguments.IsEmpty: true
                    },
                    ListValueSelection.ElementSelection: ObjectValueSelectionNode
                    {
                        Fields: [{ Name.Value: "value", ValueSelection: { } grouped }]
                    }
                }
            } => GetContributionSelection(grouped),
            FunctionCallNode
            {
                Name.Value: Prefix + "project", Arguments: [LambdaNode lambda]
            } => GetContributionSelection(lambda.Body),
            FunctionCallObjectValueSelectionNode obj => obj.ObjectValueSelection,
            FunctionCallListValueSelectionNode list => list.ListValueSelection,
            IValueSelectionNode selection => selection,
            _ => null
        };

    private static bool IsOrderedObjectMerge(IValueSelectionNode value)
        => value is FunctionCallNode
        {
            Name.Value: Prefix + "merge",
            Receiver: LiteralValueSelectionNode { Value: ObjectValueNode { Fields.IsEmpty: true } }
        };

    private static IEnumerable<string> GetStaticKeys(ApolloSelectionListNode selection)
    {
        if (selection.Items is
            [ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Anonymous } item])
        {
            return GetExpressionKeys(item.Path);
        }

        return GetSelectionKeys(selection);
    }

    private static IEnumerable<string> GetSelectionKeys(ApolloSelectionListNode selection)
    {
        foreach (var item in selection.Items)
        {
            if (GetOutputKey(item) is { Length: > 0 } name)
            {
                yield return name;
            }
            else if (item is ApolloPathSelectionNode spread
                && spread.Kind is ApolloPathSelectionKind.Spread
                    or ApolloPathSelectionKind.ImplicitSpread)
            {
                var keys = GetSpreadSelection(spread.Path) is { } nested
                    ? GetStaticKeys(nested)
                    : GetMatch(spread.Path) is { } match ? GetMatchKeys(match) : [];
                foreach (var key in keys)
                {
                    yield return key;
                }
            }
        }
    }

    private static IApolloExpressionNode UnwrapExpression(IApolloExpressionNode expression)
    {
        // An optional step maps null to a missing value but does not change the listed keys.
        while (expression is ApolloPathNode
            {
                Selection: null,
                Head: ApolloExpressionHeadNode head
            } group
            && group.Steps.All(step => step is ApolloOptionalStepNode))
        {
            expression = head.Expression;
        }

        return expression;
    }

    private static ApolloSelectionListNode? GetSpreadSelection(ApolloPathNode path)
        => UnwrapExpression(path) switch
        {
            ApolloPathNode { Selection: { } selection } => selection,
            ApolloObjectNode obj => obj.Selection,
            _ => null
        };

    private static ApolloMethodStepNode? GetMatch(ApolloPathNode path)
        => UnwrapExpression(path) is ApolloPathNode { Selection: null } unwrapped
            && unwrapped.Steps.LastOrDefault(step => step is not ApolloOptionalStepNode)
                is ApolloMethodStepNode { Name: "match" } match
                ? match
                : null;

    private static IEnumerable<string> GetExpressionKeys(IApolloExpressionNode expression)
        => UnwrapExpression(expression) switch
        {
            ApolloObjectNode obj => GetStaticKeys(obj.Selection),
            ApolloPathNode path when GetSpreadSelection(path) is { } selection
                => GetStaticKeys(selection),
            ApolloPathNode path when GetMatch(path) is { } match => GetMatchKeys(match),
            _ => []
        };

    private static bool HasUnknownExpressionKeys(IApolloExpressionNode expression)
        => UnwrapExpression(expression) switch
        {
            ApolloObjectNode obj => HasUnknownSpreadKeys(obj.Selection),
            ApolloPathNode path when GetSpreadSelection(path) is { } selection
                => HasUnknownSpreadKeys(selection),
            ApolloPathNode path when GetMatch(path) is { } match => HasUnknownMatchKeys(match),
            _ => true
        };

    private static IEnumerable<string> GetMatchKeys(ApolloMethodStepNode match)
    {
        if (match.Arguments is not { } arguments)
        {
            yield break;
        }

        foreach (var argument in arguments)
        {
            if (argument is ApolloArrayNode { Items: [_, var result] })
            {
                foreach (var key in GetExpressionKeys(result))
                {
                    yield return key;
                }
            }
        }
    }

    private static bool HasUnknownMatchKeys(ApolloMethodStepNode match)
        => match.Arguments is not { } arguments || arguments.Any(argument =>
            argument is not ApolloArrayNode { Items: [_, var result] }
            || HasUnknownExpressionKeys(result));

    private static bool HasUnknownSpreadKeys(ApolloSelectionListNode selection)
        => selection.Items is
            [ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Anonymous } item]
            ? HasUnknownExpressionKeys(item.Path)
            : selection.Items.Any(member => member is ApolloPathSelectionNode spread
                && spread.Kind is ApolloPathSelectionKind.Spread
                    or ApolloPathSelectionKind.ImplicitSpread
                && (GetSpreadSelection(spread.Path) is { } nested
                    ? HasUnknownSpreadKeys(nested)
                    : GetMatch(spread.Path) is not { } match || HasUnknownMatchKeys(match)));

    /// <summary>
    /// Determines whether a spread can evaluate to an object that lists its known keys in an order
    /// that is not a subsequence of the key order the per-key spelling uses for the spread.
    /// </summary>
    private static bool HasConflictingKeyOrder(IApolloExpressionNode expression, string[] keys)
        => UnwrapExpression(expression) switch
        {
            ApolloObjectNode obj => HasConflictingKeyOrder(obj.Selection, keys),
            ApolloPathNode path when GetSpreadSelection(path) is { } selection
                => HasConflictingKeyOrder(selection, keys),
            ApolloPathNode path when GetMatch(path) is { Arguments: { } arguments }
                => arguments.Any(argument => argument is ApolloArrayNode { Items: [_, var result] }
                    && HasConflictingKeyOrder(result, keys)),
            _ => false
        };

    private static bool HasConflictingKeyOrder(ApolloSelectionListNode selection, string[] keys)
    {
        if (selection.Items is
            [ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Anonymous } item])
        {
            return HasConflictingKeyOrder(item.Path, keys);
        }

        var position = 0;
        foreach (var key in GetStaticKeys(selection).Distinct(StringComparer.Ordinal))
        {
            position = Array.IndexOf(keys, key, position);
            if (position < 0)
            {
                return true;
            }

            position++;
        }

        return false;
    }

    private static FunctionCallNode SpreadKey(int ordinal, string name)
        => Call(Seed(), "spread_key", [new IntValueNode(FormattableString.Invariant($"{ordinal}")),
            new StringValueNode(name)]);

    private IValueSelectionNode ConvertPath(
        ApolloPathNode path,
        IType? type,
        Scope scope,
        bool allowRootList = false)
    {
        var start = 0;
        var headIsResult = path.Steps.IsEmpty && path.Selection is null;
        var receiver = path.Head switch
        {
            ApolloKeyNode key => Property(Root(), key.Name, HasOptionalStep(path, 0)),
            ApolloVariableNode { Name: { } name } => BindVariable(name, path.Steps, scope, out start),
            ApolloVariableNode => Root(),
            ApolloCurrentValueNode => (IValueSelectionNode?)scope.Current ?? Root(),
            ApolloExpressionHeadNode head => ConvertExpression(
                head.Expression,
                path.Steps.IsEmpty ? type : null,
                scope,
                allowRootList && headIsResult),
            IApolloExpressionNode literal => ConvertExpression(literal, null, scope),
            _ => throw Fusion.ThrowHelper.ApolloPathHeadNotSupported(
                path.Head.Location,
                TextAt(path.Head.Location))
        };

        if (path.Head is ApolloVariableNode { Name: not null }
            && (!allowRootList || start < path.Steps.Length || path.Selection is not null))
        {
            receiver = NormalizeEmbeddedBinding(receiver);
        }

        return ConvertTail(path, start, receiver, type, scope);
    }

    private static IValueSelectionNode NormalizeEmbeddedBinding(IValueSelectionNode binding)
        => binding switch
        {
            ListValueSelectionNode list => new FunctionCallListValueSelectionNode(Root(), list),
            ChoiceValueSelectionNode choice => new ChoiceValueSelectionNode(
                choice.Branches.Select(NormalizeEmbeddedBinding).ToImmutableArray()),
            CoalesceValueSelectionNode coalesce => new CoalesceValueSelectionNode(
                coalesce.Branches.Select(NormalizeEmbeddedBinding).ToImmutableArray()),
            _ => binding
        };

    private IValueSelectionNode ConvertTail(
        ApolloPathNode path,
        int start,
        IValueSelectionNode receiver,
        IType? type,
        Scope scope)
    {
        for (var i = start; i < path.Steps.Length; i++)
        {
            switch (path.Steps[i])
            {
                case ApolloMethodStepNode method when !s_methods.Contains(method.Name):
                    throw Fusion.ThrowHelper.ApolloUnknownMethod(method);

                case ApolloKeyStepNode key:
                    receiver = Property(receiver, key.Key.Name, HasOptionalStep(path, i + 1));
                    break;

                case ApolloOptionalStepNode:
                    receiver = new FunctionCallNode(AsReceiver(receiver), new NameNode("fusion__optional"), []);
                    break;

                case ApolloMethodStepNode { Name: "as" } method:
                    return ConvertAs(path, i + 1, receiver, method, type, scope);

                case ApolloMethodStepNode method:
                    receiver = Call(AsReceiver(receiver), method.Name, ConvertMethodArguments(method, scope));
                    break;
            }
        }

        return path.Selection is { } selection ? Project(receiver, selection, type, scope) : receiver;
    }

    private ImmutableArray<IFunctionArgumentNode> ConvertMethodArguments(ApolloMethodStepNode method, Scope scope)
    {
        // Preserve the distinction only where parentheses change Apollo method behavior.
        if (method.Arguments is not { } arguments)
        {
            return method.Name is "add" or "sub" or "mul" or "div" or "mod" or "and" or "or"
                ? [Call(Seed(), "bare", [])]
                : [];
        }

        if (arguments.IsEmpty && method.Name is "first" or "last" or "not" or "size" or "entries"
            or "jsonStringify" or "jsonParse" or "keysToCamelCase" or "keysToCamelCaseDeep"
            or "trim" or "trimStart" or "trimEnd")
        {
            return [Call(Seed(), "parenthesized", [])];
        }

        return method.Name is "match"
            ? ConvertMatchArms(arguments, scope)
            : arguments.Select(argument => ConvertMethodArgument(argument, scope)).ToImmutableArray();
    }

    private ImmutableArray<IFunctionArgumentNode> ConvertMatchArms(
        ImmutableArray<IApolloExpressionNode> arguments,
        Scope scope)
    {
        // A spread of a match keeps the order of any ordered branch object.
        var anyOrdered = false;
        var arms = ImmutableArray.CreateBuilder<IFunctionArgumentNode>(arguments.Length);
        foreach (var argument in arguments)
        {
            _lastObjectIsOrdered = false;
            arms.Add(ConvertMatchArm(argument, scope));
            anyOrdered |= _lastObjectIsOrdered;
        }

        _lastObjectIsOrdered = anyOrdered;
        return arms.MoveToImmutable();
    }

    private IFunctionArgumentNode ConvertMatchArm(IApolloExpressionNode argument, Scope scope)
        => argument is ApolloArrayNode { Items: [var pattern, var result] }
            ? new FunctionArgumentListNode(
                [ConvertMethodArgument(pattern, scope), ConvertMethodArgument(result, scope)])
            : new NullValueNode();

    private IFunctionArgumentNode ConvertMethodArgument(IApolloExpressionNode argument, Scope scope)
    {
        if (TryConvertLiteral(argument, out var literal))
        {
            return literal;
        }

        var current = NewParameter();
        return Lambda(current, ConvertExpression(argument, null, scope with { Current = current }));
    }

    private IValueSelectionNode ConvertAs(
        ApolloPathNode path,
        int start,
        IValueSelectionNode receiver,
        ApolloMethodStepNode method,
        IType? type,
        Scope scope)
    {
        if (method.Arguments is not { Length: 1 or 2 } arguments
            || arguments[0] is not ApolloPathNode
            {
                Head: ApolloVariableNode { Name: { } name },
                Steps.IsEmpty: true,
                Selection: null
            })
        {
            throw Fusion.ThrowHelper.ApolloAsBindingNotSupported(method.Location);
        }

        var local = NewParameter();
        var nextScope = scope with { Locals = scope.Locals.SetItem(name, local) };

        if (arguments.Length == 1)
        {
            return Call(AsReceiver(receiver), "as", [Lambda(local, ConvertTail(path, start, local, type, nextScope))]);
        }

        // The derived binding does not replace the chain receiver. The last thunk supplies
        // the previous binding only if the binding expression is missing.
        var current = NewParameter();
        var argument = ConvertMethodArgument(arguments[1], scope);
        var tail = ConvertTail(path, start, current, type, nextScope);
        var previous = Lambda(NewParameter(), NormalizeEmbeddedBinding(BindVariable(name, [], scope, out _)));
        var bind = Call(current, "as", [argument, Lambda(local, tail), previous]);
        return Call(AsReceiver(receiver), "as", [Lambda(current, bind)]);
    }

    private IValueSelectionNode BindVariable(
        string name,
        ImmutableArray<IApolloPathStepNode> steps,
        Scope scope,
        out int consumed)
    {
        consumed = 0;
        if (scope.Locals.TryGetValue(name, out var local))
        {
            return local;
        }

        var key = "$" + name;
        bindings.TryGetValue(key, out var binding);

        for (var i = 0; i < steps.Length && steps[i] is ApolloKeyStepNode property; i++)
        {
            var nameSegment = IsGraphQLName(property.Key.Name)
                ? property.Key.Name
                : new StringValueNode(property.Key.Name).ToString(indented: false);
            key += "." + nameSegment;
            if (bindings.TryGetValue(key, out var match))
            {
                binding = match;
                consumed = i + 1;
            }
        }

        return binding ?? Call(Seed(), "variable", [new StringValueNode("$" + name)]);
    }

    private IValueSelectionNode Project(
        IValueSelectionNode receiver,
        ApolloSelectionListNode selection,
        IType? type,
        Scope scope)
    {
        var body = ConvertObject(selection, type, scope with { Current = null });
        receiver = AsReceiver(receiver);

        if (IsList(type))
        {
            return new FunctionCallListValueSelectionNode(Call(receiver, "as_list", []), WrapList(body, type!));
        }

        if (type is not null)
        {
            if (body is ObjectValueSelectionNode obj)
            {
                return new FunctionCallObjectValueSelectionNode(Call(receiver, "as_object", []), obj);
            }

            if (body is FunctionCallObjectValueSelectionNode guarded
                && guarded.Receiver is FunctionCallNode guard
                && guard.Name.Value is Prefix + SpreadGuard)
            {
                var guardedReceiver = Call(Call(receiver, "as_object", []), SpreadGuard, guard.Arguments);
                return new FunctionCallObjectValueSelectionNode(guardedReceiver, guarded.ObjectValueSelection);
            }
        }

        // Without a static shape, project over the runtime shape. The lambda's evaluation
        // input is rebound to the projected value (or to each item of an array).
        return Call(
            type is null ? receiver : Call(receiver, "as_object", []),
            "project",
            [Lambda(NewParameter(), body)]);
    }

    private string TextAt(ApolloMappingLocation location)
        => source[location.Start..location.End];

    private static bool TryConvertLiteral(IApolloExpressionNode expression, out IValueNode value)
    {
        switch (expression)
        {
            case ApolloStringNode text:
                value = new StringValueNode(text.Value);
                return true;

            case ApolloNumberNode { Value: var number }:
                value = number.Contains('.') ? new FloatValueNode(number) : new IntValueNode(number);
                return true;

            case ApolloBooleanNode boolean:
                value = new BooleanValueNode(boolean.Value);
                return true;

            case ApolloNullNode:
                value = new NullValueNode();
                return true;

            case ApolloArrayNode array:
                var values = ImmutableArray.CreateBuilder<IValueNode>(array.Items.Length);
                foreach (var item in array.Items)
                {
                    if (!TryConvertLiteral(item, out var child))
                    {
                        value = null!;
                        return false;
                    }

                    values.Add(child);
                }

                value = new ListValueNode(values.MoveToImmutable());
                return true;

            default:
                value = null!;
                return false;
        }
    }

    private static string? GetOutputKey(IApolloSelectionNode item)
        => item switch
        {
            ApolloAliasedValueNode value => value.Alias.Name,
            ApolloAliasedGroupNode group => group.Alias.Name,
            ApolloPathSelectionNode path => path.Name,
            _ => null
        };

    private static bool IsGraphQLName(string name)
        => name.Length > 0
            && (name[0] == '_' || char.IsAsciiLetter(name[0]))
            && name.All(c => c == '_' || char.IsAsciiLetterOrDigit(c));

    private static IType? GetFieldType(IType? type, string name)
        => type?.AsTypeDefinition() is IComplexTypeDefinition complex && complex.Fields.TryGetField(name, out var field)
            ? field.Type
            : null;

    private static bool IsList(IType? type) => type?.NullableType() is ListType;

    private static ListValueSelectionNode WrapList(IValueSelectionNode value, IType type)
        => new(type.NullableType() is ListType { ElementType: var element } && IsList(element)
            ? WrapList(value, element)
            : value);

    private static LiteralValueSelectionNode Seed() => new(new BooleanValueNode(true));

    private static FunctionCallNode Root() => Call(Seed(), "root", []);

    private static bool HasOptionalStep(ApolloPathNode path, int index)
        => index < path.Steps.Length && path.Steps[index] is ApolloOptionalStepNode;

    // The second argument suppresses warnings for absent object keys, not shape mismatches.
    private static FunctionCallNode Property(IValueSelectionNode receiver, string key, bool optional)
        => Call(AsReceiver(receiver), "prop",
            optional ? [new StringValueNode(key), new BooleanValueNode(true)] : [new StringValueNode(key)]);

    private static FunctionCallNode Call(
        IValueSelectionNode receiver,
        string method,
        ImmutableArray<IFunctionArgumentNode> arguments)
        => new(receiver, new NameNode(Prefix + method), arguments);

    private static IValueSelectionNode AsReceiver(IValueSelectionNode value)
        => value is ObjectValueSelectionNode or ListValueSelectionNode or ChoiceValueSelectionNode
            or CoalesceValueSelectionNode or FunctionCallObjectValueSelectionNode or PathObjectValueSelectionNode
            ? Group(value)
            : value;

    // The singleton projection gives a grouped expression a full value-selection position.
    // It runs on the same Apollo input and boxes missing separately from an explicit null.
    private static FunctionCallNode Group(IValueSelectionNode value)
        => Call(
            new FunctionCallListValueSelectionNode(
                Call(Root(), "group", []),
                new ListValueSelectionNode(new ObjectValueSelectionNode([new(new NameNode("value"), value)]))),
            "ungroup",
            []);

    private PathNode NewParameter()
    {
        var index = _nextParameter++;
        var name = index == 0 ? "x" : FormattableString.Invariant($"x{index}");
        var parameter = new PathNode(new PathSegmentNode(new NameNode(name)));
        _parameters.Add(parameter);
        return parameter;
    }

    private LambdaNode Lambda(PathNode parameter, IValueSelectionNode body)
        => new(parameter.PathSegment.FieldName, AsArgument(body));

    private IValueSelectionNode AsArgument(IValueSelectionNode value)
    {
        value = AsReceiver(value);

        // Unqualified native binding paths are not valid at the start of an argument or lambda body.
        var start = value;
        while (true)
        {
            if (start is PathNode { ContextName: null } path && !_parameters.Contains(path))
            {
                return Group(value);
            }

            var receiver = start switch
            {
                FunctionCallNode call => call.Receiver,
                FunctionCallPathNode property => property.Receiver,
                FunctionCallListValueSelectionNode list => list.Receiver,
                PathListValueSelectionNode list => list.Path,
                _ => null
            };
            if (receiver is null)
            {
                break;
            }

            start = receiver;
        }

        return value;
    }

    private readonly record struct Scope(PathNode? Current, ImmutableDictionary<string, PathNode> Locals);
}
