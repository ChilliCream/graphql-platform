using Microsoft.Extensions.DependencyInjection;
using HotChocolate.Types.Descriptors;

namespace HotChocolate.Execution.DependencyInjection;

public sealed class SchemaRequestExecutorBuilderExtensionsConventionsTests
{
    [Fact]
    public void AddConventionWithFactory_BuilderNull()
    {
#pragma warning disable CA2263 // Prefer generic overload when type is known
        void Verify() => default(ServiceCollection)!
            .AddGraphQL()
            .AddConvention(typeof(Foo), _ => new Foo());
#pragma warning restore CA2263 // Prefer generic overload when type is known

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void AddConventionWithFactory_TypeNull()
    {
        void Verify() => new ServiceCollection()
            .AddGraphQL()
            .AddConvention(null!, _ => new Foo());

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void AddConventionWithFactory_FactoryNull()
    {
        void Verify() => new ServiceCollection()
            .AddGraphQL()
            .AddConvention(typeof(Foo), default(Func<IServiceProvider, IConvention>)!);

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void AddConventionWithType_BuilderNull()
    {
        void Verify() => default(ServiceCollection)!
            .AddGraphQL()
            .AddConvention<IConvention>(typeof(Foo));

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void AddConventionWithType_TypeNull()
    {
        void Verify() => new ServiceCollection()
            .AddGraphQL()
            .AddConvention<IConvention>(default(Type)!);

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void TryAddConventionWithFactory_BuilderNull()
    {
#pragma warning disable CA2263 // Prefer generic overload when type is known
        void Verify() => default(ServiceCollection)!
            .AddGraphQL()
            .TryAddConvention(typeof(Foo), _ => new Foo());
#pragma warning restore CA2263 // Prefer generic overload when type is known

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void TryAddConventionWithFactory_TypeNull()
    {
        void Verify() => new ServiceCollection()
            .AddGraphQL()
            .TryAddConvention(null!, _ => new Foo());

        Assert.Throws<ArgumentNullException>(Verify);
    }

    [Fact]
    public void TryAddConventionWithFactory_FactoryNull()
    {
        void Verify() => new ServiceCollection()
            .AddGraphQL()
            .TryAddConvention(typeof(Foo), default(Func<IServiceProvider, IConvention>)!);

        Assert.Throws<ArgumentNullException>(Verify);
    }

    public class Foo : IConvention
    {
        public string? Scope { get; set; }
    }
}
