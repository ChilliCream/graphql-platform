using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Execution;
using HotChocolate.Tests;

namespace HotChocolate.Types.SDL;

public sealed class EnumTypeSchemaFirstTests
{
    [Fact]
    public void Declare_EnumType_With_Explicit_Value_Binding()
    {
        // arrange
        const string sdl =
            // lang=graphql
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD @bind(to: "GoodMorning")
            }
            """;

        // act
        // assert
        SchemaBuilder.New()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .Create()
            .MakeExecutable()
            .Execute("{ hello(greetings: GOOD) }")
            .ToJson()
            .MatchSnapshot();
    }

    [Fact]
    public void Declare_EnumType_With_Implicit_Value_Binding()
    {
        // arrange
        const string sdl =
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD_MORNING
            }
            """;

        // act
        // assert
        SchemaBuilder.New()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .Create()
            .MakeExecutable()
            .Execute("{ hello(greetings: GOOD_MORNING) }")
            .ToJson()
            .MatchSnapshot();
    }

    [Fact]
    public void Declare_EnumType_With_Type_Extension()
    {
        // arrange
        const string sdl =
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD_MORNING
            }

            extend enum Greetings {
                GOOD_EVENING
            }
            """;

        // act
        // assert
        SchemaBuilder.New()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .Create()
            .MakeExecutable()
            .Execute("{ hello(greetings: GOOD_EVENING) }")
            .ToJson()
            .MatchSnapshot();
    }

    [Fact]
    public async Task RequestBuilder_Declare_EnumType_With_Explicit_Value_Binding()
    {
        // arrange
        const string sdl =
            // lang=graphql
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD @bind(to: "GoodMorning")
            }
            """;

        // act
        // assert
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .ExecuteRequestAsync(
                "{ hello(greetings: GOOD) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task RequestBuilder_Declare_EnumType_With_Implicit_Value_Binding()
    {
        // arrange
        const string sdl =
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD_MORNING
            }
            """;

        // act
        // assert
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .ExecuteRequestAsync(
                "{ hello(greetings: GOOD_MORNING) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task RequestBuilder_Declare_EnumType_With_Type_Extension()
    {
        // arrange
        const string sdl =
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD_MORNING
            }

            extend enum Greetings {
                GOOD_EVENING
            }
            """;

        // act
        // assert
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .BindRuntimeType<Query>()
            .ExecuteRequestAsync(
                "{ hello(greetings: GOOD_EVENING) }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    // https://github.com/ChilliCream/graphql-platform/issues/833
    [InlineData("GOOD_EVENING")]
    [InlineData("GOODEVENING")]
    [Theory]
    public async Task Try_Using_A_Enum_Value_That_Is_Not_Bound(string value)
    {
        // arrange
        const string sdl =
            """
            type Query {
                hello(greetings: Greetings): Greetings
            }

            enum Greetings {
                GOOD_MORNING
            }
            """;

        // act
        // assert
        await new ServiceCollection()
            .AddGraphQL()
            .AddDocumentFromString(sdl)
            .AddResolver<Query>()
            .BindRuntimeType<Greetings>()
            .ExecuteRequestAsync(
                $"{{ hello(greetings: \"{value}\") }}",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync(postFix: value);
    }

    public class Query
    {
        public Greetings Hello(Greetings greetings) => greetings;
    }

    public enum Greetings
    {
        GoodMorning,
        GoodEvening
    }
}
