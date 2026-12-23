namespace HotChocolate.Types;

public sealed class GenericDataLoaderAnalyzerTests
{
    [Fact]
    public async Task InvalidGenericDataLoaderContracts_RaiseExpectedDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Linq;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface INotDataLoader : IDataLoader<int, string> { }

            internal interface IAmbiguousDataLoader
                : IBatchDataLoader<int, string>, ICacheDataLoader<int, string>
            {
            }

            internal static class TestClass
            {
                [DataLoader<INotDataLoader>]
                internal static Task<string> GetInvalidTypeAsync(int key) => default!;

                [DataLoader<IAmbiguousDataLoader>]
                internal static Task<string> GetAmbiguousTypeAsync(int key) => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetInvalidBatchKeyAsync(int key)
                    => default!;

                [DataLoader<ICacheDataLoader<int, string>>]
                internal static Task<string> GetInvalidCacheKeyAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<ILookup<int, string>> GetInvalidBatchReturnTypeAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<ICacheDataLoader<int, string>>]
                internal static Task<int> GetInvalidCacheReturnTypeAsync(int key) => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<Dictionary<string, string>> GetInvalidDictionaryKeyTypeAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static ValueTask<Dictionary<int, int>> GetInvalidDictionaryValueTypeAsync(
                    IReadOnlyList<int> keys)
                    => default;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MultipleDataLoaderAttributes_RaiseExpectedDiagnostic()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestClass
            {
                [DataLoader]
                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetOldThenGenericAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                [DataLoader]
                internal static Task<IReadOnlyDictionary<int, string>> GetGenericThenOldAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetMultipleGenericAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenericDataLoaderMethods_RaiseExpectedDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestClass
            {
                [DataLoader<IBatchDataLoader<int, string>>]
                private static Task<IReadOnlyDictionary<int, string>> GetGenericAsync<T>(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ByRefGenericDataLoaderReturns_RaiseExpectedDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestClass
            {
                private static Task<IReadOnlyDictionary<int, string>> s_result = default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static ref Task<IReadOnlyDictionary<int, string>> GetByRefAsync(
                    IReadOnlyList<int> keys)
                    => ref s_result;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static ref readonly Task<IReadOnlyDictionary<int, string>> GetByRefReadonlyAsync(
                    IReadOnlyList<int> keys)
                    => ref s_result;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenericDataLoaderParameterModifiers_RaiseExpectedDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class TestClass
            {
                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetRefKeyAsync(
                    ref IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetInKeyAsync(
                    in IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetOutKeyAsync(
                    out IReadOnlyList<int> keys)
                {
                    keys = default!;
                    return default!;
                }

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetRefReadonlyKeyAsync(
                    ref readonly IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetRefParameterAsync(
                    IReadOnlyList<int> keys,
                    ref int value)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetInParameterAsync(
                    IReadOnlyList<int> keys,
                    in int value)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetOutParameterAsync(
                    IReadOnlyList<int> keys,
                    out int value)
                {
                    value = default;
                    return default!;
                }

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<IReadOnlyDictionary<int, string>> GetRefReadonlyParameterAsync(
                    IReadOnlyList<int> keys,
                    ref readonly int value)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ValidGenericDataLoaderContracts_DoNotRaiseDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IEntityByIdDataLoader : IBatchDataLoader<int, string> { }

            internal interface IEntitiesByIdDataLoader : IBatchDataLoader<int, string[]> { }

            internal static class TestClass
            {
                [DataLoader<IEntityByIdDataLoader>]
                internal static ValueTask<IDictionary<int, string>> GetByIdAsync(
                    IReadOnlyList<int> keys)
                    => default;

                [DataLoader<ICacheDataLoader<int, string>>]
                internal static ValueTask<string> GetByKeyAsync(int key) => default;

                [DataLoader<IBatchDataLoader<int, string>>]
                internal static Task<Dictionary<int, string>> GetDictionaryByIdAsync(
                    IReadOnlyList<int> keys)
                    => Task.FromResult(new Dictionary<int, string>());

                [DataLoader<IEntitiesByIdDataLoader>]
                internal static ValueTask<Dictionary<int, string[]>> GetDictionaryGroupsByIdAsync(
                    IReadOnlyList<int> keys)
                    => new(new Dictionary<int, string[]>());
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DuplicateGenericDataLoaderTypes_RaiseExpectedDiagnostics()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IEntityLoader : IBatchDataLoader<int, string> { }

            internal static class FirstLoaders
            {
                [DataLoader<IEntityLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetFirstAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }

            internal static class SecondLoaders
            {
                [DataLoader<IEntityLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetSecondAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenericDataLoaderAdditionalMembersWithoutPartialClass_RaisesExpectedDiagnostic()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IEntityLoader : IBatchDataLoader<int, string>
            {
                string Description { get; }
            }

            internal static class Loaders
            {
                [DataLoader<IEntityLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetEntityByIdAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshotWithGeneratedCompilationAnalyzers(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenericDataLoaderAdditionalMembersImplementedByPartialClass_DoNotRaiseDiagnostic()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IEntityLoader : IBatchDataLoader<int, string>
            {
                string Description { get; }
            }

            public sealed partial class EntityByIdDataLoader
            {
                public string Description => "Entity loader";
            }

            internal static class Loaders
            {
                [DataLoader<IEntityLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetEntityByIdAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshotWithGeneratedCompilationAnalyzers(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task GenericDataLoaderAdditionalMembersImplementedByNamedPartialClass_DoNotRaiseDiagnostic()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IEntityLoader : IBatchDataLoader<int, string>
            {
                string Description { get; }
            }

            public sealed partial class CustomEntityDataLoader
            {
                public string Description => "Entity loader";
            }

            internal static class Loaders
            {
                [DataLoader<IEntityLoader>("CustomEntity")]
                internal static Task<IReadOnlyDictionary<int, string>> GetEntityByIdAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshotWithGeneratedCompilationAnalyzers(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AdditionalInterfaceMembers_Should_NotRaiseHC0127_When_PartialClassImplementsCompilerShapes()
    {
        // arrange
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IExtendedDataLoader
                : IBatchDataLoader<int, string>, IInheritedDataLoaderRequirements<int> { }

            internal interface IInheritedDataLoaderRequirements<T>
            {
                T Convert<TItem>(TItem item) where TItem : class, new();
                event EventHandler? Changed;
                string this[int index] { get; set; }
                ref int Current { get; }
                string Name { get; init; }
                void Constrain<TItem>() where TItem : IComparable<TItem>;
            }

            internal interface IExplicitDataLoader : IBatchDataLoader<int, string>, IExplicitRequirements<int>
            {
            }

            internal interface IExplicitRequirements<T>
            {
                void Configure<TItem>(TItem item) where TItem : class, new();
            }

            public sealed partial class ExtendedDataLoader
            {
                private int _current;

                public int Convert<TItem>(TItem item) where TItem : class, new() => 0;

                public event EventHandler? Changed
                {
                    add { }
                    remove { }
                }

                public string this[int index]
                {
                    get => string.Empty;
                    set { }
                }

                public ref int Current => ref _current;

                public string Name
                {
                    get => string.Empty;
                    init { }
                }

                public void Constrain<TValue>() where TValue : IComparable<TValue>
                {
                }
            }

            public sealed partial class ExplicitDataLoader
            {
                void IExplicitRequirements<int>.Configure<TItem>(TItem item)
                {
                }
            }

            internal static class Loaders
            {
                [DataLoader<IExtendedDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetExtendedAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IExplicitDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetExplicitAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshotWithGeneratedCompilationAnalyzers(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AdditionalInterfaceMembers_Should_RaiseHC0127_When_PartialClassDoesNotImplementCompilerShapes()
    {
        // arrange
        const string source = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal interface IMethodDataLoader : IBatchDataLoader<int, string>
            {
                void Refresh();
            }

            internal interface IEventIndexerDataLoader : IBatchDataLoader<int, string>
            {
                event EventHandler? Changed;
                string this[int index] { get; set; }
            }

            internal interface IRefReturnDataLoader : IBatchDataLoader<int, string>
            {
                ref int Current { get; }
            }

            internal interface IGenericConstraintDataLoader : IBatchDataLoader<int, string>
            {
                void Configure<T>() where T : class, new();
            }

            internal interface IInitDataLoader : IBatchDataLoader<int, string>
            {
                string Name { get; init; }
            }

            internal interface IConstraintTypeDataLoader : IBatchDataLoader<int, string>
            {
                void Set<T>() where T : IComparable<T>;
            }

            public sealed partial class MethodDataLoader
            {
                public void Refresh(int count) { }
            }

            public sealed partial class EventIndexerDataLoader
            {
                public string this[int index] => string.Empty;
            }

            public sealed partial class RefReturnDataLoader
            {
                public int Current => 0;
            }

            public sealed partial class GenericConstraintDataLoader
            {
                public void Configure<T>() where T : class { }
            }

            public sealed partial class InitDataLoader
            {
                public string Name { get; set; } = string.Empty;
            }

            public sealed partial class ConstraintTypeDataLoader
            {
                public void Set<T>() where T : IDisposable { }
            }

            internal static class Loaders
            {
                [DataLoader<IMethodDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetMethodAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IEventIndexerDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetEventIndexerAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IRefReturnDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetRefReturnAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IGenericConstraintDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetGenericConstraintAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IInitDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetInitAsync(IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IConstraintTypeDataLoader>]
                internal static Task<IReadOnlyDictionary<int, string>> GetConstraintTypeAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshotWithGeneratedCompilationAnalyzers(source);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AccessModifier_Should_NotRaiseHC0128_When_AttributesAreStackedOrNonPublicInterface()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class Loaders
            {
                [DataLoader]
                [DataLoader<IBatchDataLoader<int, string>>(
                    AccessModifier = DataLoaderAccessModifier.PublicInterface)]
                internal static Task<IReadOnlyDictionary<int, string>> GetOldAndGenericAsync(
                    IReadOnlyList<int> keys,
                    CancellationToken cancellationToken)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>]
                [DataLoader<IBatchDataLoader<int, string>>(
                    AccessModifier = DataLoaderAccessModifier.PublicInterface)]
                internal static Task<IReadOnlyDictionary<int, string>> GetMultipleGenericAsync(
                    IReadOnlyList<int> keys)
                    => default!;

                [DataLoader<IBatchDataLoader<int, string>>(
                    AccessModifier = DataLoaderAccessModifier.Public)]
                internal static Task<IReadOnlyDictionary<int, string>> GetPublicAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PublicInterfaceAccessModifier_RaisesExpectedDiagnostic()
    {
        // arrange
        const string source = """
            #nullable enable
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using GreenDonut;

            namespace TestNamespace;

            internal static class Loaders
            {
                [DataLoader<IBatchDataLoader<int, string>>(
                    AccessModifier = DataLoaderAccessModifier.PublicInterface)]
                internal static Task<IReadOnlyDictionary<int, string>> GetEntityByIdAsync(
                    IReadOnlyList<int> keys)
                    => default!;
            }
            """;

        // act
        var snapshot = TestHelper.GetGeneratedSourceSnapshot([source], enableAnalyzers: true);

        // assert
        await snapshot.MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
