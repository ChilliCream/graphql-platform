using HotChocolate.Configuration;
using HotChocolate.CostAnalysis.Types;
using HotChocolate.Data.Filters;
using HotChocolate.Data.Sorting;
using HotChocolate.Execution;
using HotChocolate.Internal;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.CostAnalysis;

public sealed class InterceptorTests
{
    [Fact]
    public async Task FilterArgument_Gets_FilterArgumentCost_And_SortArgument_Gets_SortArgumentCost()
    {
        // arrange
        var schema = await CreateSchemaAsync(
            o =>
            {
                o.Filtering.DefaultFilterArgumentCost = 7.0;
                o.Sorting.DefaultSortArgumentCost = 13.0;
            });

        var field = QueryField(schema);

        // act
        var whereCost = field.Arguments["where"]
            .Directives.Single(d => d.Type.Name == "cost")
            .ToValue<CostDirective>();
        var orderCost = field.Arguments["order"]
            .Directives.Single(d => d.Type.Name == "cost")
            .ToValue<CostDirective>();

        // assert
        Assert.Equal(7.0, whereCost.Weight);
        Assert.Equal(13.0, orderCost.Weight);
    }

    [Fact]
    public async Task FilterArgument_With_Own_CostDirective_Keeps_It()
    {
        // arrange
        // Attach the directive after filtering creates the argument and before the cost interceptor reads it.
        var schema = await CreateSchemaAsync(
            o => o.Filtering.DefaultFilterArgumentCost = 7.0,
            configureField: f => f.Extend().OnBeforeCreate((ctx, def) =>
            {
                var filterArgument = def.Arguments.Single();
                filterArgument.AddDirective(new CostDirective(99.0), ctx.TypeInspector);
            }),
            configureFieldBeforeSorting: true);

        var field = QueryField(schema);

        // act
        var whereCost = field.Arguments["where"]
            .Directives.Single(d => d.Type.Name == "cost")
            .ToValue<CostDirective>();

        // assert
        Assert.Equal(99.0, whereCost.Weight);
    }

    [Fact]
    public async Task Field_CostDirective_Does_Not_Suppress_ArgumentDefaults()
    {
        // arrange
        var schema = await CreateSchemaAsync(
            o => o.Sorting.DefaultSortArgumentCost = 13.0,
            configureField: f => f.Cost(50.0));

        var field = QueryField(schema);

        // act
        var orderCost = field.Arguments["order"]
            .Directives.Single(d => d.Type.Name == "cost")
            .ToValue<CostDirective>();

        // assert
        Assert.Equal(13.0, orderCost.Weight);
    }

