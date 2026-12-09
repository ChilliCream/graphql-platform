using HotChocolate.Execution;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Types.Composite;

public static class ShareableTests
{
    [Fact]
    public static async Task PageInfo_Is_Shareable()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query1>()
                .AddTypeExtension(typeof(PageInfoExtensions))
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task PageInfo_Is_Shareable_Fluent()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query1>()
                .AddTypeExtension(
                    new ObjectTypeExtension(d =>
                    {
                        d.Name("PageInfo");
                        d.Shareable();
                    }))
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task New_On_PageInfo_Is_Shareable()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query1>()
                .AddTypeExtension(typeof(PageInfoScopedExtensions))
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task New_On_PageInfo_Is_Shareable_Fluent()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query1>()
                .AddTypeExtension(
                    new ObjectTypeExtension(d =>
                    {
                        d.Name("PageInfo");
                        d.Shareable(scoped: true);
                        d.Field("new").Resolve("bar");
                    }))
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task Shareable_On_Type_That_Is_Both_Input_And_Output_Type()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query2>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task Shareable_On_A_Base_Class()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query3>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task Shareable_Should_PrintDirectiveOnType_When_CalledOnGenericDescriptor()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query4>()
            .AddType(new ObjectType<Product>(d => d.Shareable()));

        // act
        var schema = await builder.BuildSchemaAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task Shareable_Should_ReturnSameDescriptor_When_CalledOnGenericDescriptor()
    {
        // arrange
        IObjectTypeDescriptor<Product>? descriptor = null;
        IObjectTypeDescriptor<Product>? result = null;
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query4>()
            .AddType(new ObjectType<Product>(d =>
            {
                descriptor = d;
                result = d.Shareable();
                result.Field(t => t.Name);
            }));

        // act
        await builder.BuildSchemaAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.NotNull(descriptor);
        Assert.Same(descriptor, result);
    }

    [Fact]
    public static async Task Shareable_Should_PrintDirectiveOnType_When_CalledOnGenericTypeExtensionDescriptor()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query4>()
            .AddTypeExtension(
                new ObjectTypeExtension<ProductExtension>(d =>
                {
                    d.Name("Product");
                    d.Shareable();
                }));

        // act
        var schema = await builder.BuildSchemaAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.MatchSnapshot();
    }

    [Fact]
    public static async Task Shareable_Should_PrintDirectiveOnExtensionFieldsOnly_When_ScopedOnGenericDescriptor()
    {
        // arrange
        var builder = new ServiceCollection()
            .AddGraphQL()
            .AddQueryType<Query4>()
            .AddTypeExtension(
                new ObjectTypeExtension<ProductExtension>(d =>
                {
                    d.Name("Product");
                    d.Shareable(scoped: true);
                }));

        // act
        var schema = await builder.BuildSchemaAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        schema.MatchSnapshot();
    }

    public class Query4
    {
        public Product GetProduct() => new();
    }

    public class Product
    {
        public string? Name { get; set; }
    }

    public class ProductExtension
    {
        public string? Sku { get; set; }
    }

    public class Query1
    {
        [UsePaging]
        public IQueryable<string> GetNames()
            => throw new NotImplementedException();
    }

    public class Query2
    {
        public BothInputAndOutput GetOutput(BothInputAndOutput input)
            => input;
    }

    public class Query3
    {
        public SomeConcreteType GetConcreteType() => new();
    }

    [Shareable]
    public class BothInputAndOutput
    {
        public string? Field { get; set; }
    }

    public class SomeConcreteType : ShareableBaseClass;

    [Shareable]
    public abstract class ShareableBaseClass
    {
        public string? Field { get; set; }
    }

    [Shareable]
    [ExtendObjectType("PageInfo")]
    public static class PageInfoExtensions;

    [Shareable(scoped: true)]
    [ExtendObjectType("PageInfo")]
    public static class PageInfoScopedExtensions
    {
        public static int New() => throw new NotImplementedException();
    }
}
