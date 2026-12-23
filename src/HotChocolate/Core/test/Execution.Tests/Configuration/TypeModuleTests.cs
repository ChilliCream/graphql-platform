using HotChocolate.Tests;
using HotChocolate.Types;
using HotChocolate.Types.Descriptors;
using HotChocolate.Types.Descriptors.Configurations;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution.Configuration;

public sealed class TypeModuleTests
{
    [Fact]
    public async Task Use_Type_Module_From_DI()
    {
        await new ServiceCollection()
            .AddSingleton<DummyTypeModule>()
            .AddGraphQLServer()
            .AddTypeModule<DummyTypeModule>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Use_Type_Module_From_DI_And_Execute()
    {
        await new ServiceCollection()
            .AddSingleton<DummyTypeModule>()
            .AddGraphQLServer()
            .AddTypeModule<DummyTypeModule>()
            .ExecuteRequestAsync(
                "{ hello }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Extend_Type_From_TypeModule()
    {
        await new ServiceCollection()
            .AddSingleton<DummyTypeModule>()
            .AddGraphQLServer()
            .AddTypeExtension<Query>()
            .AddTypeModule<DummyTypeModule>()
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Extend_Type_From_TypeModule_Execute()
    {
        await new ServiceCollection()
            .AddSingleton<DummyTypeModule>()
            .AddGraphQLServer()
            .AddTypeExtension<Query>()
            .AddTypeModule<DummyTypeModule>()
            .ExecuteRequestAsync(
                "{ hello person { name dynamic } }",
                cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    [Fact]
    public async Task Use_Type_Module_From_Factory()
    {
        await new ServiceCollection()
            .AddGraphQLServer()
            .AddTypeModule(_ => new DummyTypeModule())
            .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken)
            .MatchSnapshotAsync();
    }

    public class DummyTypeModule : ITypeModule
    {
#pragma warning disable CS0067
        public event EventHandler<EventArgs>? TypesChanged;
#pragma warning restore CS0067

        public ValueTask<IReadOnlyCollection<ITypeSystemMember>> CreateTypesAsync(
            IDescriptorContext context,
            CancellationToken cancellationToken)
        {
            var list = new List<ITypeSystemMember>();

            var typeDefinition = new ObjectTypeConfiguration("Query");
            typeDefinition.Fields.Add(new(
                "hello",
                type: TypeReference.Parse("String!"),
                pureResolver: _ => "world"));
            list.Add(ObjectType.CreateUnsafe(typeDefinition));

            var typeExtensionDefinition = new ObjectTypeConfiguration("Person");
            typeExtensionDefinition.Fields.Add(new(
                "dynamic",
                type: TypeReference.Parse("String!"),
                pureResolver: _ => "value"));
            list.Add(ObjectTypeExtension.CreateUnsafe(typeExtensionDefinition));

            return new(list);
        }
    }

    [ExtendObjectType("Query")]
    public class Query
    {
        public Person GetPerson() => new();
    }

    public class Person
    {
        public string Name => "Doe";
    }
}
