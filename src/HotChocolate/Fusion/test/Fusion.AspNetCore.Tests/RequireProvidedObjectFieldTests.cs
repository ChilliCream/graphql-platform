using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using ExternalField = HotChocolate.Fusion.RequireProvidedFieldTests.ExternalFieldAttribute;

namespace HotChocolate.Fusion;

public sealed class RequireProvidedObjectFieldTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReadFieldOfProvidedObject_When_ListOrderChangesBetweenCalls()
    {
        // arrange
        var rootList = new A.RootList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema(
                    "a",
                    b => b.AddQueryType<A.Query>(),
                    configureServices: services => services.AddSingleton(rootList))),
                ("b", CreateSourceSchema("b", b => b.AddQueryType<B.Query>())),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<C.Query>()))
            ],
            enableGlobalObjectIdentification: false,
            configureComposerOptions: options => options.Satisfiability.IgnoredNonAccessibleFields["L.f"] =
            [
                "A:Query.root<H0> -> A:H0.a<H1> -> B:H1.b<H2> -> A:H2.l<L>"
            ]);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              root {
                a {
                  b {
                    l {
                      f
                    }
                  }
                }
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, rootList.Calls);
    }

    // a lists r1 and r2 in another order on every call. Root rN leads to aN, bN and the object of bN,
    // and f returns the id of the object and the value of x that it requires.
    public static class A
    {
        public sealed class Query
        {
            [Shareable]
            public List<H0> GetRoot([Service] RootList rootList) => rootList.GetNext();

            [Lookup]
            [Internal]
            public H2? GetH2ById(string id) => new(id);
        }

        public sealed class RootList
        {
            private int _calls;

            public int Calls => _calls;

            public List<H0> GetNext()
                => (Interlocked.Increment(ref _calls) % 2) is 1
                    ? [new("r1"), new("r2")]
                    : [new("r2"), new("r1")];
        }

        public sealed record H0([property: Shareable] string Id)
        {
            public H1? A => new($"a{GetNumber(Id)}");
        }

        public sealed record H1([property: Shareable] string Id);

        public sealed record H2([property: Shareable] string Id)
        {
            [Shareable]
            public L? L => new(Id);
        }

        public sealed record L([property: GraphQLIgnore] string Id)
        {
            public string? GetF([Require("x")] string? x) => $"{Id}:{x}";
        }
    }

    // b provides x of the object without serving the object itself.
    public static class B
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public H1? GetH1ById(string id) => new(id);
        }

        public sealed record H1([property: Shareable] string Id)
        {
            [Provides("l { x }")]
            public H2? B => new($"b{GetNumber(Id)}");
        }

        public sealed record H2([property: Shareable] string Id)
        {
            [ExternalField]
            public L? L => new($"x{GetNumber(Id)}");
        }

        public sealed record L([property: ExternalField] string? X);
    }

    public static class C
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public H2? GetH2ById(string id) => new(id);
        }

        public sealed record H2([property: Shareable] string Id)
        {
            [Shareable]
            public L? L => new($"x{GetNumber(Id)}");
        }

        public sealed record L(string? X);
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
