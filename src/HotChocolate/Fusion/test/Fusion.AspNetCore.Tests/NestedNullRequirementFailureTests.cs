using System.Collections.Concurrent;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class NestedNullRequirementFailureTests : FusionTestBase
{
    [Theory]
    [InlineData("siblingW nestedH dims { inner { w h } }", false, true)]
    [InlineData("siblingW nestedH dims { inner { w h } }", true, true)]
    [InlineData("listW listH boxes { inner { w h } }", false, true)]
    [InlineData("listW listH boxes { inner { w h } }", true, true)]
    [InlineData("deepW deepH dims { middle { inner { w h } } }", false, true)]
    [InlineData("deepW deepH dims { middle { inner { w h } } }", true, true)]
    [InlineData("siblingW nestedH dims { inner { w h } }", false, false)]
    [InlineData("listW listH boxes { inner { w h } }", false, false)]
    [InlineData("deepW deepH dims { middle { inner { w h } } }", false, false)]
    public async Task Execute_Should_CallNestedRequirementOnlyWithAvailableInput_When_AValueSourceReturnsNull(
        string selection,
        bool bFirst,
        bool fail)
    {
        // arrange
        var scenario = new Scenario(bFirst, fail);
        var root = CreateSourceSchema("root", b => b.AddQueryType<Root.Query>());
        var a = CreateSourceSchema(
            "a",
            b => b.AddQueryType<ProviderA.Query>(),
            configureServices: s => s.AddSingleton(scenario));
        var b = CreateSourceSchema(
            "b",
            b => b.AddQueryType<ProviderB.Query>(),
            configureServices: s => s.AddSingleton(scenario),
            capabilities: SourceSchemaClientCapabilities.Default);
        var costs = CreateSourceSchema(
            "c",
            b => b.AddQueryType<Costs.Query>(),
            configureServices: s => s.AddSingleton(scenario));
        using var gateway = await CreateCompositeSchemaAsync(
            [("root", root), ("a", a), ("b", b), ("c", costs)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var response = await client.PostAsync(
            $$"""{ items { sku {{selection}} } }""",
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        using var result = await response.ReadAsResultAsync(TestContext.Current.CancellationToken);

        // assert
        string[] expectedReplies = bFirst ? ["b", "a"] : ["a", "b"];
        Assert.Equal(expectedReplies, scenario.Replies);
        var nullItemCalls = scenario.Calls.Where(call => call.Sku == "i2").Select(call => call.Height);
        if (fail)
        {
            Assert.Empty(nullItemCalls);
        }
        else
        {
            Assert.Equal(new int?[] { null }, nullItemCalls);
        }
    }

    public sealed class Scenario(bool bFirst, bool fail)
    {
        public bool Fail { get; } = fail;

        public ConcurrentQueue<string> Replies { get; } = new();

        public ConcurrentQueue<(string Sku, int? Height)> Calls { get; } = new();

        public async Task RecordReplyAsync(string source, string sku, CancellationToken ct)
        {
            if (source == (bFirst ? "a" : "b"))
            {
                await Task.Delay(250, ct);
            }

            if (sku == "i2")
            {
                Replies.Enqueue(source);
            }
        }
    }

    public static class Root
    {
        public sealed class Query
        {
            public Item[] GetItems() => [new("i1", "i1"), new("i2", "i2"), new("i3", "i3")];
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku, string? BKey);
    }

    public static class ProviderA
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemAsync(string sku, [Service] Scenario scenario, CancellationToken ct)
            {
                await scenario.RecordReplyAsync("a", sku, ct);
                return new Item(sku);
            }
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            [Shareable]
            public Dims? Dims => new(100 + int.Parse(Sku.AsSpan(1)));

            [Shareable]
            public Dims[]? Boxes => [Dims!];
        }

        [Shareable]
        public sealed record Dims(int? W)
        {
            public Inner? Inner => W == 102 ? null : new(W + 1000);

            public Middle Middle => new(W);
        }

        [Shareable]
        public sealed record Middle(int? W)
        {
            public Inner? Inner => W == 102 ? null : new(W + 1000);
        }

        [Shareable]
        public sealed record Inner(int? W);
    }

    public static class ProviderB
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemAsync(string bKey, [Service] Scenario scenario, CancellationToken ct)
            {
                await scenario.RecordReplyAsync("b", bKey, ct);
                if (scenario.Fail && bKey == "i2")
                {
                    throw new GraphQLException("Height source unavailable.");
                }

                return new Item(bKey);
            }
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            [Shareable]
            public Dims? Dims => new(200 + int.Parse(Sku.AsSpan(1)));

            [Shareable]
            public Dims[]? Boxes => [Dims!];
        }

        [Shareable]
        public sealed record Dims(int? H, bool Flag = true)
        {
            public Inner? Inner => H == 202 ? null : new(H + 1000);

            public Middle Middle => new(H);
        }

        [Shareable]
        public sealed record Middle(int? H)
        {
            public Inner? Inner => H == 202 ? null : new(H + 1000);
        }

        [Shareable]
        public sealed record Inner(int? H);
    }

    public static class Costs
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItem(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? GetNestedH([Require("dims.inner.h")] int? height, [Service] Scenario scenario)
                => Record(height, scenario);

            public string? GetListH([Require("boxes[inner.h]")] int?[]? heights, [Service] Scenario scenario)
                => Record(heights?[0], scenario);

            public string? GetDeepH([Require("dims.middle.inner.h")] int? height, [Service] Scenario scenario)
                => Record(height, scenario);

            public string? GetSiblingW([Require("dims.inner.w")] int? width)
                => Format(width);

            public string? GetListW([Require("boxes[inner.w]")] int?[]? widths)
                => Format(widths?[0]);

            public string? GetDeepW([Require("dims.middle.inner.w")] int? width)
                => Format(width);

            private static string Format(int? value) => value?.ToString() ?? "null";

            private string Record(int? height, Scenario scenario)
            {
                scenario.Calls.Enqueue((Sku, height));
                return Format(height);
            }
        }
    }
}
