using CookieCrumble.Resources;
using GreenDonut.Data.TestContext;

namespace GreenDonut.Data;

[Collection(PostgresCacheCollectionFixture.DefinitionName)]
public sealed class PagingHelperTests(PostgreSqlResource resource)
{
    public PostgreSqlResource Resource { get; } = resource;

    private string CreateConnectionString()
        => Resource.GetConnectionString($"db_{Guid.NewGuid():N}");

    [Fact]
    public async Task Fetch_First_2_Items()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var arguments = new PagingArguments(2);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Second_Page()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get first page
        var arguments = new PagingArguments(2);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        arguments = new PagingArguments(2, after: page.CreateEndCursor());
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Second_Page_With_Offset_2()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get first page
        var arguments = new PagingArguments(2) { EnableRelativeCursors = true };
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        var cursor = page.CreateCursor(page.Last!.Value, 2);
        arguments = new PagingArguments(2, after: cursor);
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Second_Page_With_Offset_Negative_2()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        await using var context = new CatalogContext(connectionString);

        // -> get first page
        var arguments = new PagingArguments(2) { EnableRelativeCursors = true };
        var first = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // -> get second page
        var cursor = first.CreateCursor(first.Last!.Value, 0);
        arguments = new PagingArguments(2, after: cursor) { EnableRelativeCursors = true };
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // -> get third page
        cursor = page.CreateCursor(page.Last!.Value, 0);
        arguments = new PagingArguments(2, after: cursor) { EnableRelativeCursors = true };
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        /*
         1  Product 0-0
         2  Product 0-1
        11  Product 0-10
        12  Product 0-11
        13  Product 0-12   <- Cursor is set here - 1
        14  Product 0-13
        15  Product 0-14
        16  Product 0-15
        17  Product 0-16
        18  Product 0-17
        */
        cursor = page.CreateCursor(page.Last!.Value, -1);
        arguments = new PagingArguments(last: 2, before: cursor);
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        /*
         1  Product 0-0    <- first
         2  Product 0-1    <- last
        11  Product 0-10
        12  Product 0-11
        13  Product 0-12   <- Cursor is set here - 1
        14  Product 0-13
        15  Product 0-14
        16  Product 0-15
        17  Product 0-16
        18  Product 0-17
        */
        new
        {
            First = page.First!.Value.Item.Name,
            Last = page.Last!.Value.Item.Name,
            ItemsCount = page.Count
        }.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Third_Page()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get first page
        var arguments = new PagingArguments(2);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        arguments = new PagingArguments(2, after: page.CreateEndCursor());
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        arguments = new PagingArguments(2, after: page.CreateEndCursor());
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Between()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get first page
        var arguments = new PagingArguments(4);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Act
        arguments = new PagingArguments(2, after: page.CreateStartCursor(), before: page.CreateEndCursor());
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_Last_2_Items()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var arguments = new PagingArguments(last: 2);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products
            .OrderBy(t => t.Name)
            .ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task QueryContext_Simple_Selector()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var query = new QueryContext<Product>(
            Selector: t => new Product { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Product>().AddDescending(t => t.Id));

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        await context.Products
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task QueryContext_Simple_Selector_Include_Brand()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var query = new QueryContext<Product>(
            Selector: t => new Product { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Product>().AddDescending(t => t.Id));

        query = query.Include(t => t.Brand);

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        await context.Products
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task QueryContext_Simple_Selector_Include_Brand_Name()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var query = new QueryContext<Product>(
            Selector: t => new Product { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Product>().AddDescending(t => t.Id));

        query = query.Select(t => new Product { Brand = new Brand { Name = t.Brand!.Name } });

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        await context.Products
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task QueryContext_Simple_Selector_Include_Product_List()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Brand>().AddDescending(t => t.Id));

        query = query.Select(t => new Brand { Products = t.Products.Select(p => new Product { Id = p.Id, Name = p.Name }).ToList() });

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_CreateCursor_When_SelectorContainsNestedOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        // the selector contains an OrderByDescending nested inside the projection. its
        // ordering key (Product.Price) is not a member of the projected Brand type and
        // must not be hoisted into the Brand selector when paging.
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Brand>().AddAscending(t => t.Id));

        query = query.Select(t => new Brand
        {
            DisplayName = t.Products
                .OrderByDescending(p => p.Price)
                .ThenBy(p => p.AvailableStock)
                .FirstOrDefault()!.Name
        });

        var arguments = new PagingArguments(first: 2);

        await using var context = new CatalogContext(connectionString);

        var page = await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // a cursor must be creatable for each edge. this evaluates the cursor keys against
        // the projected Brand, which fails if a nested projection order key was collected.
        page.CreateCursor(page.First!.Value);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_NotHoistInnerOrderProperties_When_BackwardPagingSelectorContainsNestedOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        // the selector contains an OrderByDescending nested inside the projection. its
        // ordering key (Product.Price) is not a member of the projected Brand type and
        // must not be hoisted into the Brand selector when paging.
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id, Name = t.Name },
            Sorting: new SortDefinition<Brand>().AddAscending(t => t.Id));

        query = query.Select(t => new Brand
        {
            DisplayName = t.Products
                .OrderByDescending(p => p.Price)
                .ThenBy(p => p.AvailableStock)
                .FirstOrDefault()!.Name
        });

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        var page = await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // a cursor must be creatable for each edge. this evaluates the cursor keys against
        // the projected Brand, which fails if a nested projection order key was collected.
        page.CreateCursor(page.First!.Value);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_CreateCursor_When_PredicateContainsNestedOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        // the predicate contains an OrderByDescending nested inside the Where lambda. its
        // ordering key (Product.Price) is not a pagination key and must not be hoisted
        // into the Brand selector or collected as a cursor key.
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id, Name = t.Name },
            Predicate: t => t.Products.OrderByDescending(p => p.Price).FirstOrDefault()!.Price >= 0m,
            Sorting: new SortDefinition<Brand>().AddAscending(t => t.Id));

        var arguments = new PagingArguments(first: 2);

        await using var context = new CatalogContext(connectionString);

        var page = await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // a cursor must be creatable for each edge. this evaluates the cursor keys against
        // the projected Brand, which fails if the predicate's nested order key was collected.
        page.CreateCursor(page.First!.Value);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_PreserveNestedOrdering_When_BackwardPagingPredicateContainsOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        // the predicate contains an OrderByDescending nested inside the Where lambda.
        // backward paging reverses the top-level ordering and must not touch or reverse
        // the order operations inside the predicate.
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id, Name = t.Name },
            Predicate: t => t.Products.OrderByDescending(p => p.Price).FirstOrDefault()!.Price >= 0m,
            Sorting: new SortDefinition<Brand>().AddDescending(t => t.Id));

        var arguments = new PagingArguments(last: 2);

        await using var context = new CatalogContext(connectionString);

        var page = await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // a cursor must be creatable for each edge. this evaluates the cursor keys against
        // the projected Brand, which fails if the predicate's nested order key was collected.
        page.CreateCursor(page.First!.Value);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_CreateCursor_When_OrderKeyContainsNestedOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        // the sort key itself orders a child collection. the key's root member
        // (Brand.Products) must be hoisted into the selector so cursors can be
        // created, while the inner key (Product.Price) must not be.
        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id },
            Sorting: new SortDefinition<Brand>()
                .AddAscending(t => t.Products
                    .Where(p => t.Name.Length > 0)
                    .OrderBy(p => p.Price)
                    .First()
                    .Price)
                .AddAscending(t => t.Id));

        var arguments = new PagingArguments(first: 2);

        await using var context = new CatalogContext(connectionString);

        var page = await context.Brands
            .With(query)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // a cursor must be creatable for each edge. this evaluates the computed
        // order key against the projected Brand and requires Products to be loaded.
        page.CreateCursor(page.First!.Value);

        // Assert
        Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries)
            .MatchMarkdown();
    }

    [Fact]
    public async Task ToPageAsync_Should_FetchSecondPage_When_OrderKeyContainsNestedOrderBy()
    {
        // Arrange
        using var interceptor = new CapturePagingQueryInterceptor();
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        var query = new QueryContext<Brand>(
            Selector: t => new Brand { Id = t.Id },
            Sorting: new SortDefinition<Brand>()
                .AddAscending(t => t.Products
                    .Where(p => t.Name.Length > 0)
                    .OrderBy(p => p.Price)
                    .First()
                    .Price)
                .AddAscending(t => t.Id));

        await using var context = new CatalogContext(connectionString);

        // -> get first page
        var arguments = new PagingArguments(first: 2);
        var page = await context.Brands.With(query).ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Act
        // paging to the second page builds a keyset predicate from the computed
        // order key, which must translate to SQL.
        arguments = new PagingArguments(first: 2, after: page.CreateEndCursor());
        page = await context.Brands.With(query).ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        var snapshot = Snapshot
            .Create(postFix: TestEnvironment.TargetFramework)
            .AddQueries(interceptor.Queries);
        snapshot.Add(page.Select(t => t.Id).ToArray(), "Page");
        snapshot.MatchMarkdown();
    }

    [Fact]
    public async Task Fetch_Last_2_Items_Before_Last_Page()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get last page
        var arguments = new PagingArguments(last: 2);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products
            .OrderBy(t => t.Name)
            .ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Act
        arguments = arguments with { Before = page.CreateStartCursor() };
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_Last_2_Items_Between()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // -> get last page
        var arguments = new PagingArguments(last: 4);
        await using var context = new CatalogContext(connectionString);
        var page = await context.Products
            .OrderBy(t => t.Name)
            .ThenBy(t => t.Id)
            .ToPageAsync(arguments, Xunit.TestContext.Current.CancellationToken);

        // Act
        arguments = new PagingArguments(after: page.CreateStartCursor(), last: 2, before: page.CreateEndCursor());
        page = await context.Products.OrderBy(t => t.Name).ThenBy(t => t.Id).ToPageAsync(
            arguments,
            Xunit.TestContext.Current.CancellationToken);

        // Assert
        page.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Batch_Fetch_First_2_Items()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedAsync(connectionString);

        // Act
        int[] brandIds = [1, 2, 3];
        var arguments = new PagingArguments(2);
        await using var context = new CatalogContext(connectionString);
        var pages = await context.Products
            .Where(t => brandIds.Contains(t.BrandId))
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .ToBatchPageAsync(t => t.BrandId, arguments, Xunit.TestContext.Current.CancellationToken);

        // Assert
        var snapshot = Snapshot.Create();
        foreach (var page in pages)
        {
            snapshot.Add(
                new
                {
                    First = page.Value.CreateStartCursor(),
                    Last = page.Value.CreateEndCursor(),
                    Items = page.Value.ToArray()
                },
                name: page.Key.ToString());
        }
        snapshot.MatchMarkdownSnapshot();
    }

    [Fact]
    public async Task Fetch_First_2_Items_Second_Page_Descending_AllTypes()
    {
        // Arrange
        var connectionString = CreateConnectionString();
        await SeedTestAsync(connectionString);

        await using var context = new CatalogContext(connectionString);

        Dictionary<string, IOrderedQueryable<Test>> queries = new()
        {
            { "Bool", context.Tests.OrderByDescending(t => t.Bool) },
            { "DateOnly", context.Tests.OrderByDescending(t => t.DateOnly) },
            { "DateTime", context.Tests.OrderByDescending(t => t.DateTime) },
            { "DateTimeOffset", context.Tests.OrderByDescending(t => t.DateTimeOffset) },
            { "Decimal", context.Tests.OrderByDescending(t => t.Decimal) },
            { "Double", context.Tests.OrderByDescending(t => t.Double) },
            { "Float", context.Tests.OrderByDescending(t => t.Float) },
            { "Guid", context.Tests.OrderByDescending(t => t.Guid) },
            { "Int", context.Tests.OrderByDescending(t => t.Int) },
            { "Long", context.Tests.OrderByDescending(t => t.Long) },
            { "Short", context.Tests.OrderByDescending(t => t.Short) },
            { "String", context.Tests.OrderByDescending(t => t.String) },
            { "TimeOnly", context.Tests.OrderByDescending(t => t.TimeOnly) },
            { "UInt", context.Tests.OrderByDescending(t => t.UInt) },
            { "ULong", context.Tests.OrderByDescending(t => t.ULong) },
            { "UShort", context.Tests.OrderByDescending(t => t.UShort) },
            { "ByteEnum", context.Tests.OrderByDescending(t => t.ByteEnum) },
            { "SbyteEnum", context.Tests.OrderByDescending(t => t.SbyteEnum) },
            { "ShortEnum", context.Tests.OrderByDescending(t => t.ShortEnum) },
            { "UshortEnum", context.Tests.OrderByDescending(t => t.UshortEnum) },
            { "IntEnum", context.Tests.OrderByDescending(t => t.IntEnum) },
            { "UintEnum", context.Tests.OrderByDescending(t => t.UintEnum) },
            { "LongEnum", context.Tests.OrderByDescending(t => t.LongEnum) },
            { "UlongEnum", context.Tests.OrderByDescending(t => t.UlongEnum) }
        };

        // Act
        Dictionary<string, Page<Test>> pages = [];

        foreach (var (label, query) in queries)
        {
            // Get 1st page.
            var arguments = new PagingArguments(2);
            var page = await query.ThenByDescending(t => t.Id).ToPageAsync(
                arguments,
                Xunit.TestContext.Current.CancellationToken);

            // Get 2nd page.
            arguments = new PagingArguments(2, after: page.CreateEndCursor());
            pages.Add(label, await query.ThenByDescending(t => t.Id).ToPageAsync(
                arguments,
                Xunit.TestContext.Current.CancellationToken));
        }

        // Assert
        pages.ToDictionary(
            p => p.Key,
            p =>
                p.Value.Select(
                    t =>
                        new
                        {
                            t.Id,
                            Value = t.GetType().GetProperty(p.Key)?.GetValue(t)
                        })).MatchMarkdownSnapshot();
    }

    private static async Task SeedAsync(string connectionString)
    {
        await using var context = new CatalogContext(connectionString);
        await context.Database.EnsureCreatedAsync();

        var type = new ProductType { Name = "T-Shirt" };
        context.ProductTypes.Add(type);

        for (var i = 0; i < 100; i++)
        {
            var brand = new Brand
            {
                Name = "Brand" + i,
                DisplayName = i % 2 == 0 ? "BrandDisplay" + i : null,
                BrandDetails = new() { Country = new() { Name = "Country" + i } }
            };
            context.Brands.Add(brand);

            for (var j = 0; j < 100; j++)
            {
                var product = new Product
                {
                    Name = $"Product {i}-{j}",
                    Type = type,
                    Brand = brand
                };
                context.Products.Add(product);
            }
        }

        await context.SaveChangesAsync();
    }

    private static async Task SeedTestAsync(string connectionString)
    {
        await using var context = new CatalogContext(connectionString);
        await context.Database.EnsureCreatedAsync();

        for (var i = 1; i <= 8; i++)
        {
            var test = new Test
            {
                Id = i,
                Bool = i > 4,
                DateOnly = DateOnly.FromDateTime(DateTime.UnixEpoch.AddDays(i - 1)),
                DateTime = DateTime.UnixEpoch.AddDays(i - 1),
                DateTimeOffset = DateTimeOffset.UnixEpoch.AddDays(i - 1),
                Decimal = i,
                Double = i,
                Float = i,
                Guid = Guid.ParseExact($"0000000000000000000000000000000{i}", "N"),
                Int = i,
                Long = i,
                Short = (short)i,
                String = i.ToString(),
                TimeOnly = TimeOnly.MinValue.AddHours(i),
                TimeSpan = TimeSpan.FromHours(i),
                UInt = (uint)i,
                ULong = (ulong)i,
                UShort = (ushort)i,
                ByteEnum = i > 4 ? TestByteEnum.Two : TestByteEnum.One,
                SbyteEnum = i > 4 ? TestSbyteEnum.Two : TestSbyteEnum.One,
                ShortEnum = i > 4 ? TestShortEnum.Two : TestShortEnum.One,
                UshortEnum = i > 4 ? TestUshortEnum.Two : TestUshortEnum.One,
                IntEnum = i > 4 ? TestIntEnum.Two : TestIntEnum.One,
                UintEnum = i > 4 ? TestUintEnum.Two : TestUintEnum.One,
                LongEnum = i > 4 ? TestLongEnum.Two : TestLongEnum.One,
                UlongEnum = i > 4 ? TestUlongEnum.Two : TestUlongEnum.One
            };

            context.Tests.Add(test);
        }

        await context.SaveChangesAsync();
    }
}
