using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Tests;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution;

public class RequestExecutorTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(65)]
    public async Task ExecuteAsync_Should_NotResolveSelection_When_SelectionIsInternal(
        int precedingConditions)
    {
        // arrange
        var counter = new CallCounter();
        var executor = await new ServiceCollection()
            .AddSingleton(counter)
            .AddGraphQL()
            .AddQueryType(
                d => d
                    .Name("Query")
                    .Field("item")
                    .Resolve(new Item())
                    .UseOptimizer(new InternalSelectionOptimizer()))
            .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var conditions = Enumerable.Range(0, precedingConditions).ToArray();
        var variableDefinitions = conditions.Length == 0
            ? string.Empty
            : $"({string.Join(" ", conditions.Select(c => $"$c{c}: Boolean!"))})";
        var conditionalSelections = string.Join(
            " ",
            conditions.Select(c => $"c{c}: __typename @skip(if: $c{c})"));
        var request = OperationRequestBuilder.New()
            .SetDocument($"query{variableDefinitions} {{ {conditionalSelections} item {{ a }} }}")
            .SetVariableValues(conditions.ToDictionary(c => $"c{c}", _ => (object?)false))
            .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(result.ExpectOperationResult().Errors);
        Assert.Equal(0, counter.Count);
    }

    [Fact]
    public async Task Request_Is_Null_ArgumentNullException()
    {
        var schema = SchemaBuilder.New()
            .AddQueryType(t => t
                .Name("Query")
                .Field("foo")
                .Resolve("bar"))
            .Create();

        var executor = schema.MakeExecutable();

        // act
        Task Action() => executor.ExecuteAsync(null!, CancellationToken.None);

        // assert
        ArgumentException exception = await Assert.ThrowsAsync<ArgumentNullException>(Action);
        Assert.Equal("request", exception.ParamName);
    }

    [Fact]
    public void Schema_Property_IsCorrectly_Set()
    {
        var schema = SchemaBuilder.New()
            .AddQueryType(t => t
                .Name("Query")
                .Field("foo")
                .Resolve("bar"))
            .Create();

        // act
        var executor = schema.MakeExecutable();

        // assert
        Assert.Equal(schema, executor.Schema);
    }

    [Fact]
    public async Task CancellationToken_Is_Passed_Correctly()
    {
        // arrange
        var tokenWasCorrectlyPassedToResolver = false;

        var cts = new CancellationTokenSource();
        void Cancel() => cts.Cancel();

        var schema = SchemaBuilder.New()
            .AddQueryType(t => t
                .Name("Query")
                .Field("foo")
                .Resolve(ctx =>
                {
                    // we cancel the cts in the resolver so we are sure
                    // that we reach this point and the passed in ct was correctly
                    // passed.
                    Cancel();

                    try
                    {
                        ctx.RequestAborted.ThrowIfCancellationRequested();
                        return "bar";
                    }
                    catch (OperationCanceledException)
                    {
                        tokenWasCorrectlyPassedToResolver = true;
                        throw new GraphQLException("CancellationRaised");
                    }
                }))
            .Create();

        var executor = schema.MakeExecutable();

        var request = OperationRequestBuilder.New()
            .SetDocument("{ foo }")
            .Build();

        // act
        var result = await executor.ExecuteAsync(request, cts.Token);

        // assert
        // match snapshot ... in case of a cancellation the whole result is canceled
        // and we return there error result without any data.
        result.MatchSnapshot();

        // the cancellation token was correctly passed to the resolver.
        Assert.True(tokenWasCorrectlyPassedToResolver);
    }

    [Fact(Timeout = 30_000)]
    public async Task Ensure_Errors_Do_Not_Result_In_Timeouts()
    {
        await new ServiceCollection()
            .AddGraphQL()
            .AddQueryType(d => d.Name("abc").Field("a").Resolve("a"))
            .AddMutationType<Mutation>()
            .ExecuteRequestAsync(@"
                    mutation
                    {
                        test
                        {
                            test
                            {
                                bar
                                __typename
                            }
                            __typename
                        }
                    }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    public sealed class CallCounter
    {
        private int _count;

        public int Count => _count;

        public void Increment() => Interlocked.Increment(ref _count);
    }

    private sealed class InternalSelectionOptimizer : ISelectionSetOptimizer
    {
        public void OptimizeSelectionSet(SelectionSetOptimizerContext context)
        {
            var field = context.TypeContext.Fields["b"];
            var fieldNode = Utf8GraphQLParser.Syntax.ParseField("b");

            context.AddSelection(
                new Selection(
                    context.NewSelectionId(),
                    "internalB",
                    SelectionPath.Root,
                    field,
                    [new FieldSelectionNode(fieldNode, default(ConditionFlags))],
                    [],
                    isProjectionRequirement: false,
                    isInternal: true,
                    resolverPipeline: context.CompileResolverPipeline(field, fieldNode)));
        }
    }

    public sealed class Item
    {
        public string A => "a";

        public string GetB(CallCounter counter)
        {
            counter.Increment();

            return "b";
        }
    }

    public class Mutation
    {
        public TestMutationPayload Test()
        {
            throw new Exception("Error");
        }
    }

    public class TestMutationPayload(Test test)
    {
        public Test Test { get; set; } = test;
    }

    public class Test
    {
        public string Foo { get; set; } = "Foo";
        public string Bar { get; set; } = "Bar";
    }
}
