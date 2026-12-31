using HotChocolate.Types.Analyzers;

namespace HotChocolate.Types;

public sealed class TypeModuleSyntaxGeneratorTests
{
    [Fact]
    public async Task GenerateSource_TypeModuleOrdering_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class ATestBType: ObjectType<ATestB>;
            internal record ATestB(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class ATestAType : ObjectType<ATestA>;
            internal record ATestA(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<ATestBAttr>]
            internal static partial class ATestBAttrType;
            internal record ATestBAttr(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ObjectType<ATestAAttr>]
            internal static partial class ATestAAttrType;
            internal record ATestAAttr(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class ATestBExtType : ObjectTypeExtension<ATestBExt>;
            internal record ATestBExt(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class ATestAExtType : ObjectTypeExtension<ATestAExt>;
            internal record ATestAExt(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ExtendObjectType<ATestBExtAttr>]
            internal class ATestBExtAttrType;
            internal record ATestBExtAttr(int Id);
            """,
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [ExtendObjectType<ATestAExtAttr>]
            internal class ATestAExtAttrType;
            internal record ATestAExtAttr(int Id);
            """,
            """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal class TestBDataLoader(
                IBatchScheduler batchScheduler,
                DataLoaderOptions options)
                : BatchDataLoader<int, object>(batchScheduler, options)
            {
                protected override async Task<IReadOnlyDictionary<int, object>> LoadBatchAsync(
                    IReadOnlyList<int> ids,
                    CancellationToken cancellationToken)
                {
                    return await Task.FromResult(new Dictionary<int, object>());
                }
            }
            """,
            """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal class TestADataLoader(
                IBatchScheduler batchScheduler,
                DataLoaderOptions options)
                : BatchDataLoader<int, object>(batchScheduler, options)
            {
                protected override async Task<IReadOnlyDictionary<int, object>> LoadBatchAsync(
                    IReadOnlyList<int> ids,
                    CancellationToken cancellationToken)
                {
                    return await Task.FromResult(new Dictionary<int, object>());
                }
            }
            """,
            """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestBDataLoaderAttr
            {
                [DataLoader]
                public static async Task<IReadOnlyDictionary<int, object>> GetObjectByIdBAsync(
                    IReadOnlyList<int> ids,
                    CancellationToken cancellationToken)
                {
                    return await Task.FromResult(new Dictionary<int, object>());
                }
            }
            """,
            """
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestADataLoaderAttr
            {
                [DataLoader]
                public static async Task<IReadOnlyDictionary<int, object>> GetObjectByIdAAsync(
                    IReadOnlyList<int> ids,
                    CancellationToken cancellationToken)
                {
                    return await Task.FromResult(new Dictionary<int, object>());
                }
            }
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenerateSource_With_Problematic_Assembly_Name_MatchesSnapshot()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class ATestBType: ObjectType<ATestB>;
            internal record ATestB(int Id);
            """
        ], assemblyName: "Custom-Module").MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DetectSourceSchemaDefaults_From_Shareable()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [Shareable]
            [QueryType]
            internal static partial class RootType
            {
                public static int Value => throw new System.NotImplementedException();
            }
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DetectSourceSchemaDefaults_From_Shareable_On_Field()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            internal static partial class RootType
            {
                [Shareable]
                public static int Value => throw new System.NotImplementedException();
            }
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DetectSourceSchemaDefaults_From_Lookup()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;
            using HotChocolate.Types.Composite;

            namespace TestNamespace;

            [QueryType]
            internal static partial class RootType
            {
                [Lookup]
                public static int Value => throw new System.NotImplementedException();
            }
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenerateSource_Interface_Inheritance_Registers_Derived_Implementations()
    {
        await TestHelper.GetGeneratedSourceSnapshot(
        [
            """
            using HotChocolate.Types;

            namespace TestNamespace;

            [InterfaceType]
            public abstract class StatementTransaction
            {
                public int Id { get; set; }
            }

            public sealed class DepositStatementTransaction : StatementTransaction
            {
                public decimal CollectionAmount { get; init; }
            }

            public sealed class BillingStatementTransaction : StatementTransaction
            {
                public decimal FeeAndChargeAmount { get; init; }
            }

            [QueryType]
            public static partial class Query
            {
                public static StatementTransaction GetStatementTransaction()
                    => new DepositStatementTransaction { Id = 1, CollectionAmount = 42m };
            }
            """
        ]).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_RegisterTypesAndDataLoaderGroupsInOrdinalOrder_When_NamesDifferOnlyInCase()
    {
        // arrange
        const string source =
            """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;
            using HotChocolate.Types;

            namespace TestNamespace;

            internal class AbTestType : ObjectType<AbTest>;
            internal record AbTest(int Id);

            internal class ABTestType : ObjectType<ABTest>;
            internal record ABTest(int Id);

            [DataLoaderGroup("AbLoaders")]
            internal static class AbLoaderMethods
            {
                [DataLoader]
                public static Task<IReadOnlyDictionary<int, string>> GetAbByIdAsync(IReadOnlyList<int> keys)
                    => default!;
            }

            [DataLoaderGroup("ABLoaders")]
            internal static class ABLoaderMethods
            {
                [DataLoader]
                public static Task<IReadOnlyDictionary<int, string>> GetABByIdAsync(IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var module = TestHelper.GetGeneratedSource(source, WellKnownFileNames.TypeModuleFile);

        // assert
        module.MatchInlineSnapshot(
            """
            // <auto-generated/>

            #nullable enable
            #pragma warning disable

            using System;
            using System.Runtime.CompilerServices;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Execution.Configuration;

            namespace Microsoft.Extensions.DependencyInjection
            {
                public static partial class TestsTypesRequestExecutorBuilderExtensions
                {
                    public static IRequestExecutorBuilder AddTestsTypes(this IRequestExecutorBuilder builder)
                    {
                        builder.AddDataLoader<global::TestNamespace.IABByIdDataLoader, global::TestNamespace.ABByIdDataLoader>();
                        builder.AddType<global::TestNamespace.ABTestType>();
                        builder.AddDataLoader<global::TestNamespace.IAbByIdDataLoader, global::TestNamespace.AbByIdDataLoader>();
                        builder.AddType<global::TestNamespace.AbTestType>();
                        builder.Services.AddScoped<global::TestNamespace.IABLoaders, global::TestNamespace.ABLoaders>();
                        builder.Services.AddScoped<global::TestNamespace.IAbLoaders, global::TestNamespace.AbLoaders>();
                        return builder;
                    }
                }
            }

            """);
    }
}
