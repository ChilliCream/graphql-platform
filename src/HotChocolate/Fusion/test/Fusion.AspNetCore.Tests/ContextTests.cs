using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class ContextTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ResolveAmountWithCurrencyOfUser_When_SingleUserReadsContext()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<Billing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              me {
                transactions {
                  amount
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithCurrencyOfOwnUser_When_ListOfUsersHasDifferentCurrencies()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<Billing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  amount
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithContextField_When_UserCurrencyComesFromSecondSourceSchema()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<Billing.Query>()
                .AddObjectType<Billing.User>(d => d.Ignore(u => u.UserCurrency)));

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<UserCurrencies.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  amount
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveTotal_When_RequirementMixesContextValueAndEntityValue()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<Billing.Query>()
                .AddTypeExtension<Billing.TransactionTotalExtension>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<TaxRates.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  total
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountsAtBothDepths_When_TransactionsAreReachedAtDifferentDepths()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<Billing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  amount
                }
                account {
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountsWithCurrencyOfOwnUser_When_TwoTargetsShareOneLookup()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<Billing.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<PendingTransactions.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  amount
                }
                pending {
                  amount
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithUnaliasedCurrency_When_ClientSelectsContextFieldWithArguments()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<RegionalBilling.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              me {
                userCurrency(region: "EU") {
                  isoCode
                }
                transactions {
                  amount
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolvePriceWithTenantCurrency_When_QueryTypeSetsTheContext()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<TenantPricing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              products {
                id
                price
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolvePriceWithTenantCurrency_When_TheRootStepIsInAnotherSchema()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<TenantPricing.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<TenantReviews.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              reviews {
                product {
                  id
                  price
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithCurrencyOfMemberOrOrganization_When_OnlyUsersSetTheContext()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<AccountBilling.Query>()
                .AddType<AccountBilling.User>()
                .AddType<AccountBilling.Bot>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              org {
                members {
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithUnargumentedCurrency_When_TheClientSelectsTheCurrencyInsideATypeCondition()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<RegionalAccountBilling.Query>()
                .AddType<RegionalAccountBilling.User>()
                .AddType<RegionalAccountBilling.Bot>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              org {
                members {
                  ... on User {
                    currency(region: "EU") {
                      isoCode
                    }
                  }
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithUnargumentedCurrency_When_TheClientSelectsTheCurrencyInAFragmentOnAnOverlappingType()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<OverlappingAccountBilling.Query>()
                .AddType<OverlappingAccountBilling.IAccount>()
                .AddType<OverlappingAccountBilling.User>()
                .AddType<OverlappingAccountBilling.Bot>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              org {
                members {
                  ... on Account {
                    currency(region: "EU") {
                      isoCode
                    }
                  }
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_DeliverAmountWithCurrencyOfUser_When_TheContextRootIsInsideTheDeferredFragment()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<DeferredBilling.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              ... @defer {
                users {
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_DeliverAmountWithCurrencyOfUser_When_TheContextRootIsTheAnchorOfTheDeferredFragment()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<DeferredBilling.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              users {
                ... @defer {
                  transactions {
                    amount
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_DeliverPriceWithTenantCurrency_When_TheQueryContextRootIsAboveTheDeferredFragment()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<TenantPricing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              products {
                id
                ... @defer {
                  price
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_DeliverPriceWithTenantCurrency_When_TheDeferredFragmentReadsTheContextAtTheAnchorAndBelow()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<TenantRelatedPricing.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              products {
                id
                ... @defer {
                  price
                  related {
                    price
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_ResolveShippingSummary_When_TheContextPathIsInAListSelection()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<NestedContextBilling.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NestedContextItems.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              tenant {
                users {
                  orders {
                    shippingSummary
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveShippingSummaryWithUnargumentedCurrency_When_TheClientSelectsTheCurrencyWithArguments()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<NestedContextBilling.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<NestedContextItems.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              tenant {
                currency(region: "EU")
                users {
                  orders {
                    shippingSummary
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveOneEntryPerItem_When_TheListSelectionReadsOnlyAContext()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<ContextOnlySelectionBilling.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<ContextOnlySelectionItems.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              tenant {
                users {
                  orders {
                    itemCurrencies
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveNullForANullObject_When_TheObjectSelectionReadsOnlyAContext()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<ContextOnlySelectionBilling.Query>());

        var server2 = CreateSourceSchema(
            "B",
            b => b.AddQueryType<ContextOnlySelectionItems.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1),
            ("B", server2)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              tenant {
                users {
                  orders {
                    boxCurrency
                  }
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_PassNullToTheResolver_When_NullableArgumentHasNoAlternativeForTheContextType()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<NoAlternativeAccounts.Query>()
                .AddType<NoAlternativeAccounts.User>()
                .AddType<NoAlternativeAccounts.Organization>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              organization {
                orders {
                  greeting
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ResolveGreetingPerAccountType_When_AnInterfaceFieldReturnsUserAndOrganization()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<NoAlternativeAccounts.Query>()
                .AddType<NoAlternativeAccounts.User>()
                .AddType<NoAlternativeAccounts.Organization>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ]);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              accounts {
                orders {
                  greeting
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ReturnNullWithoutError_When_NonNullArgumentHasNoAlternativeAndThePathIsIgnored()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b
                .AddQueryType<NoAlternativeAccounts.Query>()
                .AddType<NoAlternativeAccounts.User>()
                .AddType<NoAlternativeAccounts.Organization>()
                .AddTypeExtension<NoAlternativeAccounts.OrderTotalExtension>());

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", server1)
        ],
            configureComposerOptions: o =>
                o.Satisfiability.IgnoredNonAccessibleFields.Add(
                    "Order.total",
                    [
                        "A:Query.organization<Organization> -> A:Organization.orders<Order>"
                    ]));

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            {
              organization {
                orders {
                  id
                  total
                }
              }
            }
            """);

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_PassTheLocaleToTheLabel_When_TheOtherTenantFieldIsSkipped()
    {
        // arrange
        var server1 = CreateSourceSchema(
            "A",
            b => b.AddQueryType<TenantOrderLabels.Query>());

        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("A", server1)
            ],
            includeOperationPlan: false);

        // act
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query($s: Boolean!, $t: Boolean!, $u: Boolean!) {
              tenant @skip(if: $s) {
                orders {
                  id
                }
              }
              tenant @skip(if: $t) {
                orders {
                  ... @include(if: $u) {
                    label
                    id
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["s"] = true, ["t"] = false, ["u"] = true });

        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "tenant": {
                  "orders": [
                    {
                      "id": "1",
                      "label": "Order 1 (de-CH)"
                    },
                    {
                      "id": "2",
                      "label": "Order 2 (de-CH)"
                    }
                  ]
                }
              }
            }
            """);
    }

    private static class TenantOrderLabels
    {
        public sealed class Query
        {
            public Tenant GetTenant() => new Tenant("de-CH");

            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [Context("tenant")]
        public sealed record Tenant(string Locale)
        {
            public Order[] GetOrders() => [new Order(1), new Order(2)];
        }

        [EntityKey("id")]
        public sealed record Order([property: ID] int Id)
        {
            public string GetLabel([Require("$tenant.locale")] string locale) => $"Order {Id} ({locale})";
        }
    }

    private static class ContextOnlySelectionBilling
    {
        public sealed class Query
        {
            public Tenant GetTenant() => new Tenant(1);

            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [Context("tenant")]
        public sealed record Tenant([property: ID] int Id)
        {
            public string GetCurrency() => "EUR";

            public User[] GetUsers() => [new User(1)];
        }

        public sealed record User([property: ID] int Id)
        {
            public Order[] GetOrders() => [new Order(1), new Order(2)];
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public string GetItemCurrencies(
                [Require("items[{ currency: $tenant.currency }]")] CurrencyInput[] lines)
                => string.Join(",", lines.Select(l => l.Currency));

            public string? GetBoxCurrency(
                [Require("dimension.{ currency: $tenant.currency }")] CurrencyInput? box)
                => box?.Currency;
        }

        public sealed class CurrencyInput
        {
            public required string Currency { get; set; }
        }
    }

    private static class ContextOnlySelectionItems
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public OrderItem[] GetItems() => Id == 1 ? [new OrderItem(2), new OrderItem(5)] : [new OrderItem(3)];

            public Dimension? GetDimension() => Id == 1 ? null : new Dimension(10);
        }

        public sealed record OrderItem(int Weight);

        public sealed record Dimension(int Width);
    }

    private static class NestedContextBilling
    {
        public sealed class Query
        {
            public Tenant GetTenant() => new Tenant(1);

            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [Context("tenant")]
        public sealed record Tenant([property: ID] int Id)
        {
            public string GetCurrency(string? region) => region is null ? "EUR" : $"EUR-{region}";

            public User[] GetUsers() => [new User(1)];
        }

        public sealed record User([property: ID] int Id)
        {
            public Order[] GetOrders() => [new Order(1)];
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public string GetShippingSummary(
                [Require("items[{ weight: weight, currency: $tenant.currency }]")] LineInput[] lines)
                => string.Join(",", lines.Select(l => $"{l.Weight}:{l.Currency}"));
        }

        public sealed class LineInput
        {
            public required int Weight { get; set; }

            public required string Currency { get; set; }
        }
    }

    private static class NestedContextItems
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [EntityKey("id")]
        public sealed record Order([property: ID, Shareable] int Id)
        {
            public OrderItem[] GetItems() => [new OrderItem(2), new OrderItem(5)];
        }

        public sealed record OrderItem(int Weight);
    }

    private static class TenantReviews
    {
        public sealed class Query
        {
            public Review[] GetReviews() => [new Review(new Product(1)), new Review(new Product(2))];
        }

        public sealed record Review(Product Product);

        [EntityKey("id")]
        public sealed record Product([property: ID, Shareable] int Id);
    }

    private static class TenantPricing
    {
        [Context("tenant")]
        public sealed class Query
        {
            public TenantSettings GetTenantSettings() => new TenantSettings("EUR");

            public Product[] GetProducts() => [new Product(1), new Product(2)];

            [Lookup]
            [Internal]
            public Product? GetProductById([ID] int id) => new Product(id);
        }

        public sealed record TenantSettings(string Currency);

        [EntityKey("id")]
        public sealed record Product([property: ID, Shareable] int Id)
        {
            public int GetPrice([Require("$tenant.tenantSettings.currency")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }
    }

    private static class TenantRelatedPricing
    {
        [Context("tenant")]
        public sealed class Query
        {
            public TenantSettings GetTenantSettings() => new TenantSettings("EUR");

            public Product[] GetProducts() => [new Product(1), new Product(2)];

            [Lookup]
            [Internal]
            public Product? GetProductById([ID] int id) => new Product(id);
        }

        public sealed record TenantSettings(string Currency);

        [EntityKey("id")]
        public sealed record Product([property: ID, Shareable] int Id)
        {
            public Product[] GetRelated() => [new Product(Id + 10), new Product(Id + 20)];

            public int GetPrice([Require("$tenant.tenantSettings.currency")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }
    }

    private static class AccountBilling
    {
        public sealed class Query
        {
            public Organization GetOrg()
                => new Organization(
                    "EUR",
                    [
                        new User(1, "USD", [1]),
                        new Bot(2, [2]),
                        new User(3, "EUR", [3])
                    ]);

            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        [Context("account")]
        public sealed record Organization(
            string Currency,
            [property: GraphQLIgnore] IMember[] MemberList)
        {
            public IMember[] GetMembers() => MemberList;
        }

        [InterfaceType("Member")]
        public interface IMember
        {
            int Id { get; }

            Transaction[] GetTransactions();
        }

        [Context("account")]
        public sealed record User(
            int Id,
            string Currency,
            [property: GraphQLIgnore] int[] TransactionIds)
            : IMember
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Bot(int Id, [property: GraphQLIgnore] int[] TransactionIds) : IMember
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int GetAmount([Require("$account.currency")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }
    }

    private static class RegionalAccountBilling
    {
        public sealed class Query
        {
            public Organization GetOrg()
                => new Organization(
                    "EUR",
                    [
                        new User(1, "USD", [1]),
                        new Bot(2, [2]),
                        new User(3, "EUR", [3])
                    ]);

            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        [Context("account")]
        public sealed record Organization(
            string CurrencyCode,
            [property: GraphQLIgnore] IMember[] MemberList)
        {
            public Billing.Currency GetCurrency(string? region)
                => new Billing.Currency(region == "EU" ? "EUR" : CurrencyCode);

            public IMember[] GetMembers() => MemberList;
        }

        [InterfaceType("Member")]
        public interface IMember
        {
            int Id { get; }

            Transaction[] GetTransactions();
        }

        [Context("account")]
        public sealed record User(
            int Id,
            [property: GraphQLIgnore] string CurrencyCode,
            [property: GraphQLIgnore] int[] TransactionIds) : IMember
        {
            public Billing.Currency GetCurrency(string? region)
                => new Billing.Currency(region == "EU" ? "EUR" : CurrencyCode);

            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Bot(int Id, [property: GraphQLIgnore] int[] TransactionIds) : IMember
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int GetAmount([Require("$account.currency.isoCode")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }
    }

    private static class OverlappingAccountBilling
    {
        public sealed class Query
        {
            public Organization GetOrg()
                => new Organization(
                    "EUR",
                    [
                        new User(1, "USD", [1]),
                        new Bot(2, [2]),
                        new User(3, "EUR", [3])
                    ]);

            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        [Context("account")]
        public sealed record Organization(
            string CurrencyCode,
            [property: GraphQLIgnore] IMember[] MemberList)
        {
            public Billing.Currency GetCurrency(string? region)
                => new Billing.Currency(region == "EU" ? "EUR" : CurrencyCode);

            public IMember[] GetMembers() => MemberList;
        }

        [InterfaceType("Account")]
        public interface IAccount
        {
            Billing.Currency GetCurrency(string? region);
        }

        [InterfaceType("Member")]
        public interface IMember
        {
            int Id { get; }

            Transaction[] GetTransactions();
        }

        [Context("account")]
        public sealed record User(
            int Id,
            [property: GraphQLIgnore] string CurrencyCode,
            [property: GraphQLIgnore] int[] TransactionIds) : IMember, IAccount
        {
            public Billing.Currency GetCurrency(string? region)
                => new Billing.Currency(region == "EU" ? "EUR" : CurrencyCode);

            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Bot(int Id, [property: GraphQLIgnore] int[] TransactionIds) : IMember
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int GetAmount([Require("$account.currency.isoCode")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }
    }

    private static class RegionalBilling
    {
        public sealed class Query
        {
            public User? GetMe() => new User(1, [1, 2]);

            [Lookup]
            [Internal]
            public Billing.Transaction? GetTransactionById([ID] int id) => new Billing.Transaction(id);
        }

        [EntityKey("id")]
        [Context("userContext")]
        public sealed record User(
            [property: ID, Shareable] int Id,
            [property: GraphQLIgnore] int[] TransactionIds)
        {
            public Billing.Currency GetUserCurrency(string? region)
                => new Billing.Currency(region == "EU" ? "EUR" : "USD");

            public Billing.Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Billing.Transaction(id)).ToArray();
        }
    }

    private static class Billing
    {
        private static readonly User[] s_users =
        [
            new User(1, new Currency("USD"), [1, 2], [5]),
            new User(2, new Currency("EUR"), [3, 4], [6])
        ];

        public sealed class Query
        {
            public User? GetMe() => s_users[0];

            public User[] GetUsers() => s_users;

            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        [EntityKey("id")]
        [Context("userContext")]
        public sealed record User(
            [property: ID, Shareable] int Id,
            Currency UserCurrency,
            [property: GraphQLIgnore] int[] TransactionIds,
            [property: GraphQLIgnore] int[] AccountTransactionIds)
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();

            public Account GetAccount()
                => new Account(AccountTransactionIds);
        }

        public sealed record Account([property: GraphQLIgnore] int[] TransactionIds)
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int GetAmount([Require("$userContext.userCurrency.isoCode")] string currency)
                => Id * 100 * Rate(currency);

            public static int Rate(string currency)
                => currency switch
                {
                    "USD" => 1,
                    "EUR" => 2,
                    _ => throw new ArgumentException($"Unknown currency {currency}.")
                };
        }

        [ExtendObjectType<Transaction>]
        public sealed class TransactionTotalExtension
        {
            public int GetTotal(
                [Parent] Transaction transaction,
                [Require("{ currency: $userContext.userCurrency.isoCode, taxRate: taxRate }")]
                PricingInput pricing)
                => transaction.Id * 100 * Transaction.Rate(pricing.Currency) + pricing.TaxRate;
        }

        public sealed record Currency(string IsoCode);

        public sealed class PricingInput
        {
            public required string Currency { get; set; }

            public required int TaxRate { get; set; }
        }
    }

    private static class NoAlternativeAccounts
    {
        public sealed class Query
        {
            public User GetUser() => new User(1, "en-US", [1, 2]);

            public Organization GetOrganization() => new Organization(2, "de-DE", [3, 4]);

            public IAccount[] GetAccounts()
                => [new User(1, "en-US", [1, 2]), new Organization(2, "de-DE", [3, 4])];

            [Lookup]
            [Internal]
            public Order? GetOrderById([ID] int id) => new Order(id);
        }

        [InterfaceType("Account")]
        public interface IAccount
        {
            [ID]
            int Id { get; }

            Order[] GetOrders();
        }

        [Context("account")]
        public sealed record User(
            [property: ID] int Id,
            string Locale,
            [property: GraphQLIgnore] int[] OrderIds) : IAccount
        {
            public Order[] GetOrders() => OrderIds.Select(id => new Order(id)).ToArray();
        }

        [Context("account")]
        public sealed record Organization(
            [property: ID] int Id,
            string DefaultLocale,
            [property: GraphQLIgnore] int[] OrderIds) : IAccount
        {
            public Order[] GetOrders() => OrderIds.Select(id => new Order(id)).ToArray();
        }

        [EntityKey("id")]
        public sealed record Order([property: ID] int Id)
        {
            public string GetGreeting([Require("$account<User>.locale")] string? locale)
                => "locale: " + (locale ?? "none");
        }

        [ExtendObjectType<Order>]
        public sealed class OrderTotalExtension
        {
            public int? GetTotal([Require("$account<User>.locale")] string locale) => 100;
        }
    }

    private static class DeferredBilling
    {
        private static readonly User[] s_users =
        [
            new User(1, new Currency("USD"), [1, 2]),
            new User(2, new Currency("EUR"), [3, 4])
        ];

        public sealed class Query
        {
            public User[] GetUsers() => s_users;

            [Lookup]
            [Internal]
            public User? GetUserById([ID] int id) => s_users.FirstOrDefault(u => u.Id == id);

            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        [EntityKey("id")]
        [Context("userContext")]
        public sealed record User(
            [property: ID, Shareable] int Id,
            Currency UserCurrency,
            [property: GraphQLIgnore] int[] TransactionIds)
        {
            public Transaction[] GetTransactions()
                => TransactionIds.Select(id => new Transaction(id)).ToArray();
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int GetAmount([Require("$userContext.userCurrency.isoCode")] string currency)
                => Id * 100 * Billing.Transaction.Rate(currency);
        }

        public sealed record Currency(string IsoCode);
    }

    private static class UserCurrencies
    {
        private static readonly Dictionary<int, Currency> s_currencies = new()
        {
            { 1, new Currency("USD") },
            { 2, new Currency("EUR") }
        };

        public sealed class Query
        {
            [Lookup]
            [Internal]
            public User? GetUserById([ID] int id) => new User(id, s_currencies[id]);
        }

        public sealed record User([property: ID, Shareable] int Id, Currency UserCurrency);

        public sealed record Currency(string IsoCode);
    }

    private static class PendingTransactions
    {
        private static readonly Dictionary<int, int[]> s_pendingIds = new()
        {
            { 1, [7] },
            { 2, [8] }
        };

        public sealed class Query
        {
            [Lookup]
            [Internal]
            public User? GetUserById([ID] int id) => new User(id, s_pendingIds[id]);
        }

        [EntityKey("id")]
        public sealed record User(
            [property: ID, Shareable] int Id,
            [property: GraphQLIgnore] int[] PendingIds)
        {
            public Transaction[] GetPending()
                => PendingIds.Select(id => new Transaction(id)).ToArray();
        }

        [EntityKey("id")]
        public sealed record Transaction([property: ID, Shareable] int Id);
    }

    private static class TaxRates
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Transaction? GetTransactionById([ID] int id) => new Transaction(id);
        }

        public sealed record Transaction([property: ID, Shareable] int Id)
        {
            public int TaxRate => Id;
        }
    }
}
