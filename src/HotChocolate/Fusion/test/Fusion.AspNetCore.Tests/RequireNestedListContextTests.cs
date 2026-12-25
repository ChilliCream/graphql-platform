using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireNestedListContextTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_PassNull_When_FlatListContextTypeDoesNotApplyAndArgumentIsNullable()
    {
        // arrange
        // The orders of the user get the locale en-US, the orders of the organization get a null argument.
        // The labels are "1:en-US,10:en-US" and "2:en-US,20:en-US" for the user and "none" for the organization.
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest("flatLabel");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_PassNull_When_NestedListContextTypeDoesNotApplyAndArgumentIsNullable()
    {
        // arrange
        // The orders of the user get the locale en-US, the orders of the organization get a null argument.
        // The labels are "[1:en-US],[10:en-US]" and "[2:en-US],[20:en-US]" for the user and "none" for the
        // organization.
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest("nestedLabel");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_SkipEntity_When_FlatListContextTypeDoesNotApplyAndArgumentIsNonNull()
    {
        // arrange
        // The orders of the user get the locale en-US, the orders of the organization get no variable set
        // and are null. The labels are "1:en-US,10:en-US" and "2:en-US,20:en-US" for the user.
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest("flatLabelRequired");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_SkipEntity_When_NestedListContextTypeDoesNotApplyAndArgumentIsNonNull()
    {
        // arrange
        // The orders of the user get the locale en-US, the orders of the organization get no variable set
        // and are null. The labels are "[1:en-US],[10:en-US]" and "[2:en-US],[20:en-US]" for the user.
        using var gateway = await CreateGatewayAsync();

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateRequest("nestedLabelRequired");
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private static OperationRequest CreateRequest(string field)
        => new($"{{ user {{ orders {{ id {field} }} }} organization {{ orders {{ id {field} }} }} }}");

    private async Task<Gateway> CreateGatewayAsync()
        => await CreateCompositeSchemaAsync(
            [
                (
                    "r",
                    CreateSourceSchema(
                        "r",
                        b => b
                            .AddQueryType<Labels.Query>()
                            .AddType<Labels.User>()
                            .AddType<Labels.Organization>())),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Lines.Query>()))
            ],
            configureComposerOptions: o =>
            {
                foreach (var field in new[] { "Order.flatLabelRequired", "Order.nestedLabelRequired" })
                {
                    o.Satisfiability.IgnoredNonAccessibleFields.Add(
                        field,
                        ["R:Query.organization<Organization> -> R:Organization.orders<Order>"]);
                }
            });

    private static string Render(IEnumerable<LineInput?>? lines)
        => lines is null
            ? "none"
            : string.Join(",", lines.Select(l => $"{l?.Weight}:{l?.Locale}"));

    private static string Render(IEnumerable<IEnumerable<LineInput?>?>? groups)
        => groups is null
            ? "none"
            : string.Join(",", groups.Select(g => $"[{Render(g)}]"));

    public sealed class LineInput
    {
        public required int Weight { get; set; }

        public string? Locale { get; set; }
    }

    private static class Labels
    {
        public sealed class Query
        {
            public User GetUser() => new(1, "en-US", [1, 2]);

            public Organization GetOrganization() => new(2, [3, 4]);

            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new(id);
        }

        [Context("account")]
        public sealed record User(
            [property: ID] int Id,
            string Locale,
            [property: GraphQLIgnore] int[] OrderIds)
        {
            public Order[] GetOrders() => OrderIds.Select(id => new Order(id)).ToArray();
        }

        [Context("account")]
        public sealed record Organization(
            [property: ID] int Id,
            [property: GraphQLIgnore] int[] OrderIds)
        {
            public Order[] GetOrders() => OrderIds.Select(id => new Order(id)).ToArray();
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public string? GetFlatLabel(
                [Require("lines[{ weight: weight, locale: $account<User>.locale }]")] LineInput?[]? lines)
                => Render(lines);

            public string? GetFlatLabelRequired(
                [Require("lines[{ weight: weight, locale: $account<User>.locale }]")] LineInput[] lines)
                => Render(lines);

            public string? GetNestedLabel(
                [Require("lineGroups[[{ weight: weight, locale: $account<User>.locale }]]")]
                List<List<LineInput?>?>? groups)
                => Render(groups);

            public string? GetNestedLabelRequired(
                [Require("lineGroups[[{ weight: weight, locale: $account<User>.locale }]]")]
                List<List<LineInput>> groups)
                => Render(groups);
        }
    }

    private static class Lines
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public Line[] GetLines() => [new(Id), new(Id * 10)];

            public List<List<Line>> GetLineGroups() => [[new(Id)], [new(Id * 10)]];
        }

        public sealed record Line(int Weight);
    }
}
