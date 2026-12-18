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

    internal FieldSelectionMapParser(
        ReadOnlySpan<char> sourceText,
        int position,
        int line,
        int lineStart)
    {
        _options = FieldSelectionMapParserOptions.Default;
        _reader = new FieldSelectionMapReader(sourceText, _options.MaxAllowedTokens, position, line, lineStart);
    }

    internal (IValueSelectionNode Node, int Position) ParseTemplateExpression()
    {
        var opening = _reader;
        try
        {
            Expect(TokenKind.StartOfFile);
            Expect(TokenKind.LeftBrace);
            var node = ParseValueSelectionOrChoice(allowRootList: false, isArgument: false);
            if (_reader.TokenKind == TokenKind.EndOfFile)
            {
                throw new FieldSelectionMapSyntaxException(opening, "Unterminated template expression.");
            }

            if (_reader.TokenKind != TokenKind.RightBrace)
            {
                throw new FieldSelectionMapSyntaxException(_reader, InvalidToken, TokenKind.RightBrace, _reader.TokenKind);
            }

            return (node, _reader.Position);
        }
        catch (FieldSelectionMapSyntaxException) when (
            _reader.TokenKind == TokenKind.EndOfFile || _reader.ReachedEndDuringToken)
        {
            throw new FieldSelectionMapSyntaxException(opening, "Unterminated template expression.");
        }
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

        var selectedValue = ParseValueSelectionOrChoice(allowRootList: true, isArgument: false);

        Expect(TokenKind.EndOfFile);

        return selectedValue;
    }

    /// <summary>
    /// Parses a value selection or a choice of value selections. In argument position, which is
    /// a function call argument or a lambda body, every operand has to start with a lambda
    /// parameter or a <c>$</c>.
    /// </summary>
    private IValueSelectionNode ParseValueSelectionOrChoice(bool allowRootList, bool isArgument)
    {
        // In argument position the node is only counted once the source text turns out to be a
        // choice.
        var start = isArgument ? CurrentToken() : Start();

        var first = ParseCoalesce(allowRootList, isArgument);
        ImmutableArray<IValueSelectionNode>.Builder? branches = null;

        while (_reader.TokenKind == TokenKind.Pipe)
        {
            if (branches is null)
            {
                if (isArgument)
                {
                    CountNode();
                }

                branches = ImmutableArray.CreateBuilder<IValueSelectionNode>();
                branches.Add(first);
            }

            MoveNext(); // skip "|"
            branches.Add(ParseCoalesce(allowRootList, isArgument));
        }

        var location = CreateLocation(in start);

        return branches is null
            ? first
            : new ChoiceValueSelectionNode(location, branches.ToImmutable());
    }

    private IValueSelectionNode ParseCoalesce(bool allowRootList, bool isArgument)
    {
        var start = CurrentToken();

        var first = ParseOperand(allowRootList, isArgument);

        if (_reader.TokenKind != TokenKind.QuestionQuestion)
        {
            return first;
        }

        // The node is only counted once the source text turns out to be a coalesce.
        CountNode();

        var branches = ImmutableArray.CreateBuilder<IValueSelectionNode>();
        branches.Add(first);

        while (_reader.TokenKind == TokenKind.QuestionQuestion)
        {
            MoveNext(); // skip "??"
            branches.Add(ParseOperand(allowRootList, isArgument));
        }

        return new CoalesceValueSelectionNode(CreateLocation(in start), branches.ToImmutable());
    }

    private IValueSelectionNode ParseOperand(bool allowRootList, bool isArgument)
    {
        if (isArgument)
        {
            ExpectArgumentOperandStart();
        }

        return ParseValueSelection(allowRootList);
    }

    private readonly void ExpectArgumentOperandStart()
    {
        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (_reader.TokenKind)
        {
            case TokenKind.Dollar:
                return;

            case TokenKind.Name when IsLambdaParameterInScope(_reader.Value):
                return;

            case TokenKind.Name:
            case TokenKind.LeftBrace:
            case TokenKind.LeftAngleBracket:
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    ArgumentOperandMustStartWithParameter);

            default:
                // A string token is a key outside of function call arguments, so it does not
                // start an operand here.
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    UnexpectedToken,
                    _reader.TokenKind);
        }
    }

    private IValueSelectionNode ParseValueSelection(bool allowRootList)
    {
        var start = Start();

        PathNode? path = null;
        ObjectValueSelectionNode? objectValueSelection = null;

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (_reader.TokenKind)
        {
            case TokenKind.Dollar when PeekNextTokenKind() == TokenKind.LeftParenthesis:
                // For a fixed value.
                return ParseFixedValueSelection(in start);

            case TokenKind.Dollar: // For a ContextReference.
            case TokenKind.Name: // For a PathSegment.
            case TokenKind.StringValue: // For a quoted PathSegment.
            case TokenKind.LeftAngleBracket: // For a <TypeName>.
                path = ParsePath();

                // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
                switch (_reader.TokenKind)
                {
                    case TokenKind.Period:
                        MoveNext(); // skip "."
                        objectValueSelection = ParseObjectValueSelection();
                        break;

                    case TokenKind.LeftSquareBracket:
                        var listValueSelection = ParseListValueSelection(allowArrowContinuation: true, out var listEnd);
                        var continuesWithCall = _reader.TokenKind == TokenKind.Arrow;
                        var location = continuesWithCall ? CreateLocation(in start, listEnd) : CreateLocation(in start);
                        var projection = new PathListValueSelectionNode(location, path, listValueSelection);

                        return continuesWithCall ? ParseFunctionCallChain(projection, in start) : projection;

                    case TokenKind.Arrow:
                        return ParseFunctionCallChain(path, in start);
                }

                break;

            case TokenKind.LeftSquareBracket when allowRootList:
                return ParseListValueSelection();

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

        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        Expect(TokenKind.LeftParenthesis);

        var value = ParseValueLiteral();

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightParenthesis);

        IValueSelectionNode literal = new LiteralValueSelectionNode(CreateLocation(in literalStart), value);

        return _reader.TokenKind
                is TokenKind.Arrow
                or TokenKind.Period
                or TokenKind.LeftSquareBracket
            ? ParseFunctionCallChain(literal, in start)
            : literal;
    }

    private IValueSelectionNode ParseFunctionCallChain(IValueSelectionNode receiver, in TokenInfo start)
    {
        var hasCall = false;
        var hasProjection = receiver is PathListValueSelectionNode;

        while (true)
        {
            // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
            switch (_reader.TokenKind)
            {
                case TokenKind.Arrow:
                    receiver = ParseFunctionCall(receiver, in start, hasProjection);
                    hasCall = true;
                    break;

                case TokenKind.Period when PeekNextTokenKind() == TokenKind.LeftBrace:
                    CountNode();
                    MoveNext(); // skip "."
                    var objectValueSelection = ParseObjectValueSelection();

                    return new FunctionCallObjectValueSelectionNode(
                        CreateLocation(in start),
                        receiver,
                        objectValueSelection);

                case TokenKind.Period:
                    CountNode();
                    MoveNext(); // skip "."
                    var pathSegment = ParsePathSegment();

                    receiver = new FunctionCallPathNode(
                        CreateLocation(in start),
                        receiver,
                        pathSegment);
                    break;

                case TokenKind.LeftSquareBracket:
                    CountNode();
                    var listValueSelection = ParseListValueSelection(allowArrowContinuation: hasCall, out var listEnd);
                    var continuesWithCall = hasCall && _reader.TokenKind == TokenKind.Arrow;
                    var location = continuesWithCall ? CreateLocation(in start, listEnd) : CreateLocation(in start);
                    receiver = new FunctionCallListValueSelectionNode(location, receiver, listValueSelection);

                    if (!continuesWithCall)
                    {
                        return receiver;
                    }

                    hasProjection = true;
                    break;

                default:
                    return receiver;
            }
        }
    }

    private FunctionCallNode ParseFunctionCall(
        IValueSelectionNode receiver,
        in TokenInfo start,
        bool hasProjectedReceiver)
    {
        CountNode();

        Expect(TokenKind.Arrow);

        var name = ParseName();

        var arguments = ImmutableArray.CreateBuilder<IFunctionArgumentNode>();
        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = true;

        Expect(TokenKind.LeftParenthesis);

        // Arguments: '(' [ argument ( ',' argument )* [ ',' ] ] ')'
        while (_reader.TokenKind != TokenKind.RightParenthesis)
        {
            arguments.Add(ParseFunctionArgument());

            if (_reader.TokenKind is TokenKind.RightParenthesis or TokenKind.EndOfFile)
            {
                break;
            }

            if (_reader.TokenKind != TokenKind.Comma)
            {
                throw new FieldSelectionMapSyntaxException(
                    _reader,
                    ExpectedCommaBetweenFunctionArguments);
            }

            MoveNext(); // skip ","
        }

        _isCommaSignificant = wasCommaSignificant;

        var callEnd = _reader.End;
        Expect(TokenKind.RightParenthesis);

        var location = hasProjectedReceiver ? CreateLocation(in start, callEnd) : CreateLocation(in start);
        return new FunctionCallNode(location, receiver, name, arguments.ToImmutable());
    }

    /// <summary>
    /// Parses a function call argument by its first tokens. A name followed by <c>=&gt;</c> is a
    /// lambda, a <c>$</c> or a name that is a lambda parameter in scope starts a value selection,
    /// and anything else is a literal, so a name that is not a parameter is an enum value and a
    /// string token is a string value.
    /// </summary>
    private IFunctionArgumentNode ParseFunctionArgument()
    {
        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch (_reader.TokenKind)
        {
            case TokenKind.Name when IsLambdaStart():
                return ParseLambda();

            case TokenKind.Dollar:
            case TokenKind.Name when IsLambdaParameterInScope(_reader.Value):
                return ParseValueSelectionOrChoice(allowRootList: false, isArgument: true);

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

        return ParseValueSelectionOrChoice(allowRootList: false, isArgument: true);
    }

    private IFunctionArgumentNode ParseFunctionArgumentList()
    {
        var start = Start();

        Expect(TokenKind.LeftSquareBracket);

        var items = ImmutableArray.CreateBuilder<IFunctionArgumentNode>();
        var isConstant = true;

        while (_reader.TokenKind != TokenKind.RightSquareBracket)
        {
            var item = ParseFunctionArgument();
            isConstant &= item is IValueNode;
            items.Add(item);

            // A comma ends the element, it is optional between elements.
            Skip(TokenKind.Comma);
        }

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

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            var fieldStart = Start();

            var name = ParseName();
            Expect(TokenKind.Colon);
            var value = ParseFunctionArgument();

            isConstant &= value is IValueNode;
            fields.Add(new FunctionArgumentObjectFieldNode(CreateLocation(in fieldStart), name, value));

            // A comma ends the element, it is optional between elements.
            Skip(TokenKind.Comma);
        }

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

    private readonly bool IsLambdaStart() => PeekNextTokenKind() == TokenKind.FatArrow;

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
            contextName = ParseName();
        }

        if (_reader.TokenKind == TokenKind.LeftAngleBracket)
        {
            MoveNext(); // skip "<"
            typeName = ParseName();
            Expect(TokenKind.RightAngleBracket);
        }

        if (contextName is not null || typeName is not null)
        {
            Expect(TokenKind.Period);
        }

        var pathSegment = ParsePathSegment();
        var location = CreateLocation(in start);

        return new PathNode(location, contextName, pathSegment, typeName);
    }

    private PathSegmentNode ParsePathSegment()
    {
        var start = Start();

        var isQuoted = _reader.TokenKind == TokenKind.StringValue;
        var fieldName = isQuoted ? ParseQuotedName() : ParseName();

        // A quoted key takes neither arguments nor a type condition.
        var arguments = isQuoted ? [] : ParseArguments();

        NameNode? typeName = null;

        if (!isQuoted && _reader.TokenKind == TokenKind.LeftAngleBracket)
        {
            MoveNext(); // skip "<"
            typeName = ParseName();
            Expect(TokenKind.RightAngleBracket);
        }

        PathSegmentNode? pathSegment = null;

        if (typeName is not null)
        {
            Expect(TokenKind.Period);
            pathSegment = ParsePathSegment();
        }
        else if (_reader.TokenKind == TokenKind.Period
            && PeekNextTokenKind() != TokenKind.LeftBrace)
        {
            MoveNext(); // skip "."
            pathSegment = ParsePathSegment();
        }

        var location = CreateLocation(in start);

        return new PathSegmentNode(location, fieldName, arguments, typeName, pathSegment, isQuoted);
    }

    private ObjectValueSelectionNode ParseObjectValueSelection()
    {
        var start = Start();

        Expect(TokenKind.LeftBrace);

        var fields = ImmutableArray.CreateBuilder<ObjectFieldSelectionNode>();

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            fields.Add(ParseObjectFieldSelection());

            // Inside function call arguments a comma ends the field, it is optional between fields.
            Skip(TokenKind.Comma);
        }

        Expect(TokenKind.RightBrace);

        var location = CreateLocation(in start);

        return new ObjectValueSelectionNode(location, fields.ToImmutable());
    }

    private ObjectFieldSelectionNode ParseObjectFieldSelection()
    {
        var start = Start();

        if (_reader.TokenKind == TokenKind.StringValue)
        {
            // A quoted member name is always followed by a value selection, there is no
            // shorthand form for it.
            var quotedName = ParseQuotedName();

            Expect(TokenKind.Colon);

            var quotedValue = ParseValueSelectionOrChoice(allowRootList: false, isArgument: false);

            return new ObjectFieldSelectionNode(
                CreateLocation(in start),
                quotedName,
                [],
                quotedValue,
                isNameQuoted: true);
        }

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
            selectedValue = ParseValueSelectionOrChoice(allowRootList: false, isArgument: false);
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

        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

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

        _isCommaSignificant = wasCommaSignificant;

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

        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        Expect(TokenKind.LeftSquareBracket);

        var items = ImmutableArray.CreateBuilder<IValueNode>();

        while (_reader.TokenKind != TokenKind.RightSquareBracket)
        {
            items.Add(ParseValueLiteral());
        }

        _isCommaSignificant = wasCommaSignificant;

        Expect(TokenKind.RightSquareBracket);

        var location = CreateLocation(in start);

        return new ListValueNode(location, items.ToImmutable());
    }

    private ObjectValueNode ParseObjectValue()
    {
        var start = Start();

        var wasCommaSignificant = _isCommaSignificant;
        _isCommaSignificant = false;

        Expect(TokenKind.LeftBrace);

        var fields = ImmutableArray.CreateBuilder<ObjectFieldNode>();

        while (_reader.TokenKind != TokenKind.RightBrace)
        {
            fields.Add(ParseObjectField());
        }

        _isCommaSignificant = wasCommaSignificant;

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

        if (!Skip(TokenKind.StringValue) && !Skip(TokenKind.BlockStringValue))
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
        => ParseListValueSelection(allowArrowContinuation: false, out _);

    private ListValueSelectionNode ParseListValueSelection(bool allowArrowContinuation, out int end)
    {
        var start = Start();

        Expect(TokenKind.LeftSquareBracket);

        ListValueSelectionNode? selectedListValue = null;
        IValueSelectionNode? selectedValue = null;

        if (_reader.TokenKind == TokenKind.LeftSquareBracket)
        {
            selectedListValue = ParseListValueSelection();
        }
        else
        {
            selectedValue = ParseValueSelectionOrChoice(allowRootList: false, isArgument: false);
        }

        // Inside function call arguments a comma ends the element.
        Skip(TokenKind.Comma);

        end = _reader.End;
        Expect(TokenKind.RightSquareBracket);

        var location = allowArrowContinuation && _reader.TokenKind == TokenKind.Arrow
            ? CreateLocation(in start, end)
            : CreateLocation(in start);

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

    private NameNode ParseQuotedName()
    {
        var start = Start();

        var value = StringValueHelper.UnescapeString(_reader.Value, _reader);

        if (value.Length == 0)
        {
            throw new FieldSelectionMapSyntaxException(_reader, QuotedKeyCannotBeEmpty);
        }

        Expect(TokenKind.StringValue);

        return new NameNode(CreateLocation(in start), value);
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

        return CurrentToken();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly TokenInfo CurrentToken()
    {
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

    /// <summary>
    /// Reads the next token. Commas are skipped unless they are significant, which they are only
    /// between the arguments of a function call.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MoveNext() => _reader.Read(skipCommas: !_isCommaSignificant);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly TokenKind PeekNextTokenKind()
        => _reader.GetNextTokenKind(skipCommas: !_isCommaSignificant);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool Skip(TokenKind tokenKind)
    {
        if (_reader.TokenKind == tokenKind)
        {
            MoveNext();

            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Expect(TokenKind tokenKind)
    {
        if (!Skip(tokenKind))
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
    private Location? CreateLocation(in TokenInfo start) => CreateLocation(in start, _reader.End);

    private Location? CreateLocation(in TokenInfo start, int end)
    {
        return _options.NoLocations
            ? null
            : new Location(start.Start, end, start.Line, start.Column);
    }
}
