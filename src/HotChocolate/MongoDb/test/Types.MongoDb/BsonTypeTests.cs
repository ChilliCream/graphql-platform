using HotChocolate.Execution;
using HotChocolate.Language;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using BsonType = HotChocolate.Types.MongoDb.BsonType;

namespace HotChocolate.Types;

public sealed class BsonTypeTests
{
    [Fact]
    public async Task Output_Should_BindAllRuntimeTypes()
    {
        // arrange
        // act
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType<OutputQuery>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // assert
        executor.Schema.MatchSnapshot();
    }

    [Fact]
    public async Task Output_Should_MatchSnapshot_When_BsonDocument()
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType<OutputQuery>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync("{ document }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Should_MatchSnapshot_When_BsonDocument()
    {
        // arrange
        object res = "INVALID";
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType(
                x => x.Name("Query")
                    .Field("in")
                    .Type<StringType>()
                    .Argument("val", x => x.Type<BsonType>())
                    .Resolve(
                        ctx =>
                        {
                            res = ctx.ArgumentValue<object>("val");
                            return "done";
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            """
            {
                in(
                    val: {
                        int32: 42
                        int64: 42
                        decimal: "42.123456789123456789123456789"
                        double: 42.23
                        boolean: true
                        bsonArray: [false, true]
                        string: "String"
                        null: null
                        nested: { int32: 42, int64: 42 }
                    }
                )
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        Assert.IsType<BsonDocument>(res).ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Input_Should_MatchSnapshotAndType_When_DictionaryPassed()
    {
        // arrange
        object res = "INVALID";
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType(
                x => x.Name("Query")
                    .Field("in")
                    .Type<StringType>()
                    .Argument("val", x => x.Type<BsonType>())
                    .Resolve(
                        ctx =>
                        {
                            res = ctx.ArgumentValue<object>("val");
                            return "done";
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            "query Test($val: Bson){ in(val:$val) }",
            new Dictionary<string, object?>
            {
                ["val"] = new Dictionary<string, object>
                {
                    ["foo"] = true
                }
            });

        // assert
        Assert.NotEqual("INVALID", res);
        Assert.IsType<BsonDocument>(res).ToString().MatchSnapshot();
    }

    [Fact]
    public async Task Input_Should_MatchSnapshotAndType_When_ListPassed()
    {
        // arrange
        object res = "INVALID";
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType(
                x => x.Name("Query")
                    .Field("in")
                    .Type<StringType>()
                    .Argument("val", x => x.Type<BsonType>())
                    .Resolve(
                        ctx =>
                        {
                            res = ctx.ArgumentValue<object>("val");
                            return "done";
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            "query Test($val: Bson){ in(val:$val) }",
            new Dictionary<string, object?>
            {
                ["val"] = new List<string> { "foo", "bar" }
            });

        // assert
        Assert.NotEqual("INVALID", res);
        Assert.IsType<BsonArray>(res).ToString().MatchSnapshot();
    }

    [Theory]
    [InlineData("int32")]
    [InlineData("int64")]
    [InlineData("decimal")]
    [InlineData("double")]
    [InlineData("boolean")]
    [InlineData("bsonArray")]
    [InlineData("string")]
    [InlineData("objectId")]
    [InlineData("binary")]
    [InlineData("timestamp")]
    [InlineData("dateTime")]
    [InlineData("null")]
    public async Task Output_Should_MatchSnapshot_When_Value(string fieldName)
    {
        // arrange
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType<OutputQuery>()
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var result = await executor.ExecuteAsync($"{{ {fieldName} }}", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot(fieldName);
    }

    [Theory]
    [InlineData("int", "42", typeof(BsonInt64))]
    [InlineData("long", "9223372036854775807", typeof(BsonInt64))]
    [InlineData(
        "decimal",
        "\"42.1234\"",
        typeof(BsonString))] // we do not know that it should be a BsonDecimal
    [InlineData("double", "43.23", typeof(BsonDouble))]
    [InlineData("boolean", "true", typeof(BsonBoolean))]
    [InlineData("array", "[true, false]", typeof(BsonArray))]
    [InlineData("string", "\"string\"", typeof(BsonString))]
    public async Task Input_Should_MatchSnapshotAndType_When_Passed(
        string fieldName,
        string value,
        Type type)
    {
        // arrange
        object res = "INVALID";
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType(
                x => x.Name("Query")
                    .Field("in")
                    .Type<StringType>()
                    .Argument("val", x => x.Type<BsonType>())
                    .Resolve(
                        ctx =>
                        {
                            res = ctx.ArgumentValue<object>("val");
                            return "done";
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync($"{{ in(val:{value}) }}", TestContext.Current.CancellationToken);

        // assert
        Assert.NotEqual("INVALID", res);
        Assert.IsType(type, res);
        res.MatchSnapshot(fieldName);
    }

    [Theory]
    [InlineData("int", 42, typeof(BsonInt64))]
    [InlineData("long", long.MaxValue, typeof(BsonInt64))]
    [InlineData("double", 43.23, typeof(BsonDouble))]
    [InlineData("boolean", true, typeof(BsonBoolean))]
    [InlineData("string", "string", typeof(BsonString))]
    public async Task Input_Should_MatchSnapshotAndType_When_PassedVariable(
        string fieldName,
        object value,
        Type type)
    {
        // arrange
        object res = "INVALID";
        var executor = await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .AddQueryType(
                x => x.Name("Query")
                    .Field("in")
                    .Type<StringType>()
                    .Argument("val", x => x.Type<BsonType>())
                    .Resolve(
                        ctx =>
                        {
                            res = ctx.ArgumentValue<object>("val");
                            return "done";
                        }))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        await executor.ExecuteAsync(
            "query Test($val: Bson){ in(val:$val) }",
            new Dictionary<string, object?>
            {
                ["val"] = value
            });

        // assert
        Assert.NotEqual("INVALID", res);
        Assert.IsType(type, res);
        res.MatchSnapshot(fieldName);
    }

    [Fact]
    public async Task ValueToLiteral_Should_ReturnNullValueNode_When_CalledWithNull()
    {
        // arrange
        var type = (await new ServiceCollection()
            .AddGraphQL()
            .AddBsonType()
            .ModifyOptions(x => x.StrictValidation = false)
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken))
                .Types.GetType<BsonType>("Bson");

        // act
        var value = type.ValueToLiteral(null);

        // assert
        Assert.IsType<NullValueNode>(value);
    }

    [Fact]
    public async Task Output_Return_Object()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Resolve(_ => new BsonDocument { { "foo", "bar" } }))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Output_Return_List()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Resolve(_ => new BsonArray { new BsonDocument() }))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Object()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            "{ foo(input: { a: \"foo\" }) }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_List()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: [\"foo\"]) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Object_List()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            "{ foo(input: [{ a: \"foo\" }]) }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_String()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: \"foo\") }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Int()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: 123) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Float()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: 1.2) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Boolean()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: true) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Null()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync("{ foo(input: null) }", TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_List_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": ["abc"]
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Object_List_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": [
                        {
                          "abc": "def"
                        }
                      ]
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_String_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": "bar"
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Int_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": 123
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Float_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": 1.2
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_BsonDocument_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": {
                        "a": "b"
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Boolean_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": false
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public async Task Input_Value_Null_As_Variable()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        var result = await executor.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("query ($foo: Bson) { foo(input: $foo) }")
                .SetVariableValues(
                    """
                    {
                      "foo": null
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchSnapshot();
    }

    [Fact]
    public void IsInstanceOfType_EnumValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new EnumValueNode("foo"));

        // assert
        Assert.False(result);
    }

    [Fact]
    public void IsInstanceOfType_ObjectValue_True()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new ObjectValueNode([]));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_ListValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new ListValueNode([]));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_StringValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new StringValueNode("foo"));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_IntValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new IntValueNode(123));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_FloatValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new FloatValueNode(1.2));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_BooleanValue_False()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(new BooleanValueNode(true));

        // assert
        Assert.True(result);
    }

    [Fact]
    public void IsInstanceOfType_NullValue_True()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var result = type.IsValueCompatible(NullValueNode.Default);

        // assert
        Assert.False(result);
    }

    [Fact]
    public void IsInstanceOfType_Null_ArgumentNullException()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        void Action() => type.IsValueCompatible(null!);

        // assert
        Assert.Throws<ArgumentNullException>(Action);
    }

    [InlineData("abc", typeof(StringValueNode))]
    [InlineData((short)1, typeof(IntValueNode))]
    [InlineData(1, typeof(IntValueNode))]
    [InlineData((long)1, typeof(IntValueNode))]
    [InlineData((float)1, typeof(FloatValueNode))]
    [InlineData((double)1, typeof(FloatValueNode))]
    [InlineData(true, typeof(BooleanValueNode))]
    [InlineData(false, typeof(BooleanValueNode))]
    [Theory]
    public void ValueToLiteral_ScalarValues(object value, Type expectedType)
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral(value);

        // assert
        Assert.IsType(expectedType, literal);
    }

    [Fact]
    public void ValueToLiteral_Decimal()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral((decimal)1);

        // assert
        Assert.IsType<StringValueNode>(literal);
    }

    [Fact]
    public void ValueToLiteral_List_Of_Object()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral(new List<object>());

        // assert
        Assert.IsType<ListValueNode>(literal);
    }

    [Fact]
    public void ValueToLiteral_List_Of_String()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral(new List<string>());

        // assert
        Assert.IsType<ListValueNode>(literal);
    }

    [Fact]
    public void ValueToLiteral_List_Of_Foo()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral(new List<Foo>());

        // assert
        Assert.IsType<ListValueNode>(literal);
    }

    [Fact]
    public void ValueToLiteral_Dictionary()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var literal = type.ValueToLiteral(
            new Dictionary<string, object>());

        // assert
        Assert.IsType<ObjectValueNode>(literal);
    }

    [Fact]
    public void CoerceInputLiteral_ValueNode()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        // act
        var value = type.CoerceInputLiteral(new StringValueNode("Foo"));

        // assert
        Assert.Equal("Foo", Assert.IsType<BsonString>(value).Value);
    }

    [Fact]
    public void CoerceInputLiteral_ObjectValueNode()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        var toDeserialize = new ObjectValueNode(
            new ObjectFieldNode("Foo", new StringValueNode("Bar")));

        // act
        var value = type.CoerceInputLiteral(toDeserialize);

        // assert
        Assert.Equal("Bar", Assert.IsType<BsonDocument>(value)["Foo"]);
    }

    [Fact]
    public void CoerceInputLiteral_NestedObjectValueNode()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");

        var toDeserialize = new ObjectValueNode(
            new ObjectFieldNode("Foo",
                new ObjectValueNode(
                    new ObjectFieldNode("Bar", new StringValueNode("Baz")))));

        // act
        var value = type.CoerceInputLiteral(toDeserialize);

        // assert
        var innerDictionary = Assert.IsType<BsonDocument>(value)["Foo"];
        Assert.Equal("Baz", Assert.IsType<BsonDocument>(innerDictionary)["Bar"]);
    }

    [Fact]
    public void CoerceInputLiteral_ListValueNode()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("foo")
                    .Type<BsonType>()
                    .Argument("input", a => a.Type<BsonType>())
                    .Resolve(ctx => ctx.ArgumentValue<object>("input")))
            .Create();

        var type = schema.Types.GetType<BsonType>("Bson");
        var toDeserialize = new ListValueNode(
            new StringValueNode("Foo"),
            new StringValueNode("Bar"));

        // act
        var value = type.CoerceInputLiteral(toDeserialize);

        // assert
        Assert.Collection(
            Assert.IsType<BsonArray>(value),
            x => Assert.Equal("Foo", x),
            x => Assert.Equal("Bar", x));
    }

    public class Foo
    {
        public Bar Bar { get; set; } = new Bar();
    }

    public class Bar
    {
        public string Baz { get; set; } = "Baz";
    }

    public class QueryWithDictionary
    {
        [GraphQLType(typeof(BsonType))]
        public IDictionary<string, object> SomeObject =>
            new Dictionary<string, object> { { "a", "b" } };
    }

    public class OutputQuery
    {
        public BsonInt32 Int32 => new(42);

        public BsonInt64 Int64 => new(42);

        public BsonDateTime DateTime => new(1638147536);

        public BsonTimestamp Timestamp => new(1638147536);

        public BsonObjectId ObjectId => new BsonObjectId(new ObjectId("6124e80f3f5fc839830c1f6b"));

        public BsonBinaryData Binary => new BsonBinaryData(
        [
            1,
            2,
            3,
            4,
            5,
            6
        ]);

        public BsonDecimal128 Decimal => new(42.123456789123456789123456789123456789123456789m);

        public BsonDouble Double => new(42.23);

        public BsonBoolean Boolean => new(true);

        public BsonArray BsonArray => [BsonBoolean.False, BsonBoolean.True];

        public BsonString String => new("String");

        public BsonNull? Null => BsonNull.Value;

        public BsonDocument Document { get; } = new()
        {
            ["Int32"] = new BsonInt32(42),
            ["Int64"] = new BsonInt64(42),
            ["Decimal"] = new BsonDecimal128(42.123456789123456789123456789123456789123456789m),
            ["Double"] = new BsonDouble(42.23),
            ["DateTime"] = new BsonDateTime(1638147536),
            ["Timestamp"] = new BsonTimestamp(1638147536),
            ["ObjectId"] = new BsonObjectId(new ObjectId("6124e80f3f5fc839830c1f6b")),
            ["BinaryData"] = new BsonBinaryData(
            [
                1,
                2,
                3,
                4,
                5,
                6
            ]),
            ["Double"] = new BsonDouble(42.23),
            ["Double"] = new BsonDouble(42.23),
            ["Boolean"] = new BsonBoolean(true),
            ["BsonArray"] = new BsonArray(
                [
                    BsonBoolean.False,
                    BsonBoolean.True
                ]),
            ["String"] = new BsonString("String"),
            ["Null"] = BsonNull.Value,
            ["Nested"] = new BsonDocument
            {
                ["Int32"] = new BsonInt32(42),
                ["Int64"] = new BsonInt64(42)
            }
        };
    }
}
