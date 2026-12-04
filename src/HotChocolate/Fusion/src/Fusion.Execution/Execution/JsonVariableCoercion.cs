using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Features;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution;

internal ref struct JsonVariableCoercion
{
    private const int MaxAllowedDepth = 64;
    private const int MaxPathSegments = MaxAllowedDepth + 2;
    private readonly IFeatureProvider _context;
    private readonly bool _ignoreAdditionalInputFields;
    private readonly ref Utf8MemoryBuilder? _memory;
    private DeferredPathSegmentBuffer _pathSegments;
    private int _pathSegmentCount;

    public JsonVariableCoercion(
        IFeatureProvider context,
        ref Utf8MemoryBuilder? memory,
        bool ignoreAdditionalInputFields)
    {
        _context = context;
        _ignoreAdditionalInputFields = ignoreAdditionalInputFields;
        _memory = ref memory;
        _pathSegments = default;
        _pathSegmentCount = 0;
    }

    public bool TryCoerceVariableValue(
        string variableName,
        IInputType variableType,
        JsonElement inputValue,
        [NotNullWhen(true)] out VariableValue? variableValue,
        [NotNullWhen(false)] out IError? error)
    {
        if (inputValue.ValueKind is JsonValueKind.Undefined)
        {
            throw new ArgumentException("Undefined JSON value kind.");
        }

        PushPathSegment(variableName);

        try
        {
            if (TryParseAndValidate(variableType, inputValue, 0, out var valueLiteral, out error))
            {
                variableValue = new VariableValue(variableName, variableType, valueLiteral);
                return true;
            }

            variableValue = null;
            return false;
        }
        catch
        {
            _memory?.Abandon();
            _memory = null;
            throw;
        }
        finally
        {
            PopPathSegment();
        }
    }

    private bool TryParseAndValidate(
        IInputType type,
        JsonElement element,
        int depth,
        [NotNullWhen(true)] out IValueNode? value,
        [NotNullWhen(false)] out IError? error)
    {
        if (depth > MaxAllowedDepth)
        {
            throw new InvalidOperationException("Max allowed depth reached.");
        }

        // Handle NonNull types
        if (type.Kind is TypeKind.NonNull)
        {
            if (element.ValueKind is JsonValueKind.Null)
            {
                value = null;
                error = ErrorBuilder.New()
                    .SetMessage("The value is not a non-null value.")
                    .SetExtension("variable", $"{BuildPath()}")
                    .Build();
                return false;
            }

            type = (IInputType)type.InnerType();
        }

        // Handle null values
        if (element.ValueKind is JsonValueKind.Null)
        {
            value = NullValueNode.Default;
            error = null;
            return true;
        }

        // Handle List types
        if (type.Kind is TypeKind.List)
        {
            var elementType = (IInputType)type.ListType().ElementType;

            if (element.ValueKind is not JsonValueKind.Array)
            {
                if (!TryParseAndValidate(
                    elementType,
                    element,
                    depth + 1,
                    out var itemValue,
                    out error))
                {
                    value = null;
                    return false;
                }

                value = new ListValueNode(itemValue);
                error = null;
                return true;
            }

            var buffer = ArrayPool<IValueNode>.Shared.Rent(64);
            var count = 0;

            try
            {
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    if (count == buffer.Length)
                    {
                        var temp = buffer;
                        var tempSpan = temp.AsSpan();
                        buffer = ArrayPool<IValueNode>.Shared.Rent(count * 2);
                        tempSpan.CopyTo(buffer);
                        tempSpan.Clear();
                        ArrayPool<IValueNode>.Shared.Return(temp);
                    }

                    PushPathSegment(index);

                    try
                    {
                        if (!TryParseAndValidate(
                            elementType,
                            item,
                            depth + 1,
                            out var itemValue,
                            out error))
                        {
                            value = null;
                            return false;
                        }

                        buffer[count++] = itemValue;
                    }
                    finally
                    {
                        PopPathSegment();
                    }

                    index++;
                }

                value = new ListValueNode(buffer.AsSpan(0, count).ToArray());
                error = null;
                return true;
            }
            finally
            {
                buffer.AsSpan(0, count).Clear();
                ArrayPool<IValueNode>.Shared.Return(buffer);
            }
        }

        // Handle InputObject types
        if (type.Kind is TypeKind.InputObject)
        {
            return TryParseInputObject(type, element, depth, out value, out error);
        }

        // Handle Scalar types
        if (type is FusionScalarTypeDefinition scalarType)
        {
            return TryParseScalar(scalarType, element, depth, out value, out error);
        }

        // Handle Enum types
        if (type is FusionEnumTypeDefinition enumType)
        {
            return TryParseEnum(enumType, element, out value, out error);
        }

        throw new NotSupportedException(
            $"The type `{type.FullTypeName()}` is not a valid input type.");
    }

    private bool TryParseInputObject(
        IInputType type,
        JsonElement element,
        int depth,
        [NotNullWhen(true)] out IValueNode? value,
        [NotNullWhen(false)] out IError? error)
    {
        if (element.ValueKind is not JsonValueKind.Object)
        {
            value = null;
            error = ErrorBuilder.New()
                .SetMessage("The value is not an object value.")
                .SetExtension("variable", $"{BuildPath()}")
                .Build();
            return false;
        }

        var inputObjectType = (FusionInputObjectTypeDefinition)type;
        var oneOf = inputObjectType.IsOneOf;

        var fieldCount = 0;

        if (oneOf)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (_ignoreAdditionalInputFields
                    && !TryGetInputField(inputObjectType, property, out _))
                {
                    continue;
                }

                if (++fieldCount > 1)
                {
                    break;
                }
            }
        }

        if (oneOf && fieldCount is 0)
        {
            value = null;
            error = ErrorBuilder.New()
                .SetMessage("The OneOf Input Object `{0}` requires that exactly one field is supplied and that field must not be `null`. OneOf Input Objects are a special variant of Input Objects where the type system asserts that exactly one of the fields must be set and non-null.", inputObjectType.Name)
                .SetCode(ErrorCodes.Execution.OneOfNoFieldSet)
                .SetPath(BuildPath())
                .Build();
            return false;
        }

        if (oneOf && fieldCount > 1)
        {
            value = null;
            error = ErrorBuilder.New()
                .SetMessage("More than one field of the OneOf Input Object `{0}` is set. OneOf Input Objects are a special variant of Input Objects where the type system asserts that exactly one of the fields must be set and non-null.", inputObjectType.Name)
                .SetCode(ErrorCodes.Execution.OneOfMoreThanOneFieldSet)
                .SetPath(BuildPath())
                .Build();
            return false;
        }

        var numberOfInputFields = inputObjectType.Fields.Count;
        var processedCount = 0;
        bool[]? processedBuffer = null;
        var processed = depth <= 256 && numberOfInputFields <= 32
            ? stackalloc bool[numberOfInputFields]
            : processedBuffer = ArrayPool<bool>.Shared.Rent(numberOfInputFields);

        if (processedBuffer is not null)
        {
            processed.Clear();
        }

        var buffer = ArrayPool<ObjectFieldNode>.Shared.Rent(64);
        var count = 0;

        try
        {
            foreach (var property in element.EnumerateObject())
            {
                if (!TryGetInputField(inputObjectType, property, out var fieldDefinition))
                {
                    if (_ignoreAdditionalInputFields)
                    {
                        continue;
                    }

                    value = null;
                    error = ErrorBuilder.New()
                        .SetMessage(
                            "The field `{0}` is not defined on the input object type `{1}`.",
                            property.Name,
                            inputObjectType.Name)
                        .SetExtension("variable", $"{BuildPath()}")
                        .Build();
                    return false;
                }

                // we keep the first occurrence of a repeated property.
                if (processed[fieldDefinition.Index])
                {
                    continue;
                }

                if (oneOf && property.Value.ValueKind is JsonValueKind.Null)
                {
                    value = null;
                    error = ErrorBuilder.New()
                        .SetMessage("`null` was set to the field `{0}` of the OneOf Input Object `{1}`. OneOf Input Objects are a special variant of Input Objects where the type system asserts that exactly one of the fields must be set and non-null.", property.Name, inputObjectType.Name)
                        .SetCode(ErrorCodes.Execution.OneOfFieldIsNull)
                        .SetPath(BuildPath())
                        .SetCoordinate(fieldDefinition.Coordinate)
                        .Build();
                    return false;
                }

                if (count == buffer.Length)
                {
                    var temp = buffer;
                    var tempSpan = temp.AsSpan();
                    buffer = ArrayPool<ObjectFieldNode>.Shared.Rent(count * 2);
                    tempSpan.CopyTo(buffer);
                    tempSpan.Clear();
                    ArrayPool<ObjectFieldNode>.Shared.Return(temp);
                }

                PushPathSegment(fieldDefinition.Name);

                try
                {
                    if (!TryParseAndValidate(
                        fieldDefinition.Type,
                        property.Value,
                        depth + 1,
                        out var fieldValue,
                        out error))
                    {
                        value = null;
                        return false;
                    }

                    buffer[count++] = new ObjectFieldNode(null, fieldDefinition.NameNode, fieldValue);
                    processed[fieldDefinition.Index] = true;
                    processedCount++;
                }
                finally
                {
                    PopPathSegment();
                }
            }

            // Check for missing required fields
            if (!oneOf && processedCount != numberOfInputFields)
            {
                for (var i = 0; i < numberOfInputFields; i++)
                {
                    if (!processed[i])
                    {
                        var field = inputObjectType.Fields[i];

                        if (field.Type.Kind == TypeKind.NonNull && field.DefaultValue is null)
                        {
                            value = null;
                            error = ErrorBuilder.New()
                                .SetMessage("The required input field `{0}` is missing.", field.Name)
                                .SetPath(BuildPath(field.Name))
                                .SetExtension("field", field.Coordinate.ToString())
                                .Build();
                            return false;
                        }
                    }
                }
            }

            value = new ObjectValueNode(buffer.AsSpan(0, count).ToArray());
            error = null;
            return true;
        }
        finally
        {
            buffer.AsSpan(0, count).Clear();
            ArrayPool<ObjectFieldNode>.Shared.Return(buffer);

            if (processedBuffer is not null)
            {
                ArrayPool<bool>.Shared.Return(processedBuffer);
            }
        }
    }

    private static bool TryGetInputField(
        FusionInputObjectTypeDefinition inputObjectType,
        JsonProperty property,
        [NotNullWhen(true)] out FusionInputFieldDefinition? field)
    {
#if NET10_0_OR_GREATER
        var utf8Name = JsonMarshal.GetRawUtf8PropertyName(property);

        if (inputObjectType.Fields.TryGetField(utf8Name, out field))
        {
            return true;
        }

        if (utf8Name.IndexOf((byte)'\\') == -1)
        {
            return false;
        }
#endif

        return inputObjectType.Fields.TryGetField(property.Name, out field);
    }

    private readonly bool TryParseScalar(
        FusionScalarTypeDefinition scalarType,
        JsonElement element,
        int depth,
        [NotNullWhen(true)] out IValueNode? value,
        [NotNullWhen(false)] out IError? error)
    {
        if (scalarType.IsUpload)
        {
            if (element.ValueKind is JsonValueKind.String
                && element.GetString() is { Length: > 0 } fileKey
                && _context.Features.Get<IFileLookup>() is { } fileLookup
                && fileLookup.TryGetFile(fileKey, out _))
            {
                value = new StringValueNode($"$.file({fileKey})");
                error = null;
                return true;
            }

            error = ErrorBuilder.New()
                .SetMessage("The value is not a valid file.")
                .SetExtension("variable", $"{BuildPath()}")
                .Build();
            value = null;
            return false;
        }
        else
        {
            value = ParseLiteral(element, depth);

            if (value is FloatValueNode floatValue
                && TryConvertToIntegralInt(scalarType, floatValue, out var intValue))
            {
                value = intValue;
            }

            if (!((IScalarTypeDefinition)scalarType).IsValueCompatible(value)
                || (value is IntValueNode intLiteral
                    && IsBuiltInInt(scalarType)
                    && !IsInt32(intLiteral.AsSpan())))
            {
                error = ErrorBuilder.New()
                    .SetMessage(
                        "The value `{0}` is not a valid value for the scalar type `{1}`.",
                        value,
                        scalarType.Name)
                    .SetExtension("variable", $"{BuildPath()}")
                    .Build();
                value = null;
                return false;
            }
        }

        error = null;
        return true;
    }

    private readonly bool TryConvertToIntegralInt(
        FusionScalarTypeDefinition scalarType,
        FloatValueNode floatValue,
        [NotNullWhen(true)] out IntValueNode? intValue)
    {
        const ScalarSerializationType rejected =
            ScalarSerializationType.Float | ScalarSerializationType.String;

        intValue = null;

        if ((scalarType.SerializationType & ScalarSerializationType.Int) == 0
            || (scalarType.SerializationType & rejected) != 0)
        {
            return false;
        }

        Span<byte> buffer = stackalloc byte[MaxIntegralDigits + 1];

        if (!TryWriteIntegralText(floatValue.AsSpan(), buffer, out var written)
            || (IsBuiltInInt(scalarType) && !IsInt32(buffer[..written])))
        {
            return false;
        }

        intValue = new IntValueNode(WriteValue(buffer[..written]));
        return true;
    }

    private static bool IsBuiltInInt(FusionScalarTypeDefinition scalarType)
        => scalarType.Name.Equals(SpecScalarNames.Int.Name, StringComparison.Ordinal);

    private static bool IsInt32(ReadOnlySpan<byte> integerText)
        => Utf8Parser.TryParse(integerText, out int _, out var consumed)
            && consumed == integerText.Length;

    private const int MaxIntegralDigits = 20;
    private const int MaxExponentDigits = 4;

    /// <summary>
    /// Writes the canonical integer text of a JSON number lexeme to <paramref name="destination"/>.
    /// Returns false when the number is not integral, has more than 20 integer digits,
    /// or has a non-zero significand and an exponent of more than 4 digits.
    /// </summary>
    private static bool TryWriteIntegralText(
        ReadOnlySpan<byte> number,
        Span<byte> destination,
        out int written)
    {
        written = 0;

        var negative = number[0] == (byte)'-';

        if (negative)
        {
            number = number[1..];
        }

        var exponentIndex = number.IndexOfAny((byte)'e', (byte)'E');
        var mantissa = exponentIndex < 0 ? number : number[..exponentIndex];

        // a zero significand is zero whatever its exponent.
        if (mantissa.IndexOfAnyExcept((byte)'0', (byte)'.') < 0)
        {
            destination[0] = (byte)'0';
            written = 1;
            return true;
        }

        var exponent = 0;

        if (exponentIndex >= 0)
        {
            var exponentDigits = number[(exponentIndex + 1)..];
            var negativeExponent = exponentDigits[0] == (byte)'-';

            if (exponentDigits[0] is (byte)'-' or (byte)'+')
            {
                exponentDigits = exponentDigits[1..];
            }

            exponentDigits = exponentDigits.TrimStart((byte)'0');

            if (exponentDigits.Length > MaxExponentDigits)
            {
                return false;
            }

            foreach (var digit in exponentDigits)
            {
                exponent = (exponent * 10) + (digit - (byte)'0');
            }

            if (negativeExponent)
            {
                exponent = -exponent;
            }
        }

        var pointIndex = mantissa.IndexOf((byte)'.');
        var integerPart = pointIndex < 0 ? mantissa : mantissa[..pointIndex];
        var fractionPart = pointIndex < 0 ? default : mantissa[(pointIndex + 1)..];

        // the decimal point sits after this many digits of the integer and fraction digits.
        var digitCount = integerPart.Length + fractionPart.Length;
        var leftCount = Math.Clamp(integerPart.Length + exponent, 0, digitCount);
        var trailingZeros = Math.Max(integerPart.Length + exponent - digitCount, 0);

        var leftInteger = integerPart[..Math.Min(leftCount, integerPart.Length)];
        var leftFraction = fractionPart[..Math.Max(leftCount - integerPart.Length, 0)];
        var rightInteger = integerPart[leftInteger.Length..];
        var rightFraction = fractionPart[leftFraction.Length..];

        if (rightInteger.IndexOfAnyExcept((byte)'0') >= 0
            || rightFraction.IndexOfAnyExcept((byte)'0') >= 0)
        {
            return false;
        }

        leftInteger = leftInteger.TrimStart((byte)'0');

        if (leftInteger.IsEmpty)
        {
            leftFraction = leftFraction.TrimStart((byte)'0');
        }

        var length = leftInteger.Length + leftFraction.Length;

        if (length + trailingZeros > MaxIntegralDigits)
        {
            return false;
        }

        if (negative)
        {
            destination[written++] = (byte)'-';
        }

        leftInteger.CopyTo(destination[written..]);
        written += leftInteger.Length;
        leftFraction.CopyTo(destination[written..]);
        written += leftFraction.Length;
        destination.Slice(written, trailingZeros).Fill((byte)'0');
        written += trailingZeros;
        return true;
    }

    private readonly bool TryParseEnum(
        FusionEnumTypeDefinition enumType,
        JsonElement element,
        [NotNullWhen(true)] out IValueNode? value,
        [NotNullWhen(false)] out IError? error)
    {
        if (element.ValueKind is not JsonValueKind.String)
        {
            value = null;
            error = ErrorBuilder.New()
                .SetMessage("The value is not an enum value.")
                .SetExtension("variable", $"{BuildPath()}")
                .Build();
            return false;
        }

        var utf8Name = GetRawStringContent(element);

        if (enumType.Values.TryGetValue(utf8Name, out var enumValue))
        {
            value = enumValue.Literal;
            error = null;
            return true;
        }

        if (utf8Name.IndexOf((byte)'\\') != -1)
        {
            // the JSON string escapes characters of the name, so we look it up unescaped.
            if (enumType.Values.TryGetValue(element.GetString()!, out enumValue))
            {
                value = enumValue.Literal;
                error = null;
                return true;
            }
        }

        value = null;
        error = ErrorBuilder.New()
            .SetMessage(
                "The value `{0}` is not a valid value for the enum type `{1}`.",
                element.GetString(),
                enumType.Name)
            .SetExtension("variable", $"{BuildPath()}")
            .Build();
        return false;
    }

    private readonly IValueNode ParseLiteral(JsonElement element, int depth)
    {
        if (depth > MaxAllowedDepth)
        {
            throw new InvalidOperationException("Max allowed depth reached.");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return NullValueNode.Default;

            case JsonValueKind.True:
                return BooleanValueNode.True;

            case JsonValueKind.False:
                return BooleanValueNode.False;

            case JsonValueKind.String:
                return new StringValueNode(null, WriteStringValue(element), false);

            case JsonValueKind.Number:
                var span = JsonMarshal.GetRawUtf8Value(element);
                var segment = WriteValue(span);

                if (span.IndexOfAny((byte)'e', (byte)'E') > -1)
                {
                    return new FloatValueNode(segment, FloatFormat.Exponential);
                }

                if (span.IndexOf((byte)'.') > -1)
                {
                    return new FloatValueNode(segment, FloatFormat.FixedPoint);
                }

                return new IntValueNode(segment);

            case JsonValueKind.Array:
            {
                var buffer = ArrayPool<IValueNode>.Shared.Rent(64);
                var count = 0;

                try
                {
                    foreach (var item in element.EnumerateArray())
                    {
                        if (count == buffer.Length)
                        {
                            var temp = buffer;
                            var tempSpan = temp.AsSpan();
                            buffer = ArrayPool<IValueNode>.Shared.Rent(count * 2);
                            tempSpan.CopyTo(buffer);
                            tempSpan.Clear();
                            ArrayPool<IValueNode>.Shared.Return(temp);
                        }

                        buffer[count++] = ParseLiteral(item, depth + 1);
                    }

                    return new ListValueNode(buffer.AsSpan(0, count).ToArray());
                }
                finally
                {
                    buffer.AsSpan(0, count).Clear();
                    ArrayPool<IValueNode>.Shared.Return(buffer);
                }
            }

            case JsonValueKind.Object:
            {
                var buffer = ArrayPool<ObjectFieldNode>.Shared.Rent(64);
                var count = 0;

                try
                {
                    foreach (var item in element.EnumerateObject())
                    {
                        if (count == buffer.Length)
                        {
                            var temp = buffer;
                            var tempSpan = temp.AsSpan();
                            buffer = ArrayPool<ObjectFieldNode>.Shared.Rent(count * 2);
                            tempSpan.CopyTo(buffer);
                            tempSpan.Clear();
                            ArrayPool<ObjectFieldNode>.Shared.Return(temp);
                        }

                        buffer[count++] = new ObjectFieldNode(
                            item.Name,
                            ParseLiteral(item.Value, depth + 1));
                    }

                    return new ObjectValueNode(buffer.AsSpan(0, count).ToArray());
                }
                finally
                {
                    buffer.AsSpan(0, count).Clear();
                    ArrayPool<ObjectFieldNode>.Shared.Return(buffer);
                }
            }

            default:
                throw new InvalidOperationException($"Unexpected JSON value kind: {element.ValueKind}");
        }
    }

    private readonly ReadOnlyMemorySegment WriteValue(ReadOnlySpan<byte> value)
    {
        _memory ??= new Utf8MemoryBuilder();
        return _memory.Write(value);
    }

    private readonly ReadOnlyMemorySegment WriteStringValue(JsonElement element)
    {
        var content = GetRawStringContent(element);

        if (content.IndexOf((byte)'\\') == -1)
        {
            return WriteValue(content);
        }

        var reader = new Utf8JsonReader(JsonMarshal.GetRawUtf8Value(element));
        reader.Read();

        // the unescaped value is never longer than the escaped value.
        _memory ??= new Utf8MemoryBuilder();
        var start = _memory.NextIndex;
        var written = reader.CopyString(_memory.GetSpan(content.Length));
        _memory.Advance(written);
        return _memory.GetMemorySegment(start, written);
    }

    private static ReadOnlySpan<byte> GetRawStringContent(JsonElement element)
    {
        // the raw value of a JSON string includes the surrounding quotes.
        var raw = JsonMarshal.GetRawUtf8Value(element);
        return raw[1..^1];
    }

    private void PushPathSegment(string name)
        => PushPathSegment(new DeferredPathSegment(name));

    private void PushPathSegment(int index)
        => PushPathSegment(new DeferredPathSegment(index));

    private void PushPathSegment(DeferredPathSegment segment)
    {
        if (_pathSegmentCount == MaxPathSegments)
        {
            throw new InvalidOperationException("Max allowed depth reached.");
        }

        _pathSegments[_pathSegmentCount++] = segment;
    }

    private void PopPathSegment()
    {
        if (_pathSegmentCount == 0)
        {
            throw new InvalidOperationException("The deferred path is empty.");
        }

        _pathSegments[--_pathSegmentCount] = default;
    }

    private readonly Path BuildPath()
    {
        var path = Path.Root;

        for (var i = 0; i < _pathSegmentCount; i++)
        {
            var segment = _pathSegments[i];
            path = segment.Name is null
                ? path.Append(segment.Index)
                : path.Append(segment.Name);
        }

        return path;
    }

    private readonly Path BuildPath(string name)
        => BuildPath().Append(name);

    [InlineArray(MaxPathSegments)]
    private struct DeferredPathSegmentBuffer
    {
        private DeferredPathSegment _element0;
    }

    private readonly struct DeferredPathSegment
    {
        public DeferredPathSegment(string name)
        {
            Name = name;
            Index = -1;
        }

        public DeferredPathSegment(int index)
        {
            Name = null;
            Index = index;
        }

        public string? Name { get; }

        public int Index { get; }
    }
}
