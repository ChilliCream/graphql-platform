using System.Text;
using HotChocolate.ApolloFederation.Resolvers;
using HotChocolate.ApolloFederation.Types;
using HotChocolate.Buffers;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Execution.Results;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.ObjectPool;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;
using JsonWriter = HotChocolate.Text.Json.JsonWriter;

namespace HotChocolate.Fusion;

public sealed class ApolloContextTests : FusionTestBase
{
    [Fact]
    public void TryMap_Should_WriteNull_When_AMatchingContextBranchHasAnIntermediateNull()
    {
        // arrange
        var source = new SourceSchemaText("test", """
            type Query { root: Root book: Book }
            type Root { info: Info }
            type Info { tag: String }
            type Book { id: ID }
            """);
        var composer = new SchemaComposer([source], new SchemaComposerOptions(), new CompositionLog());
        var schema = FusionSchemaDefinition.Create(composer.Compose().Value.ToSyntaxNode());
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var definition = Utf8GraphQLParser.Parse("{ root { info { tag } } }")
            .Definitions.OfType<OperationDefinitionNode>().First();
        var operation = new OperationCompiler(schema, pool).Compile("1", "1", "1", definition);
        using var document = new CompositeResultDocument(CommonTestExtensions.CreateArena(), operation, 0);
        var root = document.Data.GetProperty("root");
        root.SetObjectValue(operation.GetSelectionSet(root.AssertSelection()));
        root.GetProperty("info").SetNullValue();
        using var buffer = new PooledArrayWriter();
        var writer = new JsonWriter(buffer, default);
        var selection = HotChocolate.Fusion.Language.FieldSelectionMapParser.Parse(
            "$ctx<Root>.info.tag | $ctx<Book>.id");

        // act
        var mapped = ResultDataMapper.TryMap(
            root, selection, new NamedTypeNode("String"), schema, [new("ctx", root)], null, writer);

        // assert
        Assert.True(mapped);
        Assert.Equal("null", Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    [Fact]
    public void TryMap_Should_ReturnFalse_When_AContextPathHasANestedTypeMismatch()
    {
        // arrange
        var source = new SourceSchemaText("test", """
            type Query { root: Root book: Book }
            type Root { item: Clip }
            type Clip { id: ID }
            type Book { id: ID }
            """);
        var composer = new SchemaComposer([source], new SchemaComposerOptions(), new CompositionLog());
        var schema = FusionSchemaDefinition.Create(composer.Compose().Value.ToSyntaxNode());
        var pool = new DefaultObjectPool<OrderedDictionary<string, List<FieldSelectionNode>>>(
            new DefaultPooledObjectPolicy<OrderedDictionary<string, List<FieldSelectionNode>>>());
        var definition = Utf8GraphQLParser.Parse("{ root { item { id } } }")
            .Definitions.OfType<OperationDefinitionNode>().First();
        var operation = new OperationCompiler(schema, pool).Compile("1", "1", "1", definition);
        using var document = new CompositeResultDocument(CommonTestExtensions.CreateArena(), operation, 0);
        var root = document.Data.GetProperty("root");
        root.SetObjectValue(operation.GetSelectionSet(root.AssertSelection()));
        var item = root.GetProperty("item");
        item.SetObjectValue(operation.GetSelectionSet(item.AssertSelection()));
        using var buffer = new PooledArrayWriter();
        var writer = new JsonWriter(buffer, default);
        var selection = HotChocolate.Fusion.Language.FieldSelectionMapParser.Parse("$ctx.item<Book>.id");

        // act
        var mapped = ResultDataMapper.TryMap(
            root, selection, new NamedTypeNode("ID"), schema, [new("ctx", root)], null, writer);

        // assert
        Assert.False(mapped);
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountOfOwnUser_When_UsersHaveDifferentCurrencies()
    {
        // arrange
        using var gateway = await CreateBillingGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                id
                transactions {
                  id
                  amountInUserCurrency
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
    }

    [Fact]
    public async Task Execute_Should_SendOneEntitiesRequest_When_UsersShareTheirCurrency()
    {
        // arrange
        using var gateway = await CreateBillingGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              dollarUsers {
                transactions {
                  id
                  amountInUserCurrency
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
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountAndTotalOfOwnUser_When_TwoEntityTypesReadTheContext()
    {
        // arrange
        using var gateway = await CreateBillingGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  id
                  amountInUserCurrency
                }
                invoices {
                  id
                  totalInUserCurrency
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
    }

    [Fact]
    public async Task Execute_Should_DeliverAmountOfOwnUser_When_TheContextRootIsInsideTheDeferredFragment()
    {
        // arrange
        using var gateway = await CreateBillingGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              ... @defer {
                users {
                  transactions {
                    id
                    amountInUserCurrency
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
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_DeliverAmountOfOwnUser_When_TheContextRootIsTheAnchorOfTheDeferredFragment()
    {
        // arrange
        using var gateway = await CreateBillingGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                ... @defer {
                  transactions {
                    id
                    amountInUserCurrency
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
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Execute_Should_SendOneRequestPerCurrency_When_ALookupBatchReadsTheContext()
    {
        // arrange
        using var gateway = await CreateAmountsGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  amountInUserCurrency
                }
                pending {
                  amountInUserCurrency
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
    }

    [Fact]
    public async Task Execute_Should_ResolveAmountWithUnaliasedCurrency_When_ClientSelectsContextFieldWithArguments()
    {
        // arrange
        using var gateway = await CreateAmountsGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                userCurrency(region: "EU") {
                  isoCode
                }
                transactions {
                  amountInUserCurrency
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
    }

    [Fact]
    public async Task Execute_Should_NotReuseEntities_When_TheApolloLookupReadsAContext()
    {
        // arrange
        using var gateway = await CreateRelatedGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              users {
                transactions {
                  id
                  currencyCode
                  amountInUserCurrency
                  related {
                    id
                    currencyCode
                    amountInUserCurrency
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
    }

    private async Task<Gateway> CreateRelatedGatewayAsync()
    {
        var users = CreateSourceSchema(
            "users",
            builder => builder
                .AddApolloFederation()
                .AddQueryType(d =>
                {
                    d.Name("Query");
                    d.Field("users")
                        .Type<NonNullType<ListType<NonNullType<Related.UsersUserType>>>>()
                        .Resolve(_ => Amounts.Users);
                })
                .AddType<Related.UsersUserType>()
                .AddType<Related.UsersTransactionType>());

        var amounts = CreateSourceSchema(
            "amounts",
            builder => builder
                .AddApolloFederation()
                .AddQueryType(d => d.Name("Query"))
                .AddType<Related.AmountsUserType>()
                .AddType<Related.AmountsTransactionType>()
                .AddDirectiveType(Billing.CreateContextDirective())
                .AddDirectiveType(Billing.CreateFromContextDirective()));

        return await CreateCompositeSchemaAsync(
            [("users", users), ("amounts", amounts)],
            enableGlobalObjectIdentification: false);
    }

    [Fact]
    public async Task Execute_Should_OmitTheArgument_When_ATypedFromContextHasNoBranchForTheContextType()
    {
        // arrange
        using var gateway = await CreateAccountsGatewayAsync();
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

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_SendOneEntitiesRequestPerContextValue_When_UserAndOrganizationAreMixed()
    {
        // arrange
        using var gateway = await CreateAccountsGatewayAsync();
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

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private async Task<Gateway> CreateAccountsGatewayAsync()
    {
        var accounts = CreateSourceSchema(
            "accounts",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Accounts.QueryType>()
                .AddType<Accounts.AccountType>()
                .AddType<Accounts.UserType>()
                .AddType<Accounts.OrganizationType>()
                .AddType<Accounts.OrderType>()
                .AddDirectiveType(Billing.CreateContextDirective())
                .AddDirectiveType(Billing.CreateFromContextDirective()));

        return await CreateCompositeSchemaAsync(
            [("accounts", accounts)],
            enableGlobalObjectIdentification: false);
    }

    private async Task<Gateway> CreateAmountsGatewayAsync()
    {
        var users = CreateSourceSchema(
            "users",
            builder => builder
                .AddApolloFederation()
                .AddQueryType(d =>
                {
                    d.Name("Query");
                    d.Field("users")
                        .Type<NonNullType<ListType<NonNullType<Amounts.UsersUserType>>>>()
                        .Resolve(_ => Amounts.Users);
                })
                .AddType<Amounts.UsersUserType>()
                .AddType<Amounts.UsersTransactionType>());

        var pending = CreateSourceSchema(
            "pending",
            builder => builder
                .AddApolloFederation()
                .AddQueryType(d => d.Name("Query"))
                .AddType<Amounts.PendingUserType>()
                .AddType<Amounts.PendingTransactionType>());

        var amounts = CreateSourceSchema(
            "amounts",
            builder => builder
                .AddApolloFederation()
                .AddQueryType(d => d.Name("Query"))
                .AddType<Amounts.AmountsUserType>()
                .AddType<Amounts.AmountsTransactionType>()
                .AddDirectiveType(Billing.CreateContextDirective())
                .AddDirectiveType(Billing.CreateFromContextDirective()));

        return await CreateCompositeSchemaAsync(
            [("users", users), ("pending", pending), ("amounts", amounts)],
            enableGlobalObjectIdentification: false);
    }

    private async Task<Gateway> CreateBillingGatewayAsync()
    {
        var billing = CreateSourceSchema(
            "billing",
            builder => builder
                .AddApolloFederation()
                .AddQueryType<Billing.Query>(d => d.Name("Query"))
                .AddType<Billing.User>()
                .AddType<Billing.Transaction>()
                .AddType<Billing.Invoice>()
                .AddTypeExtension<Billing.UserContext>()
                .AddTypeExtension<Billing.TransactionContext>()
                .AddTypeExtension<Billing.InvoiceContext>()
                .AddDirectiveType(Billing.CreateContextDirective())
                .AddDirectiveType(Billing.CreateFromContextDirective()));

        return await CreateCompositeSchemaAsync(
            [("billing", billing)],
            enableGlobalObjectIdentification: false);
    }

    private static class Amounts
    {
        public static readonly User[] Users =
        [
            new("1", "USD", ["1", "2"]),
            new("2", "EUR", ["3", "4"]),
            new("3", "USD", ["5"])
        ];

        public sealed record User(string Id, string IsoCode, string[] TransactionIds);

        [Shareable]
        public sealed record Currency(string IsoCode);

        public sealed record Transaction(string Id);

        public sealed class UsersUserType : ObjectType<User>
        {
            protected override void Configure(IObjectTypeDescriptor<User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field("userCurrency")
                    .Argument("region", a => a.Type<StringType>())
                    .Type<NonNullType<ObjectType<Currency>>>()
                    .Resolve(ctx => ctx.ArgumentValue<string?>("region") is null
                        ? new Currency(ctx.Parent<User>().IsoCode)
                        : new Currency("EUR"));
                descriptor.Field("transactions")
                    .Type<NonNullType<ListType<NonNullType<UsersTransactionType>>>>()
                    .Resolve(ctx => ctx.Parent<User>().TransactionIds.Select(id => new Transaction(id)));
                descriptor.Ignore(u => u.IsoCode);
                descriptor.Ignore(u => u.TransactionIds);
            }
        }

        public sealed class UsersTransactionType : ObjectType<Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Transaction> descriptor)
            {
                descriptor.Name("Transaction");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveTransaction(default!));
                descriptor.Field(t => t.Id).Type<NonNullType<IdType>>();
            }
        }

        public sealed class PendingUserType : ObjectType<User>
        {
            protected override void Configure(IObjectTypeDescriptor<User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field("pending")
                    .Type<NonNullType<ListType<NonNullType<PendingTransactionType>>>>()
                    .Resolve(ctx => new[] { new Transaction($"10{ctx.Parent<User>().Id}") });
                descriptor.Ignore(u => u.IsoCode);
                descriptor.Ignore(u => u.TransactionIds);
            }
        }

        public sealed class PendingTransactionType : ObjectType<Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Transaction> descriptor)
            {
                descriptor.Name("Transaction");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveTransaction(default!));
                descriptor.Field(t => t.Id).Type<NonNullType<IdType>>();
            }
        }

        public sealed class AmountsUserType : ObjectType<User>
        {
            protected override void Configure(IObjectTypeDescriptor<User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Directive("context", new ArgumentNode("name", "userContext"));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field("userCurrency")
                    .Argument("region", a => a.Type<StringType>())
                    .Type<NonNullType<ObjectType<Currency>>>()
                    .External()
                    .Resolve(ctx => new Currency(ctx.Parent<User>().IsoCode));
                descriptor.Ignore(u => u.IsoCode);
                descriptor.Ignore(u => u.TransactionIds);
            }
        }

        public sealed class AmountsTransactionType : ObjectType<Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Transaction> descriptor)
            {
                descriptor.Name("Transaction");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveTransaction(default!));
                descriptor.Field(t => t.Id).Type<NonNullType<IdType>>();
                descriptor.Field("amountInUserCurrency")
                    .Argument("currencyCode", a => a
                        .Type<StringType>()
                        .Directive(
                            "fromContext",
                            new ArgumentNode("field", "$userContext { userCurrency { isoCode } }")))
                    .Type<NonNullType<FloatType>>()
                    .Resolve(ctx => int.Parse(ctx.Parent<Transaction>().Id)
                        * 100
                        * Billing.Transaction.Rate(ctx.ArgumentValue<string?>("currencyCode")));
            }
        }

        private static User ResolveUser(string id) => Users.First(u => u.Id == id);

        private static Transaction ResolveTransaction(string id) => new(id);
    }

    private static class Related
    {
        public sealed class UsersUserType : ObjectType<Amounts.User>
        {
            protected override void Configure(IObjectTypeDescriptor<Amounts.User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field("currencyCode")
                    .Type<NonNullType<StringType>>()
                    .Resolve(ctx => ctx.Parent<Amounts.User>().IsoCode);
                descriptor.Field("transactions")
                    .Type<NonNullType<ListType<NonNullType<UsersTransactionType>>>>()
                    .Resolve(ctx => ctx.Parent<Amounts.User>()
                        .TransactionIds
                        .Select(id => new Amounts.Transaction(id)));
                descriptor.Ignore(u => u.IsoCode);
                descriptor.Ignore(u => u.TransactionIds);
            }
        }

        public sealed class UsersTransactionType : ObjectType<Amounts.Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Amounts.Transaction> descriptor)
            {
                descriptor.Name("Transaction");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveTransaction(default!));
                descriptor.Field(t => t.Id).Type<NonNullType<IdType>>();

                // The field has the name of the context field that the amounts read.
                descriptor.Field("currencyCode").Type<NonNullType<StringType>>().Resolve(_ => "booked");
            }
        }

        public sealed class AmountsUserType : ObjectType<Amounts.User>
        {
            protected override void Configure(IObjectTypeDescriptor<Amounts.User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Directive("context", new ArgumentNode("name", "userContext"));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field("currencyCode")
                    .Type<NonNullType<StringType>>()
                    .External()
                    .Resolve(ctx => ctx.Parent<Amounts.User>().IsoCode);
                descriptor.Ignore(u => u.IsoCode);
                descriptor.Ignore(u => u.TransactionIds);
            }
        }

        // The related transaction of a transaction is the transaction itself.
        public sealed class AmountsTransactionType : ObjectType<Amounts.Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Amounts.Transaction> descriptor)
            {
                descriptor.Name("Transaction");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveTransaction(default!));
                descriptor.Field(t => t.Id).Type<NonNullType<IdType>>();
                descriptor.Field("amountInUserCurrency")
                    .Argument("currencyCode", a => a
                        .Type<StringType>()
                        .Directive("fromContext", new ArgumentNode("field", "$userContext { currencyCode }")))
                    .Type<NonNullType<FloatType>>()
                    .Resolve(ctx => int.Parse(ctx.Parent<Amounts.Transaction>().Id)
                        * 100
                        * Billing.Transaction.Rate(ctx.ArgumentValue<string?>("currencyCode")));
                descriptor.Field("related")
                    .Type<NonNullType<AmountsTransactionType>>()
                    .Resolve(ctx => ctx.Parent<Amounts.Transaction>());
            }
        }

        private static Amounts.User ResolveUser(string id) => Amounts.Users.First(u => u.Id == id);

        private static Amounts.Transaction ResolveTransaction(string id) => new(id);
    }

    private static class Accounts
    {
        private static readonly User s_user = new("1", "en-US");

        private static readonly Organization s_organization = new("2");

        public interface IAccount
        {
            string Id { get; }
        }

        public sealed record User(string Id, string Locale) : IAccount;

        public sealed record Organization(string Id) : IAccount;

        public sealed record Order(string Id);

        public sealed class QueryType : ObjectType
        {
            protected override void Configure(IObjectTypeDescriptor descriptor)
            {
                descriptor.Name(OperationTypeNames.Query);
                descriptor
                    .Field("organization")
                    .Type<NonNullType<OrganizationType>>()
                    .Resolve(_ => s_organization);
                descriptor
                    .Field("accounts")
                    .Type<NonNullType<ListType<NonNullType<AccountType>>>>()
                    .Resolve(_ => new IAccount[] { s_user, s_organization });
            }
        }

        public sealed class AccountType : InterfaceType<IAccount>
        {
            protected override void Configure(IInterfaceTypeDescriptor<IAccount> descriptor)
            {
                descriptor.Name("Account");
                descriptor.Directive("context", new ArgumentNode("name", "account"));
                descriptor.Field(a => a.Id).Type<NonNullType<IdType>>();
                descriptor.Field("orders").Type<NonNullType<ListType<NonNullType<OrderType>>>>();
            }
        }

        public sealed class UserType : ObjectType<User>
        {
            protected override void Configure(IObjectTypeDescriptor<User> descriptor)
            {
                descriptor.Name("User");
                descriptor.Implements<AccountType>();
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveUser(default!));
                descriptor.Field(u => u.Id).Type<NonNullType<IdType>>();
                descriptor.Field(u => u.Locale).Type<NonNullType<StringType>>();
                descriptor
                    .Field("orders")
                    .Type<NonNullType<ListType<NonNullType<OrderType>>>>()
                    .Resolve(ctx => CreateOrders(ctx.Parent<User>().Id));
            }

            private static User? ResolveUser(string id) => s_user.Id == id ? s_user : null;
        }

        public sealed class OrganizationType : ObjectType<Organization>
        {
            protected override void Configure(IObjectTypeDescriptor<Organization> descriptor)
            {
                descriptor.Name("Organization");
                descriptor.Implements<AccountType>();
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveOrganization(default!));
                descriptor.Field(o => o.Id).Type<NonNullType<IdType>>();
                descriptor
                    .Field("orders")
                    .Type<NonNullType<ListType<NonNullType<OrderType>>>>()
                    .Resolve(ctx => CreateOrders(ctx.Parent<Organization>().Id));
            }

            private static Organization? ResolveOrganization(string id)
                => s_organization.Id == id ? s_organization : null;
        }

        public sealed class OrderType : ObjectType<Order>
        {
            protected override void Configure(IObjectTypeDescriptor<Order> descriptor)
            {
                descriptor.Name("Order");
                descriptor.Key("id").ResolveReferenceWith(_ => ResolveOrder(default!));
                descriptor.Field(o => o.Id).Type<NonNullType<IdType>>();
                descriptor
                    .Field("greeting")
                    .Argument("locale", a => a
                        .Type<StringType>()
                        .Directive(
                            "fromContext",
                            new ArgumentNode("field", "$account ... on User { locale }")))
                    .Type<NonNullType<StringType>>()
                    .Resolve(ctx => "locale: " + (ctx.ArgumentValue<string?>("locale") ?? "none"));
            }

            private static Order ResolveOrder(string id) => new(id);
        }

        private static Order[] CreateOrders(string accountId)
            => [new Order($"{accountId}-1"), new Order($"{accountId}-2")];
    }

    private static class Billing
    {
        private static readonly User[] s_users =
        [
            new User { Id = "1", UserCurrency = new Currency("USD"), TransactionIds = ["1", "2"] },
            new User { Id = "2", UserCurrency = new Currency("EUR"), TransactionIds = ["3", "4"] },
            new User { Id = "3", UserCurrency = new Currency("USD"), TransactionIds = ["5"] }
        ];

        public sealed class Query
        {
            public IEnumerable<User> GetUsers() => s_users;

            public IEnumerable<User> GetDollarUsers() => s_users.Where(u => u.UserCurrency.IsoCode == "USD");
        }

        [GraphQLName("User")]
        [Key("id")]
        public sealed class User
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public required Currency UserCurrency { get; init; }

            [GraphQLIgnore]
            public required string[] TransactionIds { get; init; }

            public IEnumerable<Transaction> GetTransactions()
                => TransactionIds.Select(id => new Transaction { Id = id });

            public IEnumerable<Invoice> GetInvoices()
                => TransactionIds.Select(id => new Invoice { Id = id });

            [ReferenceResolver]
            public static User? ResolveReference(string id) => s_users.FirstOrDefault(u => u.Id == id);
        }

        public sealed record Currency(string IsoCode);

        [GraphQLName("Transaction")]
        [Key("id")]
        public sealed class Transaction
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public double GetAmountInUserCurrency(string? currencyCode)
                => int.Parse(Id) * 100 * Rate(currencyCode);

            [ReferenceResolver]
            public static Transaction ResolveReference(string id) => new() { Id = id };

            public static int Rate(string? currencyCode)
                => currencyCode switch
                {
                    "USD" => 1,
                    "EUR" => 2,
                    _ => throw new GraphQLException($"Unknown currency {currencyCode}.")
                };
        }

        [GraphQLName("Invoice")]
        [Key("id")]
        public sealed class Invoice
        {
            [GraphQLType<NonNullType<IdType>>]
            public required string Id { get; init; }

            public double GetTotalInUserCurrency(string? currencyCode)
                => int.Parse(Id) * 1000 * Transaction.Rate(currencyCode);

            [ReferenceResolver]
            public static Invoice ResolveReference(string id) => new() { Id = id };
        }

        public sealed class UserContext : ObjectTypeExtension<User>
        {
            protected override void Configure(IObjectTypeDescriptor<User> descriptor)
                => descriptor.Directive("context", new ArgumentNode("name", "userContext"));
        }

        public sealed class TransactionContext : ObjectTypeExtension<Transaction>
        {
            protected override void Configure(IObjectTypeDescriptor<Transaction> descriptor)
                => descriptor
                    .Field(t => t.GetAmountInUserCurrency(default))
                    .Argument("currencyCode", a => a.Directive(
                        "fromContext",
                        new ArgumentNode("field", "$userContext { userCurrency { isoCode } }")));
        }

        public sealed class InvoiceContext : ObjectTypeExtension<Invoice>
        {
            protected override void Configure(IObjectTypeDescriptor<Invoice> descriptor)
                => descriptor
                    .Field(t => t.GetTotalInUserCurrency(default))
                    .Argument("currencyCode", a => a.Directive(
                        "fromContext",
                        new ArgumentNode("field", "$userContext { userCurrency { isoCode } }")));
        }

        public static DirectiveType CreateContextDirective()
            => new(descriptor =>
            {
                descriptor
                    .Name("context")
                    .Location(
                        DirectiveLocation.Object
                        | DirectiveLocation.Interface
                        | DirectiveLocation.Union);
                descriptor.Argument("name").Type<NonNullType<StringType>>();
            });

        public static DirectiveType CreateFromContextDirective()
            => new(descriptor =>
            {
                descriptor.Name("fromContext").Location(DirectiveLocation.ArgumentDefinition);
                descriptor.Argument("field").Type<NonNullType<StringType>>();
            });
    }
}
