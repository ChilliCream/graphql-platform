namespace HotChocolate.Types;

public sealed class OperationTests
{
    [Fact]
    public async Task Partial_Static_QueryType()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Static_QueryType()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public static class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Instance_QueryType()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Internal_Resolvers_Are_Ignored_By_Default()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                public static int GetPublic()
                    => 1;

                internal static int GetInternal()
                    => 2;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Internal_Resolvers_Can_Be_Included_With_ModuleOptions()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;

            [assembly: Module("Test", ModuleOptions.Default | ModuleOptions.IncludeInternalMembers)]

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                public static int GetPublic()
                    => 1;

                internal static int GetInternal()
                    => 2;
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Internal_NodeResolver_Is_Added_Without_InternalMember_Option()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Threading.Tasks;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                [NodeResolver]
                internal static Task<Foo?> GetFooById(int id)
                    => Task.FromResult<Foo?>(null);

                internal static int GetHiddenValue()
                    => 123;
            }

            public class Foo
            {
                public string Id { get; set; }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Root_Projection_Single_Entity()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using GreenDonut.Data;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                public static Foo GetTest(QueryContext<Foo> context)
                {
                    return new Foo { Bar = "abc" };
                }
            }

            public class Foo
            {
                public string Bar { get; set; }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Root_NodeResolver()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;
            using GreenDonut.Data;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                [NodeResolver]
                public static Task<Foo?> GetTest(string id)
                    => default!;
            }

            public class Foo
            {
                public string Id { get; set; }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Root_Empty()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Relay;
            using GreenDonut.Data;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {

            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Class()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [Shareable]
            [QueryType]
            public static partial class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Class_Scoped()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [Shareable(scoped: true)]
            [QueryType]
            public static partial class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Shareable_On_Field()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                [Shareable]
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Inaccessible_On_Class()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [Inaccessible]
            [QueryType]
            public static partial class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Inaccessible_On_Class_Scoped()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [Inaccessible(scoped: true)]
            [QueryType]
            public static partial class Query
            {
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Inaccessible_On_Field()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                [Inaccessible]
                public static int GetTest(string arg)
                {
                    return arg.Length;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Subscription_With_Subscribe_With_Excludes_Stream_Method()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [SubscriptionType]
            public static partial class Subscription
            {
                [Subscribe(With = nameof(SubscribeToOnProductAdded))]
                public static Task<int> OnProductAdded([EventMessage] int productId)
                    => Task.FromResult(productId);

                private static async IAsyncEnumerable<int> SubscribeToOnProductAdded(int categoryId)
                {
                    await Task.Yield();
                    yield return categoryId;
                }
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Subscription_Ignored_Method_Does_Not_Suppress_Public_Resolver()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            [SubscriptionType]
            public static partial class Subscription
            {
                public static int OnFoo() => 42;

                [GraphQLIgnore]
                [Subscribe(With = nameof(OnFoo))]
                public static Task<int> NotARealResolver() => Task.FromResult(0);
            }
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Lookup_With_Generic_ID_Attribute()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
            """
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;
            using HotChocolate.Types.Relay;

            namespace TestNamespace;

            [QueryType]
            public static partial class Query
            {
                [Lookup, Internal]
                public static Product? GetProductById([ID<Product>] int id)
                    => new(id);
            }

            public record Product(int Id);
            """).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
