using System.Text;
using System.Text.Json;
using HotChocolate.Buffers;

namespace HotChocolate.Fusion.Text.Json;

public sealed partial class SourceResultDocumentTokenizerTests
{
    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_ExpectedFieldsAreInOrder()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        const string json =
            """{"data":{"user":{"id":1,"name":"Ada","reviews":["""
            + """{"body":"x","stars":5},{"body":"y","stars":4.5}]}}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=27 complex
              PropertyName @1 "data"
              StartObject @8 properties=1 rows=24 complex
                PropertyName @9 "user"
                StartObject @16 properties=3 rows=21 complex
                  PropertyName @17 "id"
                  Number @22 1
                  PropertyName @24 "name"
                  String @31 "Ada"
                  PropertyName @37 "reviews"
                  StartArray @47 items=2 rows=14 complex
                    StartObject @48 properties=2 rows=6
                      PropertyName @49 "body"
                      String @56 "x"
                      PropertyName @60 "stars"
                      Number @68 5
                    EndObject @69
                    StartObject @71 properties=2 rows=6
                      PropertyName @72 "body"
                      String @79 "y"
                      PropertyName @83 "stars"
                      Number @91 4.5
                    EndObject @94
                  EndArray @95
                EndObject @96
              EndObject @97
            EndObject @98
            """);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_ValuesAreLiteralsOrEmptyContainers()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: true);
        const string json =
            """{"data":{"a":{"id":true,"name":"","reviews":[]},"b":"""
            + """{"id":false,"name":"b","reviews":[{}]},"c":"""
            + """{"id":null,"name":"c","reviews":[[],[{"body":"x","stars":0}]]}}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user user - user review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=47 complex
              PropertyName @1 "data"
              StartObject @8 properties=3 rows=44 complex
                PropertyName @9 "a"
                StartObject @13 properties=3 rows=9 complex
                  PropertyName @14 "id"
                  True @19 true
                  PropertyName @24 "name"
                  String @31 ""
                  PropertyName @34 "reviews"
                  StartArray @44 items=0 rows=2
                  EndArray @45
                EndObject @46
                PropertyName @48 "b"
                StartObject @52 properties=3 rows=11 complex
                  PropertyName @53 "id"
                  False @58 false
                  PropertyName @64 "name"
                  String @71 "b"
                  PropertyName @75 "reviews"
                  StartArray @85 items=1 rows=4 complex
                    StartObject @86 properties=0 rows=2
                    EndObject @87
                  EndArray @88
                EndObject @89
                PropertyName @91 "c"
                StartObject @95 properties=3 rows=19 complex
                  PropertyName @96 "id"
                  Null @101 null
                  PropertyName @106 "name"
                  String @113 "c"
                  PropertyName @117 "reviews"
                  StartArray @127 items=2 rows=12 complex
                    StartArray @128 items=0 rows=2
                    EndArray @129
                    StartArray @131 items=1 rows=8 complex
                      StartObject @132 properties=2 rows=6
                        PropertyName @133 "body"
                        String @140 "x"
                        PropertyName @144 "stars"
                        Number @152 0
                      EndObject @153
                    EndArray @154
                  EndArray @155
                EndObject @156
              EndObject @157
            EndObject @158
            """);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_NumbersHaveExponentsOrTrailingWhiteSpace()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        const string json =
            """{"data":{"user":{"id":1e3,"name":"a","reviews":[{"body":"x","stars":-1.5E-2},"""
            + """{"body":"y","stars":7 },{"body":"z","stars":-0.25}]}}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review review review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=33 complex
              PropertyName @1 "data"
              StartObject @8 properties=1 rows=30 complex
                PropertyName @9 "user"
                StartObject @16 properties=3 rows=27 complex
                  PropertyName @17 "id"
                  Number @22 1e3
                  PropertyName @26 "name"
                  String @33 "a"
                  PropertyName @37 "reviews"
                  StartArray @47 items=3 rows=20 complex
                    StartObject @48 properties=2 rows=6
                      PropertyName @49 "body"
                      String @56 "x"
                      PropertyName @60 "stars"
                      Number @68 -1.5E-2
                    EndObject @75
                    StartObject @77 properties=2 rows=6
                      PropertyName @78 "body"
                      String @85 "y"
                      PropertyName @89 "stars"
                      Number @97 7
                    EndObject @99
                    StartObject @101 properties=2 rows=6
                      PropertyName @102 "body"
                      String @109 "z"
                      PropertyName @113 "stars"
                      Number @121 -0.25
                    EndObject @126
                  EndArray @127
                EndObject @128
              EndObject @129
            EndObject @130
            """);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_StringsAreLongOrHaveEscapeSequences()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var json =
            "{\"data\":{\"user\":{\"id\":\"0123456789abcdef0123\",\"name\":\""
            + new string('n', 100) + "\",\"reviews\":[{\"body\":\"a\\nb\",\"stars\":1},{\"body\":\""
            + new string('y', 70) + "\\\"q\\\"\",\"stars\":2},{\"body\":\"é日本\",\"stars\":3}]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review review review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=33 complex
              PropertyName @1 "data"
              StartObject @8 properties=1 rows=30 complex
                PropertyName @9 "user"
                StartObject @16 properties=3 rows=27 complex
                  PropertyName @17 "id"
                  String @22 "0123456789abcdef0123"
                  PropertyName @45 "name"
                  String @52 "nnnnnnnnnnnnnnn... (102 bytes)
                  PropertyName @155 "reviews"
                  StartArray @165 items=3 rows=20 complex
                    StartObject @166 properties=2 rows=6
                      PropertyName @167 "body"
                      String @174 "a\nb" escaped
                      PropertyName @181 "stars"
                      Number @189 1
                    EndObject @190
                    StartObject @192 properties=2 rows=6
                      PropertyName @193 "body"
                      String @200 "yyyyyyyyyyyyyyy... (77 bytes) escaped
                      PropertyName @278 "stars"
                      Number @286 2
                    EndObject @287
                    StartObject @289 properties=2 rows=6
                      PropertyName @290 "body"
                      String @297 "é日本"
                      PropertyName @308 "stars"
                      Number @316 3
                    EndObject @317
                  EndArray @318
                EndObject @319
              EndObject @320
            EndObject @321
            """);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_WhiteSpaceSurroundsNamesAndValues()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        const string json =
            "{\"data\": {\"user\":\t{ \"id\": 1 , \"name\": \"a\" ,\n\"reviews\": "
            + "[ {\"body\": \"x\" , \"stars\": 5 } , { } ] } } }";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review -", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=23 complex
              PropertyName @1 "data"
              StartObject @9 properties=1 rows=20 complex
                PropertyName @10 "user"
                StartObject @18 properties=3 rows=17 complex
                  PropertyName @20 "id"
                  Number @26 1
                  PropertyName @30 "name"
                  String @38 "a"
                  PropertyName @44 "reviews"
                  StartArray @55 items=2 rows=10 complex
                    StartObject @57 properties=2 rows=6
                      PropertyName @58 "body"
                      String @66 "x"
                      PropertyName @72 "stars"
                      Number @81 5
                    EndObject @83
                    StartObject @87 properties=0 rows=2
                    EndObject @89
                  EndArray @91
                EndObject @93
              EndObject @95
            EndObject @97
            """);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_NumbersAreLongerThanAChunk()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var json =
            "{\"data\":{\"user\":{\"id\":1." + new string('5', 5000) + "e-2,\"name\":\"a\","
            + "\"reviews\":[{\"body\":\"x\",\"stars\":" + new string('7', 3000) + "}]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=21 complex
              PropertyName @1 "data"
              StartObject @8 properties=1 rows=18 complex
                PropertyName @9 "user"
                StartObject @16 properties=3 rows=15 complex
                  PropertyName @17 "id"
                  Number @22 1.55555555555555... (5005 bytes)
                  PropertyName @5028 "name"
                  String @5035 "a"
                  PropertyName @5039 "reviews"
                  StartArray @5049 items=1 rows=8 complex
                    StartObject @5050 properties=2 rows=6
                      PropertyName @5051 "body"
                      String @5058 "x"
                      PropertyName @5062 "stars"
                      Number @5070 7777777777777777... (3000 bytes)
                    EndObject @8070
                  EndArray @8071
                EndObject @8072
              EndObject @8073
            EndObject @8074
            """);
    }

    [Theory]
    // a number of 31 bytes is the longest that is read with the expected fields
    [InlineData(1)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(64)]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_ANumberHasThisLength(int length)
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var json =
            "{\"data\":{\"user\":{\"id\":" + new string('7', length)
            + ",\"name\":\"a\",\"reviews\":[]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("0.5")]
    [InlineData("-0.0")]
    [InlineData("1E5")]
    [InlineData("1e+5")]
    [InlineData("1E-5")]
    [InlineData("0e0")]
    [InlineData("0.5e-0")]
    [InlineData("-123.456e-7")]
    [InlineData("1e999")]
    [InlineData("12 ")]
    [InlineData("1e3\n")]
    [InlineData("-1.5E+3\t\r")]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_ANumberHasThisForm(string number)
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var json = "{\"data\":{\"user\":{\"id\":" + number + ",\"name\":\"a\",\"reviews\":[]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Theory]
    // a run of white space ends in front of, at and behind the end of a block of 16 bytes
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    [InlineData(48)]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_WhiteSpaceRunsHaveThisLength(int length)
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var whiteSpace = string.Concat(
            Enumerable.Range(0, length).Select(i => " \t\r\n"[i % 4]));
        const string template =
            """{"data":{"user":{_"id":_1_,_"name":_"a"_,"reviews":[_"""
            + """{"body":"x","stars":5_}_,_{_}_]_}}}""";
        var json = template.Replace("_", whiteSpace);

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user review -", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndNotIdentifyAnObject_When_ItHasUnexpectedProperties()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        const string json =
            """{"data":{"user":{"id":1,"extra":{"id":2},"name":"a","reviews":["""
            + """{"stars":5,"body":"x"},{"body":"y","stars":4}]}}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - - - - review", shapeIds);
        rows.MatchInlineSnapshot(
            """
            StartObject @0 properties=1 rows=32 complex
              PropertyName @1 "data"
              StartObject @8 properties=1 rows=29 complex
                PropertyName @9 "user"
                StartObject @16 properties=4 rows=26 complex
                  PropertyName @17 "id"
                  Number @22 1
                  PropertyName @24 "extra"
                  StartObject @32 properties=1 rows=4
                    PropertyName @33 "id"
                    Number @38 2
                  EndObject @39
                  PropertyName @41 "name"
                  String @48 "a"
                  PropertyName @52 "reviews"
                  StartArray @62 items=2 rows=14 complex
                    StartObject @63 properties=2 rows=6
                      PropertyName @64 "stars"
                      Number @72 5
                      PropertyName @74 "body"
                      String @81 "x"
                    EndObject @84
                    StartObject @86 properties=2 rows=6
                      PropertyName @87 "body"
                      String @94 "y"
                      PropertyName @98 "stars"
                      Number @106 4
                    EndObject @107
                  EndArray @108
                EndObject @109
              EndObject @110
            EndObject @111
            """);
    }

    [Theory]
    // a name with its quotes and its colon has 16, 17, 32, 33, 48 and 49 bytes
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(46)]
    public void ParseFilled_Should_IdentifyAnObject_When_AnExpectedNameHasThisLength(int length)
    {
        // arrange
        var name = CreateName(length);
        var shape = CreateUserShapeWithName(name);
        var json = "{\"data\":{\"user\":{\"id\":1,\"" + name + "\":\"a\",\"reviews\":[]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - user", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Theory]
    // the first and the last letter of a name that has 4, 16, 32, 33, 48 or 49 bytes with its
    // quotes and its colon, and the letters around its 16th and its 32nd byte
    [InlineData(1, 0)]
    [InlineData(13, 0)]
    [InlineData(13, 12)]
    [InlineData(29, 0)]
    [InlineData(29, 14)]
    [InlineData(29, 15)]
    [InlineData(29, 28)]
    [InlineData(30, 0)]
    [InlineData(30, 14)]
    [InlineData(30, 15)]
    [InlineData(30, 29)]
    [InlineData(45, 0)]
    [InlineData(45, 14)]
    [InlineData(45, 15)]
    [InlineData(45, 30)]
    [InlineData(45, 31)]
    [InlineData(45, 44)]
    [InlineData(46, 0)]
    [InlineData(46, 31)]
    [InlineData(46, 45)]
    public void ParseFilled_Should_NotIdentifyAnObject_When_ANameDiffersFromTheExpectedNameInOneLetter(
        int length,
        int letter)
    {
        // arrange
        var name = CreateName(length);
        var shape = CreateUserShapeWithName(name);
        var otherName = name[..letter] + "_" + name[(letter + 1)..];
        var json = "{\"data\":{\"user\":{\"id\":1,\"" + otherName + "\":\"a\",\"reviews\":[]}}}";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - -", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Fact]
    public void ParseFilled_Should_IdentifyTheValuesOfAliasedFields_When_TheyAreNotInTheExpectedOrder()
    {
        // arrange
        var builder = new SourceResultShape.Builder();
        var user = AddUser(builder, "name");
        var data = builder.AddObjectOfAliasedFields(["first", "second"], [user, ReviewNode]);
        var shape = builder.Build(builder.AddObject(["data"], [data], identify: false));
        const string json =
            """{"data":{"_0_second":{"body":"x","stars":5},"_1_first":"""
            + """{"id":2,"name":"b","reviews":[]}}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - review user", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_TheFieldsOfTheParentAreReordered()
    {
        // arrange
        // The first expected field of the data object is its last property.
        var builder = new SourceResultShape.Builder();
        var user = AddUser(builder, "name");
        var data = builder.AddObject(
            ["id", "review", "reviews", "user"],
            [SourceResultShape.NoNode, ReviewNode, ReviewNode, user],
            identify: true);
        var shape = builder.Build(builder.AddObject(["data"], [data], identify: false));
        const string json =
            """{"data":{"review":{"body":"v","stars":1},"reviews":["""
            + """{"body":"w","stars":2},{"body":"x","stars":3}],"user":"""
            + """{"id":1,"name":"a","reviews":{"body":"y","stars":4}},"id":2}}""";

        // act
        var shapeIds = ParseShapeIds(json, shape);
        var rows = ParseWithShape(json, shape);

        // assert
        Assert.Equal("- - review review review user review", shapeIds);
        Assert.Equal(Parse(json), rows);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_RowChunkBoundariesMove()
    {
        // arrange
        // The first row chunk holds 85 rows. The properties in front of the users have 2 rows each
        // and the first one 2 or 3, so the chunk ends in front of every row of the users once.
        var shape = CreateUserShape(anyRootField: true);
        const string user =
            """{"id":1,"name":"a","reviews":[{"body":"x","stars":5},{"body":"y","stars":4}]}""";
        const string expectedShapeIds = "- - user review review user review review";
        string[] firstValues = ["null", "[]"];
        var mismatches = new List<string>();

        // act
        for (var properties = 0; properties < 45; properties++)
        {
            foreach (var first in firstValues)
            {
                var json = new StringBuilder("{\"data\":{\"p\":").Append(first);

                for (var i = 0; i < properties; i++)
                {
                    json.Append(",\"p\":null");
                }

                json.Append(",\"u\":").Append(user).Append(",\"v\":").Append(user).Append("}}");
                var input = Encoding.UTF8.GetBytes(json.ToString());

                var shapeIds = ParseShapeIds(input, ChunkLayout.Adjacent, shape);
                var rows = ParseFilled(input, padding: 0, ChunkLayout.Adjacent, shape);
                var expectedRows = ParseFilled(
                    input,
                    padding: 0,
                    ChunkLayout.Adjacent,
                    shape: null);

                if (shapeIds != expectedShapeIds || rows != expectedRows)
                {
                    mismatches.Add($"{properties} {first}");
                }
            }
        }

        // assert
        Assert.Empty(mismatches);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_TheDocumentSpansManyChunks()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var input = Encoding.UTF8.GetBytes(CreateUsersResponse(reviews: 3000));
        var expected = ParseFilled(input, padding: 0, ChunkLayout.Adjacent, shape: null);
        string[] expectedRows = [expected, expected, expected];

        // act
        var shapeIds = ParseShapeIds(input, ChunkLayout.Adjacent, shape).Split(' ');
        var rows = Enum.GetValues<ChunkLayout>()
            .Select(layout => ParseFilled(input, padding: 0, layout, shape))
            .ToArray();

        // assert
        // the user and its reviews
        Assert.Equal(3001, shapeIds.Count(id => id != "-"));
        Assert.Equal(expectedRows, rows);
    }

    [Fact]
    public void ParseFilled_Should_CreateRowsAndIdentifyObjects_When_StringsSpanSeveralChunks()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var input = Encoding.UTF8.GetBytes(
            "{\"data\":{\"user\":{\"id\":1,\"name\":\"" + new string('n', 5000)
            + "\",\"reviews\":[{\"body\":\"" + new string('y', 9000) + "\\n\",\"stars\":1}]}}}");
        var expected = ParseFilled(input, padding: 0, ChunkLayout.Adjacent, shape: null);
        string[] expectedRows = [expected, expected, expected];

        // act
        var shapeIds = ParseShapeIds(input, ChunkLayout.Adjacent, shape);
        var rows = Enum.GetValues<ChunkLayout>()
            .Select(layout => ParseFilled(input, padding: 0, layout, shape))
            .ToArray();

        // assert
        Assert.Equal("- - user review", shapeIds);
        Assert.Equal(expectedRows, rows);
    }

    [Fact]
    public void ParseFilled_Should_Accept_When_ObjectsWithExpectedFieldsAreAtMaxDepth()
    {
        // arrange
        var shape = CreateNestedShape(depth: 64);
        var json = NestObjects(depth: 64);

        // act
        var rows = ParseWithShape(json, shape);

        // assert
        // 64 objects with a start row, a name row and an end row each, and 1 row for the number
        Assert.Equal(193, rows.Split('\n').Length);
        Assert.Equal(Parse(json), rows);
    }

    [Fact]
    public void ParseFilled_Should_ReportThePositionOfTheObject_When_ObjectsWithExpectedFieldsExceedMaxDepth()
    {
        // arrange
        var shape = CreateNestedShape(depth: 65);
        var input = Encoding.UTF8.GetBytes(NestObjects(depth: 65));

        // act
        var message = GetParseError(input, ChunkLayout.Adjacent, shape);
        var messageWithoutShape = GetParseError(input, ChunkLayout.Adjacent, shape: null);

        // assert
        // The 65th object starts behind 64 objects of 5 bytes each.
        Assert.Equal(
            "The JSON input exceeds the maximum depth of 64 at byte position 320.",
            message);
        Assert.Equal(message, messageWithoutShape);
    }

    [Theory]
    [MemberData(nameof(InvalidInputsWithExpectedFields))]
    public void ParseFilled_Should_ReportThePositionOfTheError_When_InputWithExpectedFieldsIsInvalid(
        string json,
        string expectedMessage)
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        var input = Encoding.UTF8.GetBytes(json);

        // act
        var message = GetParseError(input, ChunkLayout.Adjacent, shape);
        var messageWithoutShape = GetParseError(input, ChunkLayout.Adjacent, shape: null);

        // assert
        Assert.Equal(expectedMessage, message);
        Assert.Equal(expectedMessage, messageWithoutShape);
    }

    public static TheoryData<string, string> InvalidInputsWithExpectedFields()
    {
        const string start = """{"data":{"user":{"id":1,"name":"a","reviews":[""";

        return new TheoryData<string, string>
        {
            // a comma in front of the end of an object
            {
                start + """{"body":"x",},{"body":"y","stars":4}]}}}""",
                "The JSON input contains the unexpected byte '0x7D' at byte position 58."
            },
            // a comma in front of the end of an array
            {
                start + """{"body":"x","stars":5},]}}}""",
                "The JSON input contains the unexpected byte '0x5D' at byte position 69."
            },
            // an array that ends like an object
            {
                start + """{"body":"x","stars":5}}]}}}""",
                "The JSON input contains the unexpected byte '0x7D' at byte position 68."
            },
            // no comma between two properties
            {
                start + """{"body":"x" "stars":5},{"body":"y","stars":4}]}}}""",
                "The JSON input contains the unexpected byte '0x22' at byte position 58."
            },
            // a control character in a short string
            {
                "{\"data\":{\"user\":{\"id\":1,\"name\":\"a\u0001b\",\"reviews\":[]}}}",
                "The JSON input contains the unexpected byte '0x01' at byte position 33."
            },
            // a control character behind the first 50 bytes of a string
            {
                "{\"data\":{\"user\":{\"id\":1,\"name\":\"" + new string('n', 50) + "\u0002"
                + new string('n', 70) + "\",\"reviews\":[]}}}",
                "The JSON input contains the unexpected byte '0x02' at byte position 82."
            },
            // an escape sequence that does not exist
            {
                """{"data":{"user":{"id":1,"name":"a\qb","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x71' at byte position 34."
            },
            // a number with a leading zero
            {
                """{"data":{"user":{"id":01,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x31' at byte position 23."
            },
            // a number without a digit behind its decimal point
            {
                """{"data":{"user":{"id":1.,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x2C' at byte position 24."
            },
            // an exponent without a digit
            {
                """{"data":{"user":{"id":1e,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x2C' at byte position 24."
            },
            // an exponent with a sign and without a digit
            {
                """{"data":{"user":{"id":1e+,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x2C' at byte position 25."
            },
            // a decimal point behind an exponent
            {
                """{"data":{"user":{"id":1E5.,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x2E' at byte position 25."
            },
            // a control character behind 20 bytes of white space
            {
                "{\"data\":{\"user\":{\"id\":" + new string(' ', 20)
                + "\u000b1,\"name\":\"a\",\"reviews\":[]}}}",
                "The JSON input contains the unexpected byte '0x0B' at byte position 42."
            },
            // a literal that is cut short
            {
                """{"data":{"user":{"id":nul,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x2C' at byte position 25."
            },
            // a literal with a wrong last letter
            {
                """{"data":{"user":{"id":falsX,"name":"a","reviews":[]}}}""",
                "The JSON input contains the unexpected byte '0x58' at byte position 26."
            },
            // an input that ends behind an object of an array
            {
                start + """{"body":"x","stars":5}""",
                "The JSON input ends unexpectedly at byte position 68."
            },
            // an input that ends in a string
            {
                """{"data":{"user":{"id":1,"name":"abcdefghijklmnopqrstuvwxyz""",
                "The JSON input ends unexpectedly at byte position 58."
            }
        };
    }

    [Fact]
    public void ParseFilled_Should_ReportThePositionInTheInput_When_TheErrorLiesBehindAChunkBoundary()
    {
        // arrange
        var shape = CreateUserShape(anyRootField: false);
        const string json =
            """{"data":{"user":{"id":1,"name":"a","reviews":["""
            + """{"body":"x",},{"body":"y","stars":4}]}}}""";
        var input = Pad(Encoding.UTF8.GetBytes(json), Padding);
        const string expected =
            "The JSON input contains the unexpected byte '0x7D' at byte position 1158.";
        string[] expectedMessages = [expected, expected, expected];

        // act
        var messages = Enum.GetValues<ChunkLayout>()
            .Select(layout => GetParseError(input, layout, shape))
            .ToArray();

        // assert
        Assert.Equal(expectedMessages, messages);
    }

    /// <summary>
    /// Adds the user of <see cref="CreateUserShape"/> to <paramref name="builder"/>, with
    /// <paramref name="name"/> as the name of its second property, and returns its node.
    /// </summary>
    private static int AddUser(SourceResultShape.Builder builder, string name)
    {
        var review = builder.AddObject(
            ["body", "stars"],
            [SourceResultShape.NoNode, SourceResultShape.NoNode],
            identify: true);
        var user = builder.AddObject(
            ["id", name, "reviews"],
            [SourceResultShape.NoNode, SourceResultShape.NoNode, review],
            identify: true);

        Assert.Equal((ReviewNode, UserNode), (review, user));
        return user;
    }

    private static SourceResultShape CreateUserShapeWithName(string name)
    {
        var builder = new SourceResultShape.Builder();
        var user = AddUser(builder, name);
        var data = builder.AddObject(["user"], [user], identify: false);

        return builder.Build(builder.AddObject(["data"], [data], identify: false));
    }

    /// <summary>
    /// Creates the shape of objects that are nested <paramref name="depth"/> deep, each as the
    /// property <c>a</c> of the object around it.
    /// </summary>
    private static SourceResultShape CreateNestedShape(int depth)
    {
        var builder = new SourceResultShape.Builder();
        var node = SourceResultShape.NoNode;

        for (var i = 0; i < depth; i++)
        {
            node = builder.AddObject(["a"], [node], identify: false);
        }

        return builder.Build(node);
    }

    private static string NestObjects(int depth)
        => string.Concat(Enumerable.Repeat("{\"a\":", depth)) + "1" + new string('}', depth);

    private static string CreateName(int length)
        => string.Concat(Enumerable.Range(0, length).Select(i => (char)('a' + (i % 26))));

    /// <summary>
    /// Parses <paramref name="json"/> with <paramref name="shape"/> behind each padding that places
    /// the end of the first data chunk at a position of the input, in each chunk layout, asserts
    /// that each parse creates the rows of the input in a single chunk and identifies its objects
    /// as the same nodes or not at all, and returns those rows.
    /// </summary>
    private static string ParseWithShape(string json, SourceResultShape shape)
    {
        var input = Encoding.UTF8.GetBytes(json);
        var boundary = SourceResultDocument.GetDataChunkSize(0);
        var (expectedRows, expectedShapeIds) = ParseRowsAndShapeIds(
            input,
            padding: 0,
            ChunkLayout.Adjacent,
            shape);

        for (var position = 0; position <= Math.Min(input.Length, boundary); position++)
        {
            var padding = boundary - position;
            var padded = Pad(input, padding);

            foreach (var layout in Enum.GetValues<ChunkLayout>())
            {
                var (rows, shapeIds) = ParseRowsAndShapeIds(padded, padding, layout, shape);

                // The failure names the parse whose rows or identified objects differ.
                if (rows != expectedRows || !HasOnlyExpectedShapeIds(shapeIds, expectedShapeIds))
                {
                    Assert.Equal(
                        $"{layout} {padding}\n{expectedShapeIds}\n{expectedRows}",
                        $"{layout} {padding}\n{shapeIds}\n{rows}");
                }
            }
        }

        return expectedRows;
    }

    private static (string Rows, string ShapeIds) ParseRowsAndShapeIds(
        byte[] input,
        int padding,
        ChunkLayout layout,
        SourceResultShape shape)
        => ParseAndDescribe(
            input,
            layout,
            shape,
            document => (DescribeRows(document, input, padding), DescribeShapeIds(document)));

    /// <summary>
    /// Parses <paramref name="input"/> and returns the message of the error that rejects it, or an
    /// empty text when it is accepted.
    /// </summary>
    private static string GetParseError(byte[] input, ChunkLayout layout, SourceResultShape? shape)
    {
        using var arena = new MemoryArena();
        var (segments, usedChunks, lastLength) = CreateSegments(input, layout);

        try
        {
            SourceResultDocument
                .ParseFilled(arena, segments, usedChunks, lastLength, shape)
                .Dispose();
            return string.Empty;
        }
        catch (JsonException exception)
        {
            return exception.Message;
        }
        finally
        {
            arena.Seal();
        }
    }
}
