using System.Collections.Immutable;

namespace HotChocolate.Fusion.ApolloConnect.Mapping;

/// <summary>
/// Parses the mapping text of an Apollo connect schema (<c>selection</c>, <c>body</c>,
/// <c>path</c>, <c>queryParams</c>, <c>isSuccess</c> and error mappings) in the mapping
/// language of a connect version.
/// </summary>
internal ref struct ApolloMappingParser
{
    private const int MaxAllowedDepth = 64;

    private readonly ConnectVersion _version;
    private ApolloMappingReader _reader;
    private int _depth;

    private ApolloMappingParser(string text, ConnectVersion version)
    {
        _version = version;
        _reader = new ApolloMappingReader(text);
    }

    /// <summary>
    /// Parses an Apollo mapping text.
    /// </summary>
    /// <param name="text">The mapping text.</param>
    /// <param name="version">The connect version whose mapping language applies.</param>
    /// <returns>The parsed mapping.</returns>
    /// <exception cref="NotSupportedException">
    /// <paramref name="version"/> is not a known connect version.
    /// </exception>
    /// <exception cref="ApolloMappingSyntaxException">
    /// The text is not a valid mapping.
    /// </exception>
    public static ApolloMappingDocumentNode Parse(string text, ConnectVersion version)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (version is not (ConnectVersion.V02 or ConnectVersion.V03 or ConnectVersion.V04))
        {
            throw ThrowHelper.MappingVersionNotSupported(version);
        }

        var parser = new ApolloMappingParser(text, version);
        return parser.ParseDocument();
    }

    private ApolloMappingDocumentNode ParseDocument()
    {
        _reader.SkipTrivia();
        var start = _reader.Position;

        // From v0.4 a complete expression is the mapping value unless it is a single key
        // path, which reads as a selection list with one named item. Earlier versions only
        // read a selection list, whose single unnamed path is the mapping value.
        if (_version is ConnectVersion.V04)
        {
            var value = TryParseExpression();

            if (value is not null)
            {
                _reader.SkipTrivia();

                if (_reader.IsEnd && value is not ApolloPathNode { IsSingleKey: true })
                {
                    return CreateDocument(value, null);
                }
            }

            _reader.Position = start;
        }

        var selection = ParseSelectionList(start, isRoot: true);
        _reader.SkipTrivia();

        if (!_reader.IsEnd)
        {
            throw ThrowHelper.UnexpectedCharacter(_reader, _reader.Position);
        }

        if (selection.Items is
            [ApolloPathSelectionNode
            {
                Kind: ApolloPathSelectionKind.Anonymous or ApolloPathSelectionKind.ImplicitSpread
            } item])
        {
            return CreateDocument(item.Path, null);
        }

        return CreateDocument(null, selection);
    }

    private readonly ApolloMappingDocumentNode CreateDocument(
        IApolloExpressionNode? value,
        ApolloSelectionListNode? selection)
    {
        var (line, column) = _reader.GetLineAndColumn(0);
        var location = new ApolloMappingLocation(0, _reader.Length, line, column);
        return new ApolloMappingDocumentNode(location, _version, value, selection);
    }

    private ApolloSelectionListNode ParseSelectionList(int start, bool isRoot)
    {
        var items = ImmutableArray.CreateBuilder<IApolloSelectionNode>();
        var separator = Separator.Unknown;

        _reader.SkipTrivia();
        var first = TryParseSelectionItem();

        if (first is not null)
        {
            items.Add(first);

            while (true)
            {
                var afterItem = _reader.Position;
                var hasTrivia = _reader.SkipTrivia();

                if (_version is ConnectVersion.V04 && _reader.Current == ',')
                {
                    if (separator is Separator.Whitespace)
                    {
                        throw ThrowHelper.MixedSeparators(_reader, _reader.Position);
                    }

                    separator = Separator.Comma;
                    _reader.Position++;
                    _reader.SkipTrivia();

                    var next = TryParseSelectionItem();

                    if (next is null)
                    {
                        break;
                    }

                    items.Add(next);
                    continue;
                }

                // Two items without a separator must not touch where both sides are
                // identifier characters.
                if (!hasTrivia
                    && ApolloMappingReader.IsIdentifierPart(_reader.CharAt(afterItem - 1))
                    && ApolloMappingReader.IsIdentifierPart(_reader.Current))
                {
                    _reader.Position = afterItem;
                    break;
                }

                var itemStart = _reader.Position;
                var item = TryParseSelectionItem();

                if (item is null)
                {
                    _reader.Position = afterItem;
                    break;
                }

                if (separator is Separator.Comma)
                {
                    throw ThrowHelper.MixedSeparators(_reader, itemStart);
                }

                separator = Separator.Whitespace;
                items.Add(item);
            }
        }

        foreach (var item in items)
        {
            if (item is not ApolloPathSelectionNode { Kind: ApolloPathSelectionKind.Anonymous })
            {
                continue;
            }

            // Before v0.3 only the mapping itself can be a single unnamed path.
            if (_version is ConnectVersion.V02 && !isRoot)
            {
                throw ThrowHelper.PathWithoutOutputName(_reader, item.Location.Start);
            }

            if (items.Count > 1)
            {
                throw ThrowHelper.AnonymousSelectionNotAlone(_reader, item.Location.Start);
            }
        }

        return new ApolloSelectionListNode(_reader.CreateLocation(start), items.ToImmutable());
    }

    private ApolloSelectionListNode ParseBracedSelectionList()
    {
        var start = _reader.Position;
        EnterNesting(start);
        _reader.Position++; // skip "{"

        var list = ParseSelectionList(start, isRoot: false);
        _reader.SkipTrivia();

        if (_reader.Current != '}')
        {
            throw ThrowHelper.Expected(_reader, _reader.Position, "'}'");
        }

        _reader.Position++;
        _depth--;
        return list with { Location = _reader.CreateLocation(start) };
    }

    private ApolloSelectionListNode ParseLegacyObjectProperties()
    {
        var start = _reader.Position;
        EnterNesting(start);
        _reader.Position++; // skip "{"

        var properties = ImmutableArray.CreateBuilder<IApolloSelectionNode>();
        _reader.SkipTrivia();

        var property = TryParseLegacyObjectProperty();

        if (property is not null)
        {
            properties.Add(property);

            while (true)
            {
                _reader.SkipTrivia();

                if (_reader.Current != ',')
                {
                    break;
                }

                _reader.Position++;
                _reader.SkipTrivia();
                property = TryParseLegacyObjectProperty();

                if (property is null)
                {
                    break;
                }

                properties.Add(property);
            }
        }

        _reader.SkipTrivia();

        if (_reader.Current != '}')
        {
            throw ThrowHelper.Expected(
                _reader,
                _reader.Position,
                properties.Count == 0 ? "a property or '}'" : "',' or '}'");
        }

        _reader.Position++;
        _depth--;
        return new ApolloSelectionListNode(_reader.CreateLocation(start), properties.ToImmutable());
    }

    private ApolloAliasedValueNode? TryParseLegacyObjectProperty()
    {
        var start = _reader.Position;
        var key = TryParseKey();

        if (key is null)
        {
            return null;
        }

        _reader.SkipTrivia();

        if (_reader.Current != ':')
        {
            throw ThrowHelper.Expected(_reader, _reader.Position, $"':' after '{key.Name}'");
        }

        _reader.Position++;
        _reader.SkipTrivia();

        var value = TryParseExpression()
            ?? throw ThrowHelper.Expected(
                _reader,
                _reader.Position,
                $"a value after '{key.Name}:'");
        return new ApolloAliasedValueNode(_reader.CreateLocation(start), key, value);
    }

    private void EnterNesting(int position)
    {
        if (++_depth > MaxAllowedDepth)
        {
            throw ThrowHelper.MaxDepthExceeded(_reader, position, MaxAllowedDepth);
        }
    }

    private IApolloSelectionNode? TryParseSelectionItem()
    {
        var start = _reader.Position;
        var alias = TryParseKey();

        if (alias is not null)
        {
            _reader.SkipTrivia();

            if (_reader.Current == ':')
            {
                _reader.Position++;
                _reader.SkipTrivia();

                if (_reader.Current == '{')
                {
                    var group = ParseBracedSelectionList();
                    return new ApolloAliasedGroupNode(_reader.CreateLocation(start), alias, group);
                }

                var value = ParseAliasValue(alias);
                return new ApolloAliasedValueNode(_reader.CreateLocation(start), alias, value);
            }

            _reader.Position = start;
        }

        if (_reader.IsAt("...") && _version is not ConnectVersion.V04)
        {
            throw ThrowHelper.SpreadRequiresV04(_reader, _reader.Position);
        }

        if (_reader.TryRead("..."))
        {
            _reader.SkipTrivia();

            var spread = TryParsePath(allowSingleKey: true)
                ?? throw ThrowHelper.Expected(_reader, _reader.Position, "a path after '...'");
            return new ApolloPathSelectionNode(
                _reader.CreateLocation(start),
                ApolloPathSelectionKind.Spread,
                spread);
        }

        var path = TryParsePath(allowSingleKey: true);

        if (path is null)
        {
            return null;
        }

        var kind = path.IsSingleKey
            ? ApolloPathSelectionKind.Field
            : path.Selection is null
                ? ApolloPathSelectionKind.Anonymous
                : ApolloPathSelectionKind.ImplicitSpread;

        return new ApolloPathSelectionNode(_reader.CreateLocation(start), kind, path);
    }

    private IApolloExpressionNode ParseAliasValue(ApolloKeyNode alias)
    {
        // Before v0.4 the value is a path, so a literal after the colon is a key.
        if (_version is not ConnectVersion.V04)
        {
            return TryParsePath(allowSingleKey: true)
                ?? throw ThrowHelper.Expected(
                    _reader,
                    _reader.Position,
                    $"a path after '{alias.Name}:'");
        }

        return TryParseExpression()
            ?? throw ThrowHelper.Expected(
                _reader,
                _reader.Position,
                $"a value after '{alias.Name}:'");
    }

    private IApolloExpressionNode? TryParseExpression()
    {
        EnterNesting(_reader.Position);
        var expression = TryParseExpressionCore();
        _depth--;
        return expression;
    }

    private IApolloExpressionNode? TryParseExpressionCore()
    {
        var start = _reader.Position;
        var first = TryParsePrimary();

        // Chains of '??' and '?!' start with v0.3.
        if (first is null || _version is ConnectVersion.V02)
        {
            return first;
        }

        ImmutableArray<IApolloExpressionNode>.Builder? operands = null;
        var chainOperator = ApolloOperator.NullishCoalescing;

        while (true)
        {
            var afterOperand = _reader.Position;
            _reader.SkipTrivia();
            var operatorStart = _reader.Position;

            ApolloOperator next;
            string token;

            if (_reader.TryRead("??"))
            {
                next = ApolloOperator.NullishCoalescing;
                token = "??";
            }
            else if (_reader.TryRead("?!"))
            {
                next = ApolloOperator.MissingCoalescing;
                token = "?!";
            }
            else
            {
                _reader.Position = afterOperand;
                break;
            }

            if (operands is null)
            {
                operands = ImmutableArray.CreateBuilder<IApolloExpressionNode>();
                operands.Add(first);
                chainOperator = next;
            }
            else if (next != chainOperator)
            {
                throw ThrowHelper.MixedOperators(_reader, operatorStart);
            }

            _reader.SkipTrivia();

            var operand = TryParsePrimary()
                ?? throw ThrowHelper.Expected(
                    _reader,
                    _reader.Position,
                    $"an expression after '{token}'");
            operands.Add(operand);
        }

        return operands is null
            ? first
            : new ApolloOperatorNode(
                _reader.CreateLocation(start),
                chainOperator,
                operands.ToImmutable());
    }

    private IApolloExpressionNode? TryParsePrimary()
    {
        var start = _reader.Position;
        var literal = TryParseLiteral();

        if (literal is null)
        {
            return TryParsePath(allowSingleKey: false);
        }

        var steps = ImmutableArray.CreateBuilder<IApolloPathStepNode>();
        var selection = ParsePathTail(steps);

        if (steps.Count == 0 && selection is null)
        {
            return literal;
        }

        var head = (IApolloPathHeadNode)literal;

        // A literal that is directly followed by a selection set reads as a key path.
        if (steps.Count == 0)
        {
            head = literal switch
            {
                ApolloStringNode s => new ApolloKeyNode(s.Location, s.Value, IsQuoted: true),
                ApolloBooleanNode b => new ApolloKeyNode(b.Location, b.Value ? "true" : "false", false),
                ApolloNullNode n => new ApolloKeyNode(n.Location, "null", false),
                ApolloNumberNode => throw ThrowHelper.LiteralWithSelection(
                    _reader,
                    selection!.Location.Start,
                    "A number literal"),
                ApolloObjectNode => throw ThrowHelper.LiteralWithSelection(
                    _reader,
                    selection!.Location.Start,
                    "An object literal"),
                _ => throw ThrowHelper.LiteralWithSelection(
                    _reader,
                    selection!.Location.Start,
                    "An array literal")
            };

            if (_version is ConnectVersion.V02)
            {
                throw ThrowHelper.SingleKeyPathNotSupported(_reader, start);
            }
        }

        return new ApolloPathNode(
            _reader.CreateLocation(start),
            head,
            steps.ToImmutable(),
            selection);
    }

    private IApolloExpressionNode? TryParseLiteral()
    {
        var start = _reader.Position;

        if (_reader.TryReadString(out var text))
        {
            return new ApolloStringNode(_reader.CreateLocation(start), text);
        }

        if (_reader.TryReadNumber(out var number))
        {
            return new ApolloNumberNode(_reader.CreateLocation(start), number);
        }

        if (_reader.TryReadIdentifier(out var identifier))
        {
            switch (identifier)
            {
                case "true":
                    return new ApolloBooleanNode(_reader.CreateLocation(start), true);

                case "false":
                    return new ApolloBooleanNode(_reader.CreateLocation(start), false);

                case "null":
                    return new ApolloNullNode(_reader.CreateLocation(start));

                default:
                    _reader.Position = start;
                    return null;
            }
        }

        if (_reader.Current == '{')
        {
            var selection = _version is ConnectVersion.V04
                ? ParseBracedSelectionList()
                : ParseLegacyObjectProperties();
            return new ApolloObjectNode(_reader.CreateLocation(start), selection);
        }

        if (_reader.Current == '[')
        {
            _reader.Position++;
            var items = ParseExpressionList(']');
            return new ApolloArrayNode(_reader.CreateLocation(start), items);
        }

        return null;
    }

    private ApolloPathNode? TryParsePath(bool allowSingleKey)
    {
        var start = _reader.Position;
        IApolloPathHeadNode head;

        if (_reader.TryRead("$("))
        {
            _reader.SkipTrivia();

            var expression = TryParseExpression()
                ?? throw ThrowHelper.Expected(_reader, _reader.Position, "an expression after '$('");

            _reader.SkipTrivia();

            if (_reader.Current != ')')
            {
                throw ThrowHelper.Expected(_reader, _reader.Position, "')'");
            }

            _reader.Position++;
            head = new ApolloExpressionHeadNode(_reader.CreateLocation(start), expression);
        }
        else if (_reader.Current == '$')
        {
            _reader.Position++;
            var name = _reader.TryReadIdentifier(out var identifier) ? identifier : null;
            head = new ApolloVariableNode(_reader.CreateLocation(start), name);
        }
        else if (_reader.Current == '@')
        {
            _reader.Position++;
            head = new ApolloCurrentValueNode(_reader.CreateLocation(start));
        }
        else if (TryParseKey() is { } key)
        {
            head = key;
        }
        else
        {
            return null;
        }

        var steps = ImmutableArray.CreateBuilder<IApolloPathStepNode>();
        var selection = ParsePathTail(steps);

        var path = new ApolloPathNode(
            _reader.CreateLocation(start),
            head,
            steps.ToImmutable(),
            selection);

        // Before v0.3 a single key is only valid as a field of a selection list.
        if (!allowSingleKey && _version is ConnectVersion.V02 && path.IsSingleKey)
        {
            throw ThrowHelper.SingleKeyPathNotSupported(_reader, start);
        }

        return path;
    }

    private ApolloSelectionListNode? ParsePathTail(
        ImmutableArray<IApolloPathStepNode>.Builder steps)
    {
        while (true)
        {
            var afterStep = _reader.Position;
            _reader.SkipTrivia();
            var stepStart = _reader.Position;

            if (_reader.IsAt("??") || _reader.IsAt("?!"))
            {
                _reader.Position = afterStep;
                return null;
            }

            if (_reader.Current == '?' && _version is not ConnectVersion.V02)
            {
                if (steps.Count > 0 && steps[^1] is ApolloOptionalStepNode)
                {
                    _reader.Position = afterStep;
                    return null;
                }

                _reader.Position++;
                steps.Add(new ApolloOptionalStepNode(_reader.CreateLocation(stepStart)));
                continue;
            }

            if (_reader.Current == '.')
            {
                // A spread belongs to the enclosing selection list.
                if (_reader.IsAt("..."))
                {
                    _reader.Position = afterStep;
                    return null;
                }

                _reader.Position++;
                _reader.SkipTrivia();

                var key = TryParseKey()
                    ?? throw ThrowHelper.Expected(_reader, _reader.Position, "a key after '.'");
                steps.Add(new ApolloKeyStepNode(_reader.CreateLocation(stepStart), key));
                continue;
            }

            if (_reader.TryRead("->"))
            {
                _reader.SkipTrivia();

                if (!_reader.TryReadIdentifier(out var name))
                {
                    throw ThrowHelper.Expected(_reader, _reader.Position, "a method name after '->'");
                }

                var afterName = _reader.Position;
                _reader.SkipTrivia();
                ImmutableArray<IApolloExpressionNode>? arguments = null;

                if (_reader.Current == '(')
                {
                    _reader.Position++;
                    arguments = ParseExpressionList(')');
                }
                else
                {
                    _reader.Position = afterName;
                }

                steps.Add(new ApolloMethodStepNode(_reader.CreateLocation(stepStart), name, arguments));
                continue;
            }

            if (_reader.Current == '{')
            {
                return ParseBracedSelectionList();
            }

            _reader.Position = afterStep;
            return null;
        }
    }

    private ImmutableArray<IApolloExpressionNode> ParseExpressionList(char end)
    {
        var items = ImmutableArray.CreateBuilder<IApolloExpressionNode>();
        _reader.SkipTrivia();

        if (_reader.Current == end)
        {
            _reader.Position++;
            return items.ToImmutable();
        }

        while (true)
        {
            var item = TryParseExpression()
                ?? throw ThrowHelper.Expected(_reader, _reader.Position, "an expression");
            items.Add(item);
            _reader.SkipTrivia();

            if (_reader.Current == ',')
            {
                _reader.Position++;
                _reader.SkipTrivia();

                if (_reader.Current == end)
                {
                    _reader.Position++;
                    return items.ToImmutable();
                }

                continue;
            }

            if (_reader.Current == end)
            {
                _reader.Position++;
                return items.ToImmutable();
            }

            throw ThrowHelper.Expected(_reader, _reader.Position, $"',' or '{end}'");
        }
    }

    private ApolloKeyNode? TryParseKey()
    {
        var start = _reader.Position;

        if (_reader.TryReadIdentifier(out var identifier))
        {
            return new ApolloKeyNode(_reader.CreateLocation(start), identifier, IsQuoted: false);
        }

        if (_reader.TryReadString(out var text))
        {
            return new ApolloKeyNode(_reader.CreateLocation(start), text, IsQuoted: true);
        }

        return null;
    }

    private enum Separator
    {
        Unknown,
        Comma,
        Whitespace
    }
}
