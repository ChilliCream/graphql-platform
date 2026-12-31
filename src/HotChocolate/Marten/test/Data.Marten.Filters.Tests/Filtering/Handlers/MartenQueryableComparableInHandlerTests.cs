using HotChocolate.Data.Filters;
using HotChocolate.Data.Filters.Expressions;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Utilities;

namespace HotChocolate.Data.Marten.Filtering;

public sealed class MartenQueryableComparableInHandlerTests
{
    [Fact]
    public void HandleOperation_Should_ThrowCouldNotParseValue_When_ValueParsesToNull()
    {
        // arrange
        var schema = SchemaBuilder.New()
            .AddQueryType(t => t
                .Name("Query")
                .Field("foo")
                .Type<StringType>()
                .Resolve("foo")
                .Argument("where", a => a.Type<FilterInputType<Foo>>()))
            .AddMartenFiltering()
            .Create();
        var filterType = schema.Types.GetType<IFilterInputType>("FooFilterInput");
        var operationType = schema.Types.GetType<IFilterInputType>("IntOperationFilterInput");
        var field = (IFilterOperationField)operationType.Fields["in"];
        var context = new QueryableFilterContext(filterType, inMemory: false);
        var handler = new MartenQueryableComparableInHandler(
            DefaultTypeConverter.Default,
            new InputParser());

        // act
        void Action() => handler.HandleOperation(
            context,
            field,
            NullValueNode.Default,
            parsedValue: null);

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Action);
        Assert.Equal(
            "The 'MartenQueryableComparableInHandler' could not parse the value of the filter. "
            + "The value was 'null'. The expected type was '[Int]'. "
            + "This error occurred on 'IntOperationFilterInput.in: [Int]'",
            exception.Message);
    }

    public class Foo
    {
        public int Bar { get; set; }
    }
}