    [Fact]
    public async Task ListOfLeafTypeField_Should_HaveNoCostDirective_When_NothingClaimsIt()
    {
        // arrange
        var schema = await CreateLeafListSchemaAsync();
        var fields = schema.Types.GetType<ObjectType>(OperationTypeNames.Query).Fields;

        // act
        var integerValueDirectives = fields["integerValues"].Directives;
        var enumValueDirectives = fields["enumValues"].Directives;

        // assert
        Assert.Equal(0, integerValueDirectives.Count(t => t.Type.Name == "cost"));
        Assert.Equal(0, enumValueDirectives.Count(t => t.Type.Name == "cost"));
        schema.ToSyntaxNode().MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query {
              integerValues: [Int!]!
              enumValues: [Status]
            }

            enum Status {
              ACTIVE
            }
            """);
    }

    [Fact]
    public async Task Field_Should_GetDefaultResolverCost_When_LaterInterceptorAddsIt()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d => d.Field("title").Resolve("title"))
            .TryAddTypeInterceptor<AddResolverFieldTypeInterceptor>();

        // act
        var schema = await builder.BuildSchemaAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        var field = schema.Types.GetType<ObjectType>(OperationTypeNames.Query).Fields["added"];
        var cost = Assert.Single(field.Directives, d => d.Type.Name == "cost");
        Assert.Equal(10.0, cost.ToValue<CostDirective>().Weight);
    }

    private static ObjectField QueryField(Schema schema)
        => schema.Types.GetType<ObjectType>(OperationTypeNames.Query).Fields["books"];

    [Fact]
    public async Task FilterOperations_Should_UseStandardAndExpensiveDefaults_When_Unconfigured()
    {
        // arrange
        var schema = await CreateSchemaAsync(o => { });

        // act
        var standardCosts = OperationCosts(BookTitleOperationField(schema, "eq"));
        var expensiveCosts = OperationCosts(BookTitleOperationField(schema, "contains"));

        // assert
        Assert.Equal(10.0, Assert.Single(standardCosts).ToValue<CostDirective>().Weight);
        Assert.Equal(20.0, Assert.Single(expensiveCosts).ToValue<CostDirective>().Weight);
    }

    [Fact]
    public async Task FilterOperations_Should_UseConfiguredWeights_When_OptionsCustomized()
    {
        // arrange
        var schema = await CreateSchemaAsync(
            o =>
            {
                o.Filtering.DefaultFilterOperationCost = 3.0;
                o.Filtering.DefaultExpensiveFilterOperationCost = 30.0;
            });

        // act
        var standardCosts = OperationCosts(BookTitleOperationField(schema, "eq"));
        var expensiveCosts = OperationCosts(BookTitleOperationField(schema, "contains"));

        // assert
        Assert.Equal(3.0, Assert.Single(standardCosts).ToValue<CostDirective>().Weight);
        Assert.Equal(30.0, Assert.Single(expensiveCosts).ToValue<CostDirective>().Weight);
    }

    [Fact]
    public async Task FilterOperations_Should_ResolveLastConfiguredCost_When_ClassificationsAndDirectivesCompete()
    {
        // arrange
        var cases = new CostCase[]
        {
            new("high-then-standard",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().HighCost().StandardCost()),
            new("standard-then-high",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().StandardCost().HighCost()),
            new("high-then-high",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().HighCost().HighCost()),
            new("standard-then-standard",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().StandardCost().StandardCost()),
            new("explicit-then-high",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().Directive(new CostDirective(30.0)).HighCost()),
            new("high-then-explicit",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().HighCost().Directive(new CostDirective(30.0))),
            new("explicit-then-standard",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().Directive(new CostDirective(30.0)).StandardCost()),
            new("standard-then-explicit",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().StandardCost().Directive(new CostDirective(30.0))),
            new("syntax-then-high",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().Directive("cost", new ArgumentNode("weight", new StringValueNode("40"))).HighCost()),
            new("high-then-syntax",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().HighCost().Directive("cost", new ArgumentNode("weight", new StringValueNode("40")))),
            new("syntax-then-standard",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().Directive("cost", new ArgumentNode("weight", new StringValueNode("40"))).StandardCost()),
            new("explicit-duplicated",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>().Directive(new CostDirective(10.0)).Directive(new CostDirective(30.0))),
            new("unclassified",
                d => d.Operation(DefaultFilterOperations.Data).Type<StringType>())
        };

        // act
        var results = new List<string>();

        try
        {
            foreach (var testCase in cases)
            {
                ConfigurableFilterInputType.ConfigureOperation = testCase.Configure;
                var schema = await CreateOperationSchemaAsync<ConfigurableFilterInputType>(o => { });
                var costs = OperationCosts(CustomOperationField(schema, "data"));
                var weight = Assert.Single(costs).ToValue<CostDirective>().Weight;
                results.Add($"{testCase.Name}: weight={weight}, costDirectives={costs.Count}");
            }
        }
        finally
        {
            ConfigurableFilterInputType.ConfigureOperation = null;
        }

        // assert
        results.MatchInlineSnapshots(
            [
                "high-then-standard: weight=10, costDirectives=1",
                "standard-then-high: weight=20, costDirectives=1",
                "high-then-high: weight=20, costDirectives=1",
                "standard-then-standard: weight=10, costDirectives=1",
                "explicit-then-high: weight=20, costDirectives=1",
                "high-then-explicit: weight=30, costDirectives=1",
                "explicit-then-standard: weight=10, costDirectives=1",
                "standard-then-explicit: weight=30, costDirectives=1",
                "syntax-then-high: weight=20, costDirectives=1",
                "high-then-syntax: weight=40, costDirectives=1",
                "syntax-then-standard: weight=10, costDirectives=1",
                "explicit-duplicated: weight=30, costDirectives=1",
                "unclassified: weight=10, costDirectives=1"
            ]);
    }

    private sealed record CostCase(
        string Name,
        Action<IFilterInputTypeDescriptor> Configure);

    [Fact]
    public async Task FilterOperation_Should_UseStandardCost_When_InheritedClassificationIsOverridden()
    {
        // arrange
        var schema = await CreateOperationSchemaAsync<StandardizedStringOperationFilterInputType>(o => { });

        // act
        var costs = OperationCosts(CustomOperationField(schema, "contains"));

        // assert
        Assert.Equal(10.0, Assert.Single(costs).ToValue<CostDirective>().Weight);
    }

    private static InputField BookTitleOperationField(Schema schema, string operation)
    {
        var filter = (InputObjectType)QueryField(schema).Arguments["where"].Type.NamedType();
        var operations = (InputObjectType)filter.Fields["title"].Type.NamedType();
        return operations.Fields[operation];
    }

    private static InputField CustomOperationField(Schema schema, string operation)
    {
        var query = schema.Types.GetType<ObjectType>(OperationTypeNames.Query);
        var filter = (InputObjectType)query.Fields["items"].Arguments["where"].Type.NamedType();
        return filter.Fields[operation];
    }

    private static IReadOnlyList<Directive> OperationCosts(InputField field)
        => field.Directives.Where(d => d.Type.Name == "cost").ToList();

    private static async Task<Schema> CreateOperationSchemaAsync<TFilter>(Action<CostOptions> configureOptions)
        where TFilter : FilterInputType
        => await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d =>
            {
                d.Field("items")
                    .Type<ListType<StringType>>()
                    .UseFiltering<TFilter>()
                    .Resolve(_ => new List<string>());
            })
            .AddFiltering()
            .ModifyCostOptions(configureOptions)
            .BuildSchemaAsync();

    private static async Task<Schema> CreateLeafListSchemaAsync()
        => await new ServiceCollection()
            .AddGraphQLServer()
            .ModifyCostOptions(o => o.DefaultResolverCost = null)
            .AddDocumentFromString(
                """
                type Query {
                    integerValues: [Int!]!
                    enumValues: [Status]
                }

                enum Status {
                    ACTIVE
                }
                """)
            .AddResolver("Query", "integerValues", _ => new[] { 1 })
            .AddResolver("Query", "enumValues", _ => new[] { "ACTIVE" })
            .BuildSchemaAsync();

    private static async Task<Schema> CreateSchemaAsync(
        Action<CostOptions> configureOptions,
        Action<IObjectFieldDescriptor>? configureField = null,
        bool configureFieldBeforeSorting = false)
        => await new ServiceCollection()
            .AddGraphQLServer()
            .AddQueryType(d =>
            {
                var field = d.Field("books")
                    .Type<ListType<ObjectType<Book>>>()
                    .UseFiltering<BookFilterInputType>();

                if (configureFieldBeforeSorting)
                {
                    configureField?.Invoke(field);
                }

                field = field.UseSorting<BookSortInputType>().Resolve(_ => new List<Book>());

                if (!configureFieldBeforeSorting)
                {
                    configureField?.Invoke(field);
                }
            })
            .AddFiltering()
            .AddSorting()
            .ModifyCostOptions(configureOptions)
            .BuildSchemaAsync();

    public sealed class AddResolverFieldTypeInterceptor : TypeInterceptor
    {
        public override void OnBeforeCompleteType(
            ITypeCompletionContext completionContext,
            TypeSystemConfiguration configuration)
        {
            if (configuration is ObjectTypeConfiguration { Name: "Query" } queryType)
            {
                queryType.Fields.Add(
                    new ObjectFieldConfiguration(
                        "added",
                        type: TypeReference.Parse("String"),
                        resolver: _ => new ValueTask<object?>("added")));
            }
        }
    }

    public sealed class Book
    {
        public required string Title { get; set; }
    }

    public sealed class BookFilterInputType : FilterInputType<Book>
    {
        protected override void Configure(IFilterInputTypeDescriptor<Book> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Field(t => t.Title);
        }
    }

    public sealed class BookSortInputType : SortInputType<Book>
    {
        protected override void Configure(ISortInputTypeDescriptor<Book> descriptor)
        {
            descriptor.BindFieldsExplicitly();
            descriptor.Field(t => t.Title);
        }
    }

    public sealed class ConfigurableFilterInputType : FilterInputType
    {
        public static Action<IFilterInputTypeDescriptor>? ConfigureOperation { get; set; }

        protected override void Configure(IFilterInputTypeDescriptor descriptor)
        {
            ConfigureOperation?.Invoke(descriptor);
        }
    }

    public sealed class StandardizedStringOperationFilterInputType : StringOperationFilterInputType
    {
        protected override void Configure(IFilterInputTypeDescriptor descriptor)
        {
            base.Configure(descriptor);
            descriptor.Operation(DefaultFilterOperations.Contains).StandardCost();
        }
    }
}
