using System.Linq.Expressions;
using System.Text;
using GreenDonut.Data.Cursors.Serializers;

namespace GreenDonut.Data.Cursors;

public sealed class CursorFormatterTests
{
    [Fact]
    public void Format_Single_Key()
    {
        // arrange
        var entity = new MyClass { Name = "test" };
        Expression<Func<MyClass, object>> selector = x => x.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("e310ZXN0", result);
        Assert.Equal("{}test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Single_Key_With_Colon()
    {
        // arrange
        var entity = new MyClass { Name = "test:test" };
        Expression<Func<MyClass, object>> selector = x => x.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("e310ZXN0XDp0ZXN0", result);
        Assert.Equal("{}test\\:test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Two_Keys()
    {
        // arrange
        var entity = new MyClass { Name = "test", Description = "description" };
        Expression<Func<MyClass, object?>> selector1 = x => x.Name;
        Expression<Func<MyClass, object?>> selector2 = x => x.Description;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(
            entity,
            [
                new CursorKey(selector1, serializer),
                new CursorKey(selector2, serializer)
            ]);

        // assert
        Assert.Equal("e310ZXN0OmRlc2NyaXB0aW9u", result);
        Assert.Equal("{}test:description", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Two_Keys_With_Colon()
    {
        // arrange
        var entity = new MyClass { Name = "test:345", Description = "description:123" };
        Expression<Func<MyClass, object?>> selector1 = x => x.Name;
        Expression<Func<MyClass, object?>> selector2 = x => x.Description;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(
            entity,
            [
                new CursorKey(selector1, serializer),
                new CursorKey(selector2, serializer)
            ]);

        // assert
        Assert.Equal("e310ZXN0XDozNDU6ZGVzY3JpcHRpb25cOjEyMw==", result);
        Assert.Equal(@"{}test\:345:description\:123", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_And_Parse_Two_Keys_With_Colon()
    {
        // arrange
        var entity = new MyClass { Name = "test:345", Description = "description:123" };
        Expression<Func<MyClass, object?>> selector1 = x => x.Name;
        Expression<Func<MyClass, object?>> selector2 = x => x.Description;
        var serializer = new StringCursorKeySerializer();

        // act
        var formatted = CursorFormatter.Format(
            entity,
            [
                new CursorKey(selector1, serializer),
                new CursorKey(selector2, serializer)
            ]);
        var parsed = CursorParser.Parse(
            formatted,
            [
                new CursorKey(selector1, serializer),
                new CursorKey(selector2, serializer)
            ]);

        // assert
        Assert.Null(parsed.Offset);
        Assert.Null(parsed.PageIndex);
        Assert.Null(parsed.TotalCount);
        Assert.Equal("test:345", parsed.Values[0]);
        Assert.Equal("description:123", parsed.Values[1]);
    }

    [Theory]
    [InlineData('a', 300)]
    [InlineData('é', 150)]
    public void Format_Should_WriteWholeKey_When_KeyExceedsInitialBuffer(char character, int length)
    {
        // arrange
        var name = new string(character, length);
        var entity = new MyClass { Name = name };
        Expression<Func<MyClass, object>> selector = x => x.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}" + name, Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Should_WriteBothKeys_When_SecondKeyExceedsExpandedBuffer()
    {
        // arrange
        var entity = new MyClass { Name = new string('a', 300), Description = new string('b', 1000) };
        Expression<Func<MyClass, object?>> selector1 = x => x.Name;
        Expression<Func<MyClass, object?>> selector2 = x => x.Description;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(
            entity,
            [
                new CursorKey(selector1, serializer),
                new CursorKey(selector2, serializer)
            ]);

        // assert
        Assert.Equal(
            "{}" + entity.Name + ":" + entity.Description,
            Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Should_EscapeColons_When_EscapedKeyExceedsInitialBuffer()
    {
        // arrange
        // the key fits in the 254 bytes left after "{}", its escaped form does not
        var entity = new MyClass { Name = "::" + new string('a', 251) };
        Expression<Func<MyClass, object>> selector = x => x.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal(
            @"{}\:\:" + new string('a', 251),
            Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_And_Parse_Should_RoundTrip_When_KeysExceedInitialBuffer()
    {
        // arrange
        var entity = new MyClass
        {
            Name = string.Concat(Enumerable.Repeat("é:", 100)),
            Description = new string('b', 300)
        };
        Expression<Func<MyClass, object?>> selector1 = x => x.Name;
        Expression<Func<MyClass, object?>> selector2 = x => x.Description;
        var serializer = new StringCursorKeySerializer();
        CursorKey[] keys = [new CursorKey(selector1, serializer), new CursorKey(selector2, serializer)];

        // act
        var formatted = CursorFormatter.Format(entity, keys);
        var parsed = CursorParser.Parse(formatted, keys);

        // assert
        Assert.Equal(entity.Name, parsed.Values[0]);
        Assert.Equal(entity.Description, parsed.Values[1]);
    }

    [Fact]
    public void Format_Nested_Key_With_Null_Intermediate_Yields_Null_Value()
    {
        // arrange
        var entity = new Parent { Child = null };
        Expression<Func<Parent, object?>> selector = x => x.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}\\null", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_With_NonNull_Intermediate()
    {
        // arrange
        var entity = new Parent { Child = new Child { Name = "test" } };
        Expression<Func<Parent, object?>> selector = x => x.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_Reads_Intermediate_Once()
    {
        // arrange
        var entity = new CountingParent { Child = new Child { Name = "test" } };
        Expression<Func<CountingParent, object?>> selector = x => x.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
        Assert.Equal(1, entity.ChildReads);
    }

    [Fact]
    public void Format_Deeply_Nested_Key_With_Null_Inner_Intermediate_Yields_Null_Value()
    {
        // arrange
        var entity = new GrandParent { Parent = new Parent { Child = null } };
        Expression<Func<GrandParent, object?>> selector = x => x.Parent!.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}\\null", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Deeply_Nested_Key_With_NonNull_Intermediates()
    {
        // arrange
        var entity = new GrandParent { Parent = new Parent { Child = new Child { Name = "test" } } };
        Expression<Func<GrandParent, object?>> selector = x => x.Parent!.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_Null_Check_Ignores_Overloaded_Equality()
    {
        // arrange
        // The null-safety must rely on a reference null check, not a user-defined
        // operator ==, so a null intermediate short-circuits no matter how the
        // type defines equality.
        var entity = new EqualityOverrideParent { Child = null };
        Expression<Func<EqualityOverrideParent, object?>> selector = x => x.Child!.Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}\\null", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_With_Null_Nullable_Value_Type_Intermediate_Yields_Null_Value()
    {
        // arrange
        var entity = new NullableStructParent { Moment = null };
        Expression<Func<NullableStructParent, object?>> selector = x => x.Moment!.Value.Hour;
        var serializer = new IntCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}\\null", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_With_Cast_Intermediate_Extracts_Value()
    {
        // arrange
        // A cast on the access path must be preserved so the leaf member binds
        // against the cast type, not the declared (base) type.
        var entity = new CastParent { Child = new SpecialChild { Name = "test" } };
        Expression<Func<CastParent, object?>> selector = x => ((SpecialChild)x.Child!).Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}test", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Fact]
    public void Format_Nested_Key_With_Cast_Intermediate_And_Null_Yields_Null_Value()
    {
        // arrange
        var entity = new CastParent { Child = null };
        Expression<Func<CastParent, object?>> selector = x => ((SpecialChild)x.Child!).Name;
        var serializer = new StringCursorKeySerializer();

        // act
        var result = CursorFormatter.Format(entity, [new CursorKey(selector, serializer)]);

        // assert
        Assert.Equal("{}\\null", Encoding.UTF8.GetString(Convert.FromBase64String(result)));
    }

    [Theory]
    [MemberData(nameof(SpecialStringsInEveryShape))]
    public void Format_And_Parse_Should_RoundTripKeys_When_StringContainsSpecialBytes(string? title, KeyShape shape)
    {
        // arrange
        var row = Row.Create(title);
        var keys = Row.CreateKeys(shape);

        // act
        var parsed = CursorParser.Parse(CursorFormatter.Format(row, keys), keys);

        // assert
        Assert.Equal(row.ExpectedValues(shape), parsed.Values.ToArray());
    }

    [Theory]
    [InlineData(KeyShape.Title)]
    [InlineData(KeyShape.TitleId)]
    [InlineData(KeyShape.BucketTitle)]
    public void Format_Should_ReturnDistinctCursors_When_StringsDiffer(KeyShape shape)
    {
        // arrange
        var keys = Row.CreateKeys(shape);
        var strings = SpecialStrings.Select(x => (string?)x[0]).ToArray();

        // act
        var cursors = strings.Select(x => CursorFormatter.Format(Row.Create(x), keys)).ToArray();

        // assert
        Assert.Equal(strings.Length, cursors.Distinct().Count());
    }

    [Theory]
    [InlineData(@"a\", @"{v1}a\\")]
    [InlineData(@"\null", @"{v1}\\null")]
    [InlineData(@"\\null", @"{v1}\\\\null")]
    [InlineData(@"a\:b", @"{v1}a\\\:b")]
    [InlineData("a:b", @"{}a\:b")]
    [InlineData("null", "{}null")]
    public void Format_Should_WriteVersionMarkerOnlyWhenKeyContainsBackslash(string title, string expected)
    {
        // arrange
        var row = Row.Create(title);

        // act
        var cursor = CursorFormatter.Format(row, Row.CreateKeys(KeyShape.Title));

        // assert
        Assert.Equal(expected, Encoding.UTF8.GetString(Convert.FromBase64String(cursor)));
    }

    [Fact]
    public void Format_And_Parse_Should_KeepPageInfo_When_CursorIsVersioned()
    {
        // arrange
        var row = Row.Create(@"a\");
        var keys = Row.CreateKeys(KeyShape.TitleId);

        // act
        var cursor = CursorFormatter.Format(row, keys, new CursorPageInfo(-1, 2, 7));
        var parsed = CursorParser.Parse(cursor, keys);

        // assert
        Assert.Equal("{v1|-1|2|7}", ReadPageInfo(cursor));
        Assert.Equal([@"a\", Row.TestId], parsed.Values.ToArray());
        Assert.Equal((-1, 2, 7), (parsed.Offset, parsed.PageIndex, parsed.TotalCount));

        static string ReadPageInfo(string cursor)
        {
            var payload = Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            return payload[..(payload.IndexOf('}') + 1)];
        }
    }

    [Theory]
    [InlineData(253)]
    [InlineData(254)]
    [InlineData(255)]
    [InlineData(500)]
    public void Format_And_Parse_Should_RoundTrip_When_PlainKeyFillsInitialBuffer(int length)
    {
        // arrange
        // the buffer is 256 bytes and the page information takes two of them
        var row = Row.Create(new string('a', length));
        var keys = Row.CreateKeys(KeyShape.TitleId);

        // act
        var parsed = CursorParser.Parse(CursorFormatter.Format(row, keys), keys);

        // assert
        Assert.Equal([row.Title, Row.TestId], parsed.Values.ToArray());
    }

    [Theory]
    [InlineData(':', -1)]
    [InlineData(':', 0)]
    [InlineData(':', 1)]
    [InlineData('\\', -1)]
    [InlineData('\\', 0)]
    [InlineData('\\', 1)]
    public void Format_And_Parse_Should_RoundTrip_When_EscapedKeyReachesInitialBufferLimit(char escaped, int offset)
    {
        // arrange
        // 100 escaped bytes take 200 bytes, the plain bytes bring the key to 253, 254 or 255 bytes
        var title = new string('a', 54 + offset) + new string(escaped, 100);
        var row = Row.Create(title);
        var keys = Row.CreateKeys(KeyShape.TitleId);

        // act
        var parsed = CursorParser.Parse(CursorFormatter.Format(row, keys), keys);

        // assert
        Assert.Equal([title, Row.TestId], parsed.Values.ToArray());
    }

    [Theory]
    [InlineData(500, 'a', 'a')]
    [InlineData(500, '界', 'a')]
    [InlineData(500, '界', '界')]
    [InlineData(500, '\\', '界')]
    [InlineData(500, ':', '\\')]
    public void Format_And_Parse_Should_RoundTrip_When_SeveralKeysAreLarge(int length, char first, char second)
    {
        // arrange
        var row = new Row { Title = new string(first, length), Title2 = new string(second, length) };
        var keys = Row.CreateKeys(KeyShape.TitleTitle2);

        // act
        var parsed = CursorParser.Parse(CursorFormatter.Format(row, keys), keys);

        // assert
        Assert.Equal([row.Title, row.Title2], parsed.Values.ToArray());
    }

    [Theory]
    [MemberData(nameof(ReleasedCursors))]
    public void Parse_Should_ReadCursorOfEarlierVersion_When_KeyValuesAreUnambiguous(
        string cursor,
        KeyShape shape,
        object?[] expected,
        bool relative)
    {
        // arrange
        var keys = Row.CreateKeys(shape);

        // act
        var parsed = CursorParser.Parse(cursor, keys);

        // assert
        Assert.Equal(expected, parsed.Values.ToArray());
        Assert.Equal(relative ? [1, 2, 7] : [null, null, null], [parsed.Offset, parsed.PageIndex, parsed.TotalCount]);
    }

    [Theory]
    [MemberData(nameof(ReleasedCursorsWithoutBackslash))]
    public void Format_Should_ReproduceCursorOfEarlierVersion_When_NoKeyContainsBackslash(
        string cursor,
        KeyShape shape,
        object?[] expected,
        bool relative)
    {
        // arrange
        var keys = Row.CreateKeys(shape);
        var row = Row.FromValues(shape, expected);
        var pageInfo = relative ? new CursorPageInfo(1, 2, 7) : default;

        // act
        var formatted = CursorFormatter.Format(row, keys, pageInfo);

        // assert
        Assert.Equal(cursor, formatted);
    }

    [Theory]
    [InlineData("e31cXG51bGw=", KeyShape.Title)]
    [InlineData("e31hXDpiXDpj", KeyShape.TitleTitle2)]
    public void Parse_Should_Throw_When_CursorOfEarlierVersionIsAmbiguous(string cursor, KeyShape shape)
    {
        // arrange
        var keys = Row.CreateKeys(shape);

        // act
        var exception = Assert.Throws<ArgumentException>(() => CursorParser.Parse(cursor, keys));

        // assert
        Assert.Equal(
            "The cursor was issued by an earlier version and does not identify its key values. "
            + "(Parameter 'cursor')",
            exception.Message);
    }

    [Theory]
    [MemberData(nameof(MalformedCursors))]
    public void Parse_Should_ThrowArgumentException_When_CursorIsMalformed(
        string cursor,
        KeyShape shape,
        string message)
    {
        // arrange
        var keys = Row.CreateKeys(shape);

        // act
        var exception = Assert.Throws<ArgumentException>(() => CursorParser.Parse(cursor, keys));

        // assert
        Assert.Equal(message + " (Parameter 'cursor')", exception.Message);
    }

    [Theory]
    [InlineData(@"{v1}a\")]
    [InlineData(@"{v1}a\b")]
    [InlineData(@"{v1}a\:b\")]
    [InlineData(@"{v1}a:b\")]
    public void Parse_Should_ThrowFormatException_When_EscapeSequenceIsInvalid(string payload)
    {
        // arrange
        var keys = Row.CreateKeys(KeyShape.TitleTitle2);

        // act
        var exception = Assert.Throws<FormatException>(() => CursorParser.Parse(Encode(payload), keys));

        // assert
        Assert.Equal("The cursor value contains an invalid escape sequence.", exception.Message);
    }

    [Theory]
    [InlineData("{v1", "The cursor page info could not be parsed.")]
    [InlineData("{v1|1|2}a:b", "The cursor page info could not be parsed.")]
    [InlineData("{v1x}a:b", "The cursor page info could not be parsed.")]
    [InlineData("{v2}a:b", "The cursor version is not supported.")]
    [InlineData("{1|2", "The cursor page info could not be parsed.")]
    public void Parse_Should_ThrowInvalidOperationException_When_PageInfoIsIncomplete(string payload, string message)
    {
        // arrange
        var keys = Row.CreateKeys(KeyShape.TitleTitle2);

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => CursorParser.Parse(Encode(payload), keys));

        // assert
        Assert.Equal(message, exception.Message);
    }

    // The cursors in this list were written by GreenDonut.Data 16.8.1.
    private static readonly (string Cursor, KeyShape Shape, object?[] Expected, bool Relative)[] s_releasedCursors =
    [
        ("e310ZXN0", KeyShape.Title, ["test"], false),
        ("e30=", KeyShape.Title, [""], false),
        ("e31cbnVsbA==", KeyShape.Title, [null], false),
        ("e31udWxs", KeyShape.Title, ["null"], false),
        ("e31hXDpi", KeyShape.Title, ["a:b"], false),
        ("e31hXDo=", KeyShape.Title, ["a:"], false),
        ("e31cOmE=", KeyShape.Title, [":a"], false),
        ("e31cOlw6", KeyShape.Title, ["::"], false),
        ("e31hXGI=", KeyShape.Title, [@"a\b"], false),
        ("e31hXFxi", KeyShape.Title, [@"a\\b"], false),
        ("e31DXDpcdGVtcFx4", KeyShape.Title, [@"C:\temp\x"], false),
        ("e31hXA==", KeyShape.Title, [@"a\"], false),
        ("e31DXDpcdGVtcFw=", KeyShape.Title, [@"C:\temp\"], false),
        ("e31hXFw6", KeyShape.Title, [@"a\:"], false),
        ("e31hXFxcOmI=", KeyShape.Title, [@"a\\:b"], false),
        ("e31cXFxudWxs", KeyShape.Title, [@"\\\null"], false),
        (
            "e30wOnhcOnk6MTExMTExMTEtMjIyMi0zMzMzLTQ0NDQtNTU1NTU1NTU1NTU1",
            KeyShape.BucketTitleId,
            [0, "x:y", Row.TestId],
            false),
        (
            "e31cbnVsbDphYmM6MTExMTExMTEtMjIyMi0zMzMzLTQ0NDQtNTU1NTU1NTU1NTU1",
            KeyShape.BucketTitleId,
            [null, "abc", Row.TestId],
            false),
        (
            "e30xOlxudWxsOjExMTExMTExLTIyMjItMzMzMy00NDQ0LTU1NTU1NTU1NTU1NQ==",
            KeyShape.BucketTitleId,
            [1, null, Row.TestId],
            false),
        (
            "e30xOjoxMTExMTExMS0yMjIyLTMzMzMtNDQ0NC01NTU1NTU1NTU1NTU=",
            KeyShape.BucketTitleId,
            [1, "", Row.TestId],
            false),
        ("e31hOg==", KeyShape.TitleTitle2, ["a", ""], false),
        ("e31hXDpiOmNcOmQ=", KeyShape.TitleTitle2, ["a:b", "c:d"], false),
        (
            "e30yMDI2MDEwMjAzMDQwNTAwMDAwMDAjMToxMTExMTExMS0yMjIyLTMzMzMtNDQ0NC01NTU1NTU1NTU1NTU=",
            KeyShape.CreatedId,
            [Row.TestCreated, Row.TestId],
            false),
        (
            "ezF8Mnw3fWFcOmI6MTExMTExMTEtMjIyMi0zMzMzLTQ0NDQtNTU1NTU1NTU1NTU1",
            KeyShape.TitleId,
            ["a:b", Row.TestId],
            true),
        (
            "ezF8Mnw3fTIwMjYwMTAyMDMwNDA1MDAwMDAwMCMxOjExMTExMTExLTIyMjItMzMzMy00NDQ0LTU1NTU1NTU1NTU1NQ==",
            KeyShape.CreatedId,
            [Row.TestCreated, Row.TestId],
            true),
        (
            "e31BdGxhcyByZXZpZXdcOjExMTExMTExLTIyMjItMzMzMy00NDQ0LTU1NTU1NTU1NTU1NQ==",
            KeyShape.TitleId,
            [@"Atlas review\", Row.TestId],
            false),
        (
            "e30zOkF0bGFzIHJldmlld1w6MTExMTExMTEtMjIyMi0zMzMzLTQ0NDQtNTU1NTU1NTU1NTU1",
            KeyShape.BucketTitleId,
            [3, @"Atlas review\", Row.TestId],
            false)
    ];

    public static IEnumerable<object?[]> SpecialStrings
        =>
        [
            [null],
            [""],
            ["null"],
            [@"\null"],
            [@"\\null"],
            [@"\\\null"],
            [":"],
            ["a:b"],
            ["a:"],
            [":a"],
            ["::"],
            [@"a\"],
            [@"a\\"],
            [@"a\:"],
            [@"a\\:b"],
            [@"\"],
            [@"\\"],
            [@"\:\:"],
            [@":\:\"],
            [@"C:\temp\"],
            ["a:b:c:d"],
            [@"\:a\\:\:b\"]
        ];

    public static TheoryData<string?, KeyShape> SpecialStringsInEveryShape()
    {
        var data = new TheoryData<string?, KeyShape>();

        foreach (var shape in Enum.GetValues<KeyShape>())
        {
            foreach (var value in SpecialStrings)
            {
                data.Add((string?)value[0], shape);
            }
        }

        return data;
    }

    public static TheoryData<string, KeyShape, object?[], bool> ReleasedCursors()
        => ToTheoryData(s_releasedCursors);

    public static TheoryData<string, KeyShape, object?[], bool> ReleasedCursorsWithoutBackslash()
        => ToTheoryData(s_releasedCursors.Where(x => !x.Expected.Any(v => v is string s && s.Contains('\\'))));

    private static TheoryData<string, KeyShape, object?[], bool> ToTheoryData(
        IEnumerable<(string Cursor, KeyShape Shape, object?[] Expected, bool Relative)> cursors)
    {
        var data = new TheoryData<string, KeyShape, object?[], bool>();

        foreach (var (cursor, shape, expected, relative) in cursors)
        {
            data.Add(cursor, shape, expected, relative);
        }

        return data;
    }

    public static TheoryData<string, KeyShape, string> MalformedCursors()
        => new()
        {
            { "!!!", KeyShape.Title, "The cursor is not a valid Base64 string." },
            { "e30", KeyShape.Title, "The cursor is not a valid Base64 string." },
            { Encode("{v1}a"), KeyShape.TitleId, "The number of keys must match the number of values." },
            { Encode("{v1}"), KeyShape.TitleId, "The number of keys must match the number of values." },
            { Encode("{v1}a:b:c"), KeyShape.TitleTitle2, "The number of keys must match the number of values." },
            { Encode("{}a"), KeyShape.TitleId, "The number of keys must match the number of values." },
            { Encode("{}"), KeyShape.TitleId, "The number of keys must match the number of values." },
            { Encode("{}a:b:c"), KeyShape.TitleId, "The number of keys must match the number of values." },
            { Encode("{}a:b:c"), KeyShape.TitleTitle2, "The number of keys must match the number of values." }
        };

    private static string Encode(string payload)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(payload));

    public enum KeyShape
    {
        Title,
        TitleId,
        BucketTitleId,
        BucketTitle,
        IdTitle,
        TitleTitle2,
        CreatedId
    }

    public class Row
    {
        public static readonly Guid TestId = new("11111111-2222-3333-4444-555555555555");
        public static readonly DateTime TestCreated = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        public int? Bucket { get; set; }

        public string? Title { get; set; }

        public string? Title2 { get; set; }

        public Guid Id { get; set; }

        public DateTime Created { get; set; }

        public static Row Create(string? title)
            => new() { Bucket = 7, Title = title, Title2 = "other", Id = TestId };

        public object?[] ExpectedValues(KeyShape shape)
            => shape switch
            {
                KeyShape.Title => [Title],
                KeyShape.TitleId => [Title, Id],
                KeyShape.BucketTitleId => [Bucket, Title, Id],
                KeyShape.BucketTitle => [Bucket, Title],
                KeyShape.IdTitle => [Id, Title],
                KeyShape.TitleTitle2 => [Title, Title2],
                _ => [Created, Id]
            };

        public static Row FromValues(KeyShape shape, object?[] values)
            => shape switch
            {
                KeyShape.Title => new Row { Title = (string?)values[0] },
                KeyShape.TitleId => new Row { Title = (string?)values[0], Id = (Guid)values[1]! },
                KeyShape.BucketTitleId => new Row
                {
                    Bucket = (int?)values[0],
                    Title = (string?)values[1],
                    Id = (Guid)values[2]!
                },
                KeyShape.BucketTitle => new Row { Bucket = (int?)values[0], Title = (string?)values[1] },
                KeyShape.IdTitle => new Row { Id = (Guid)values[0]!, Title = (string?)values[1] },
                KeyShape.TitleTitle2 => new Row { Title = (string?)values[0], Title2 = (string?)values[1] },
                _ => new Row { Created = (DateTime)values[0]!, Id = (Guid)values[1]! }
            };

        public static CursorKey[] CreateKeys(KeyShape shape)
        {
            Expression<Func<Row, object?>> bucket = x => x.Bucket;
            Expression<Func<Row, object?>> title = x => x.Title;
            Expression<Func<Row, object?>> title2 = x => x.Title2;
            Expression<Func<Row, object?>> id = x => x.Id;
            Expression<Func<Row, object?>> created = x => x.Created;

            var bucketKey = new CursorKey(bucket, new IntCursorKeySerializer());
            var titleKey = new CursorKey(title, new StringCursorKeySerializer());
            var title2Key = new CursorKey(title2, new StringCursorKeySerializer());
            var idKey = new CursorKey(id, new GuidCursorKeySerializer());
            var createdKey = new CursorKey(created, new DateTimeCursorKeySerializer());

            return shape switch
            {
                KeyShape.Title => [titleKey],
                KeyShape.TitleId => [titleKey, idKey],
                KeyShape.BucketTitleId => [bucketKey, titleKey, idKey],
                KeyShape.BucketTitle => [bucketKey, titleKey],
                KeyShape.IdTitle => [idKey, titleKey],
                KeyShape.TitleTitle2 => [titleKey, title2Key],
                _ => [createdKey, idKey]
            };
        }
    }

    public class MyClass
    {
        public string Name { get; set; } = null!;

        public string? Description { get; set; }
    }

    public class GrandParent
    {
        public Parent? Parent { get; set; }
    }

    public class Parent
    {
        public Child? Child { get; set; }
    }

    public class CountingParent
    {
        public int ChildReads { get; private set; }

        public Child? Child
        {
            get
            {
                ChildReads++;
                return field;
            }
            set;
        }
    }

    public class Child
    {
        public string? Name { get; set; }
    }

    public class EqualityOverrideParent
    {
        public EqualityOverrideChild? Child { get; set; }
    }

    public class EqualityOverrideChild
    {
        public string? Name { get; set; }

        // Reports inequality even for two null references, so a guard relying on
        // this operator would fail to detect a null intermediate.
        public static bool operator ==(EqualityOverrideChild? left, EqualityOverrideChild? right) => false;

        public static bool operator !=(EqualityOverrideChild? left, EqualityOverrideChild? right) => true;

        public override bool Equals(object? obj) => false;

        public override int GetHashCode() => 0;
    }

    public class NullableStructParent
    {
        public DateTime? Moment { get; set; }
    }

    public class CastParent
    {
        public ChildBase? Child { get; set; }
    }

    public class ChildBase;

    public class SpecialChild : ChildBase
    {
        public string? Name { get; set; }
    }
}
