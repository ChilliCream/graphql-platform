using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using TokenKind = HotChocolate.Fusion.Language.FieldSelectionMapTokenKind;
using static HotChocolate.Fusion.Language.Properties.FusionLanguageResources;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// Parses nodes from source text representing a field selection map.
/// </summary>
public ref struct FieldSelectionMapParser
{
    private readonly FieldSelectionMapParserOptions _options;

    private FieldSelectionMapReader _reader;
    private int _parsedNodes;
    private List<string>? _lambdaParameters;
    private bool _isCommaSignificant;

    public FieldSelectionMapParser(
        ReadOnlySpan<char> sourceText,
        FieldSelectionMapParserOptions? options = null)
    {
        if (sourceText.Length == 0)
        {
            throw new ArgumentException(SourceTextCannotBeEmpty, nameof(sourceText));
        }

        options ??= FieldSelectionMapParserOptions.Default;

        _options = options;
        _reader = new FieldSelectionMapReader(sourceText, options.MaxAllowedTokens);
    }

    public static IValueSelectionNode Parse(
        string sourceText,
        FieldSelectionMapParserOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(sourceText);
        var parser = new FieldSelectionMapParser(sourceText.AsSpan(), options);
        return parser.Parse();
    }

    public IValueSelectionNode Parse()
    {
        _parsedNodes = 0;
        _lambdaParameters?.Clear();
        _isCommaSignificant = false;

        Expect(TokenKind.StartOfFile);

        var selectedValue = ParseValueSelectionOrChoice();

        Expect(TokenKind.EndOfFile);

        return selectedValue;
    }

    private IValueSelectionNode ParseValueSelectionOrChoice()
    {
        var start = Start();

        var first = ParseValueSelection();
        ImmutableArray<IValueSelectionNode>.Builder? branches = null;

        while (_reader.TokenKind == TokenKind.Pipe)
        {
            if (branches is null)
            {
                branches = ImmutableArray.CreateBuilder<IValueSelectionNode>();
                branches.Add(first);
            }

            MoveNext(); // skip "|"
            branches.Add(ParseValueSelection());
        }

        var location = CreateLocation(in start);

        return branches is null
            ? first
            : new ChoiceValueSelectionNode(location, branches.ToImmutable());
    }

    private IValueSelectionNode ParseValueSelection()
    {
        var start = Start();

        PathNode? path = null;
        ObjectValueSelectionNode? objectValueSelection = null;
        ListValueSelectionNode? listValueSelection = null;

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (_reader.TokenKind)
        {
            case TokenKind.Dollar when _reader.GetNextTokenKind() == TokenKind.LeftParenthesis:
                // For a fixed value.
                return ParseFixedValueSelection(in start);

            case TokenKind.Dollar: // For a ContextReference.
            case TokenKind.Name: // For a PathSegment.
            case TokenKind.LeftAngleBracket: // For a <TypeName>.
                path = ParsePath();

                if (EndsFunctionArgument())
                {
                    break;
                }

                // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
                switch (_reader.TokenKind)
                {
                    case TokenKind.Period:
                        MoveNext(); // skip "."
                        objectValueSelection = ParseObjectValueSelection();
                        break;

                    case TokenKind.LeftSquareBracket:
                        listValueSelection = ParseListValueSelection();
                        break;

                    case TokenKind.Arrow:
                        return ParseFunctionCallChain(path, in start);
                }

                break;

            case TokenKind.LeftBrace:
                objectValueSelection = ParseObjectValueSelection();
                break;

            default:
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    UnexpectedToken,
                    _reader.TokenKind);
        }

        if (path is not null)
        {
            if (objectValueSelection is not null)
            {
                return new PathObjectValueSelectionNode(CreateLocation(in start), path, objectValueSelection);
            }

            if (listValueSelection is not null)
            {
                return new PathListValueSelectionNode(CreateLocation(in start), path, listValueSelection);
            }

            return path;
        }

        if (objectValueSelection is not null)
        {
            return objectValueSelection;
        }

        throw new FieldSelectionMapSyntaxException(_reader, "Unexpected value selection.");
    }

    private IValueSelectionNode ParseFixedValueSelection(in TokenInfo start)
    {
        var literalStart = Start();

        Expect(TokenKind.Dollar);
        ThrowIfEndsFunctionArgument();
        Expect(TokenKind.LeftParenthesis);

        var value = ParseValueLiteral();

        Expect(TokenKind.RightParenthesis);

        IValueSelectionNode literal = new LiteralValueSelectionNode(CreateLocation(in literalStart), value);

        return !EndsFunctionArgument()
            && _reader.TokenKind
                is TokenKind.Arrow
                or TokenKind.Period
                or TokenKind.LeftSquareBracket
            ? ParseFunctionCallChain(literal, in start)
            : literal;
    }

    private IValueSelectionNode ParseFunctionCallChain(IValueSelectionNode receiver, in TokenInfo start)
    {
        while (!EndsFunctionArgument())
        {
            // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
            switch (_reader.TokenKind)
            {
                case TokenKind.Arrow:
                    receiver = ParseFunctionCall(receiver, in start);
                    break;

                case TokenKind.Period when _reader.GetNextTokenKind() == TokenKind.LeftBrace:
                    CountNode();
                    MoveNext(); // skip "."
                    ThrowIfEndsFunctionArgument();
                    var objectValueSelection = ParseObjectValueSelection();

                    return new FunctionCallObjectValueSelectionNode(
                        CreateLocation(in start),
                        receiver,
                        objectValueSelection);

                case TokenKind.Period:
                    CountNode();
                    MoveNext(); // skip "."
                    ThrowIfEndsFunctionArgument();
                    var pathSegment = ParsePathSegment();

                    receiver = new FunctionCallPathNode(
                        CreateLocation(in start),
                        receiver,
                        pathSegment);
                    break;

                case TokenKind.LeftSquareBracket:
                    CountNode();
                    var listValueSelection = ParseListValueSelection();

                    return new FunctionCallListValueSelectionNode(
                        CreateLocation(in start),
                        receiver,
                        listValueSelection);

                default:
                    return receiver;
            }
        }

        return receiver;
    }

    private FunctionCallNode ParseFunctionCall(IValueSelectionNode receiver, in TokenInfo start)
    {
        CountNode();

        Expect(TokenKind.Arrow);
        ThrowIfEndsFunctionArgument();

        var name = ParseName();

        ThrowIfEndsFunctionArgument();
        Expect(TokenKind.LeftParenthesis);

        var arguments = ImmutableArray.CreateBuilder<IFunctionArgumentNode>();
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = true;

        while (_reader.TokenKind != TokenKind.RightParenthesis)
        {
            arguments.Add(ParseFunctionArgument());

            if (_reader.TokenKind is not (TokenKind.RightParenthesis or TokenKind.EndOfFile)
                && !_reader.IsPrecededByComma)
            {
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    ExpectedCommaBetweenFunctionArguments);
            }
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightParenthesis);

        return new FunctionCallNode(CreateLocation(in start), receiver, name, arguments.ToImmutable());
    }

    /// <summary>
    /// Parses a function call argument by its first tokens. A name followed by <c>=&gt;</c> is a
    /// lambda, a <c>$</c> or a name that is a lambda parameter in scope starts a value selection,
    /// and anything else is a literal, so a name that is not a parameter is an enum value.
    /// </summary>
    private IFunctionArgumentNode ParseFunctionArgument()
    {
        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (_reader.TokenKind)
        {
            case TokenKind.Name when IsLambdaStart():
                return ParseLambda();

            case TokenKind.Dollar:
                return ParseValueSelection();

            case TokenKind.Name when IsLambdaParameterInScope(_reader.Value):
                return ParseValueSelection();

            case TokenKind.LeftSquareBracket:
                return ParseFunctionArgumentList();

            case TokenKind.LeftBrace:
                return ParseFunctionArgumentObject();

            default:
                return ParseValueLiteral();
        }
    }

    private LambdaNode ParseLambda()
    {
        var start = Start();

        if (IsLambdaParameterInScope(_reader.Value))
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                LambdaParameterAlreadyDefined,
                _reader.Value.ToString());
        }

        var parameter = ParseName();

        Expect(TokenKind.FatArrow);

        (_lambdaParameters ??= []).Add(parameter.Value);

        ThrowIfEndsFunctionArgument();

        var body = ParseLambdaBody();

        _lambdaParameters.RemoveAt(_lambdaParameters.Count - 1);

        return new LambdaNode(CreateLocation(in start), parameter, body);
    }

    private IValueSelectionNode ParseLambdaBody()
    {
        // The mapping's own input is not reachable inside a lambda, so the body has to start
        // with a lambda parameter or a "$".
        if (_reader.TokenKind is TokenKind.LeftBrace or TokenKind.LeftAngleBracket
            || (_reader.TokenKind == TokenKind.Name && !IsLambdaParameterInScope(_reader.Value)))
        {
            throw new FieldSelectionMapSyntaxException(_reader, LambdaBodyMustStartWithParameter);
        }

        return ParseValueSelection();
    }

    private IFunctionArgumentNode ParseFunctionArgumentList()
    {
        var start = Start();

        Expect(TokenKind.LeftSquareBracket);

        var items = ImmutableArray.CreateBuilder<IFunctionArgumentNode>();
        var isConstant = true;
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        while (_reader.TokenKind != TokenKind.RightSquareBracket)
        {
            var item = ParseFunctionArgument();
            isConstant &= item is IValueNode;
            items.Add(item);
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightSquareBracket);

        var location = CreateLocation(in start);

        if (!isConstant)
        {
            return new FunctionArgumentListNode(location, items.ToImmutable());
        }

        var values = ImmutableArray.CreateBuilder<IValueNode>(items.Count);

        foreach (var item in items)
        {
            values.Add((IValueNode)item);
        }

        return new ListValueNode(location, values.ToImmutable());
    }

    private IFunctionArgumentNode ParseFunctionArgumentObject()
    {
        var start = Start();

        Expect(TokenKind.LeftBrace);

        var fields = ImmutableArray.CreateBuilder<FunctionArgumentObjectFieldNode>();
        var isConstant = true;
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            var fieldStart = Start();

            var name = ParseName();
            Expect(TokenKind.Colon);
            var value = ParseFunctionArgument();

            isConstant &= value is IValueNode;
            fields.Add(new FunctionArgumentObjectFieldNode(CreateLocation(in fieldStart), name, value));
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightBrace);

        var location = CreateLocation(in start);

        if (!isConstant)
        {
            return new FunctionArgumentObjectNode(location, fields.ToImmutable());
        }

        var objectFields = ImmutableArray.CreateBuilder<ObjectFieldNode>(fields.Count);

        foreach (var field in fields)
        {
            objectFields.Add(new ObjectFieldNode(field.Location, field.Name, (IValueNode)field.Value));
        }

        return new ObjectValueNode(location, objectFields.ToImmutable());
    }

    /// <summary>
    /// Determines whether a comma ends the function call argument that is being parsed, so the
    /// current token starts the next argument instead of continuing the current one.
    /// </summary>
    private readonly bool EndsFunctionArgument() => _isCommaSignificant && _reader.IsPrecededByComma;

    /// <summary>
    /// Throws if a comma ends the function call argument that is being parsed, since the current
    /// token cannot continue it.
    /// </summary>
    private readonly void ThrowIfEndsFunctionArgument()
    {
        if (EndsFunctionArgument())
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                UnexpectedToken,
                _reader.TokenKind);
        }
    }

    /// <summary>
    /// Determines whether the current name followed by <c>=&gt;</c> starts a lambda. A comma
    /// between the name and <c>=&gt;</c> ends the argument, so it does not.
    /// </summary>
    private readonly bool IsLambdaStart()
    {
        return _reader.GetNextTokenKind(out var isPrecededByComma) == TokenKind.FatArrow
            && !(_isCommaSignificant && isPrecededByComma);
    }

    private readonly bool IsLambdaParameterInScope(ReadOnlySpan<char> name)
    {
        if (_lambdaParameters is null)
        {
            return false;
        }

        foreach (var parameter in _lambdaParameters)
        {
            if (name.SequenceEqual(parameter))
            {
                return true;
            }
        }

        return false;
    }

    private PathNode ParsePath()
    {
        var start = Start();

        NameNode? contextName = null;
        NameNode? typeName = null;

        if (_reader.TokenKind == TokenKind.Dollar)
        {
            MoveNext(); // skip "$"
            ThrowIfEndsFunctionArgument();
            contextName = ParseName();
        }

        if (_reader.TokenKind == TokenKind.LeftAngleBracket && !EndsFunctionArgument())
        {
            MoveNext(); // skip "<"
            ThrowIfEndsFunctionArgument();
            typeName = ParseName();
            ThrowIfEndsFunctionArgument();
            Expect(TokenKind.RightAngleBracket);
        }

        if (contextName is not null || typeName is not null)
        {
            ThrowIfEndsFunctionArgument();
            Expect(TokenKind.Period);
        }

        var pathSegment = ParsePathSegment();
        var location = CreateLocation(in start);

        return new PathNode(location, contextName, pathSegment, typeName);
    }

    private PathSegmentNode ParsePathSegment()
    {
        var start = Start();

        var fieldName = ParseName();

        var arguments = EndsFunctionArgument() ? [] : ParseArguments();

        NameNode? typeName = null;

        if (_reader.TokenKind == TokenKind.LeftAngleBracket && !EndsFunctionArgument())
        {
            MoveNext(); // skip "<"
            ThrowIfEndsFunctionArgument();
            typeName = ParseName();
            ThrowIfEndsFunctionArgument();
            Expect(TokenKind.RightAngleBracket);
        }

        PathSegmentNode? pathSegment = null;

        if (typeName is not null)
        {
            ThrowIfEndsFunctionArgument();
            Expect(TokenKind.Period);
            ThrowIfEndsFunctionArgument();
            pathSegment = ParsePathSegment();
        }
        else if (_reader.TokenKind == TokenKind.Period
            && !EndsFunctionArgument()
            && _reader.GetNextTokenKind() != TokenKind.LeftBrace)
        {
            MoveNext(); // skip "."
            ThrowIfEndsFunctionArgument();
            pathSegment = ParsePathSegment();
        }

        var location = CreateLocation(in start);

        return new PathSegmentNode(location, fieldName, arguments, typeName, pathSegment);
    }

    private ObjectValueSelectionNode ParseObjectValueSelection()
    {
        var start = Start();

        Expect(TokenKind.LeftBrace);

        var fields = ImmutableArray.CreateBuilder<ObjectFieldSelectionNode>();
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            fields.Add(ParseObjectFieldSelection());
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightBrace);

        var location = CreateLocation(in start);

        return new ObjectValueSelectionNode(location, fields.ToImmutable());
    }

    private ObjectFieldSelectionNode ParseObjectFieldSelection()
    {
        var start = Start();

        var name = ParseName();

        var arguments = ParseArguments();

        // An object field is either "Name : SelectedValue" or the shorthand "Name Arguments?".
        // Arguments are only valid on the shorthand form, so a value selection following a
        // non-empty argument list is a syntax error.
        if (arguments.Length > 0 && _reader.TokenKind == TokenKind.Colon)
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                ArgumentsNotAllowedOnObjectFieldWithValue);
        }

        IValueSelectionNode? selectedValue = null;
        if (_reader.TokenKind == TokenKind.Colon)
        {
            MoveNext(); // skip ":"
            selectedValue = ParseValueSelectionOrChoice();
        }

        var location = CreateLocation(in start);

        return new ObjectFieldSelectionNode(location, name, arguments, selectedValue);
    }

    private ImmutableArray<ArgumentNode> ParseArguments()
    {
        if (_reader.TokenKind != TokenKind.LeftParenthesis)
        {
            return [];
        }

        Expect(TokenKind.LeftParenthesis);

        var arguments = ImmutableArray.CreateBuilder<ArgumentNode>();

        while (_reader.TokenKind != TokenKind.RightParenthesis)
        {
            arguments.Add(ParseArgument());
        }

        if (arguments.Count == 0)
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                UnexpectedToken,
                _reader.TokenKind);
        }

        Expect(TokenKind.RightParenthesis);

        return arguments.ToImmutable();
    }

    private ArgumentNode ParseArgument()
    {
        var start = Start();

        var name = ParseName();
        Expect(TokenKind.Colon);
        var value = ParseValueLiteral();

        var location = CreateLocation(in start);

        return new ArgumentNode(location, name, value);
    }

    private IValueNode ParseValueLiteral()
    {
        switch (_reader.TokenKind)
        {
            case TokenKind.LeftSquareBracket:
                return ParseListValue();

            case TokenKind.LeftBrace:
                return ParseObjectValue();

            case TokenKind.IntValue:
                return ParseIntValue();

            case TokenKind.FloatValue:
                return ParseFloatValue();

            case TokenKind.StringValue:
            case TokenKind.BlockStringValue:
                return ParseStringValue();

            case TokenKind.Name:
                return ParseEnumOrKeywordValue();

            default:
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    UnexpectedToken,
                    _reader.TokenKind);
        }
    }

    private ListValueNode ParseListValue()
    {
        var start = Start();

        Expect(TokenKind.LeftSquareBracket);

        var items = ImmutableArray.CreateBuilder<IValueNode>();

        while (_reader.TokenKind != TokenKind.RightSquareBracket)
        {
            items.Add(ParseValueLiteral());
        }

        Expect(TokenKind.RightSquareBracket);

        var location = CreateLocation(in start);

        return new ListValueNode(location, items.ToImmutable());
    }

    private ObjectValueNode ParseObjectValue()
    {
        var start = Start();

        Expect(TokenKind.LeftBrace);

        var fields = ImmutableArray.CreateBuilder<ObjectFieldNode>();

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            fields.Add(ParseObjectField());
        }

        Expect(TokenKind.RightBrace);

        var location = CreateLocation(in start);

        return new ObjectValueNode(location, fields.ToImmutable());
    }

    private ObjectFieldNode ParseObjectField()
    {
        var start = Start();

        var name = ParseName();
        Expect(TokenKind.Colon);
        var value = ParseValueLiteral();

        var location = CreateLocation(in start);

        return new ObjectFieldNode(location, name, value);
    }

    private IntValueNode ParseIntValue()
    {
        var start = Start();
        var value = _reader.Value.ToString();
        Expect(TokenKind.IntValue);
        var location = CreateLocation(in start);

        return new IntValueNode(location, value);
    }

    private FloatValueNode ParseFloatValue()
    {
        var start = Start();
        var value = _reader.Value.ToString();
        Expect(TokenKind.FloatValue);
        var location = CreateLocation(in start);

        return new FloatValueNode(location, value);
    }

    private StringValueNode ParseStringValue()
    {
        var start = Start();
        var isBlock = _reader.TokenKind == TokenKind.BlockStringValue;

        // The reader exposes the raw lexeme between the quotes. Decode it into the semantic
        // value before advancing, since the span is only valid until the next read.
        var value = isBlock
            ? StringValueHelper.TrimBlockString(_reader.Value)
            : StringValueHelper.UnescapeString(_reader.Value, _reader);

        if (!_reader.Skip(TokenKind.StringValue) && !_reader.Skip(TokenKind.BlockStringValue))
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                InvalidToken,
                TokenKind.StringValue,
                _reader.TokenKind);
        }

        var location = CreateLocation(in start);

        return new StringValueNode(location, value, isBlock);
    }

    private IValueNode ParseEnumOrKeywordValue()
    {
        var start = Start();
        var value = _reader.Value.ToString();
        Expect(TokenKind.Name);
        var location = CreateLocation(in start);

        return value switch
        {
            "true" => new BooleanValueNode(location, true),
            "false" => new BooleanValueNode(location, false),
            "null" => new NullValueNode(location),
            _ => new EnumValueNode(location, value)
        };
    }

    private ListValueSelectionNode ParseListValueSelection()
    {
        var start = Start();

        Expect(TokenKind.LeftSquareBracket);

        ListValueSelectionNode? selectedListValue = null;
        IValueSelectionNode? selectedValue = null;
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        if (_reader.TokenKind == TokenKind.LeftSquareBracket)
        {
            selectedListValue = ParseListValueSelection();
        }
        else
        {
            selectedValue = ParseValueSelectionOrChoice();
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightSquareBracket);

        var location = CreateLocation(in start);

        if (selectedListValue is not null)
        {
            return new ListValueSelectionNode(location, selectedListValue);
        }

        if (selectedValue is not null)
        {
            return new ListValueSelectionNode(location, selectedValue);
        }

        throw new InvalidOperationException();
    }

    private NameNode ParseName()
    {
        var start = Start();
        var name = ExpectName();
        var location = CreateLocation(in start);

        return new NameNode(location, name);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private TokenInfo Start()
    {
        CountNode();

        return _options.NoLocations
            ? default
            : new TokenInfo(_reader.Start, _reader.End, _reader.Line, _reader.Column);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void CountNode()
    {
        if (++_parsedNodes > _options.MaxAllowedNodes)
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                string.Format(MaxAllowedNodesExceeded, _options.MaxAllowedNodes));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool MoveNext() => _reader.Read();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Expect(TokenKind tokenKind)
    {
        if (!_reader.Skip(tokenKind))
        {
            throw new FieldSelectionMapSyntaxException(
                _reader,
                InvalidToken,
                tokenKind,
                _reader.TokenKind);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private string ExpectName()
    {
        if (_reader.TokenKind == TokenKind.Name)
        {
            var name = _reader.Value.ToString();
            MoveNext();

            return name;
        }

        throw new FieldSelectionMapSyntaxException(
            _reader,
            InvalidToken,
            TokenKind.Name,
            _reader.TokenKind);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Location? CreateLocation(in TokenInfo start)
    {
        return _options.NoLocations
            ? null
            : new Location(start.Start, _reader.End, start.Line, start.Column);
    }
}
