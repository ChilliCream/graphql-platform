using System.Collections.Immutable;
using static Foam.Flow;

namespace Foam.Tests.ForEachBinding;

public sealed class ForEachBindingTests
{
    [Fact]
    public async Task ForEach_Should_InferTheResultType_When_UsedWithSupportedSourcesAndSteps()
    {
        // arrange
        List<int> list = [1, 2];
        ImmutableList<int> immutableList = [1, 2];
        int[] array = [1, 2];
        ImmutableArray<int> immutableArray = [1, 2];
        IReadOnlyList<int> readOnlyList = list;

        // act
        var fromList = ForEach(list, x => new ReadItem(x));
        var fromImmutableList = ForEach(immutableList, x => new ReadItemClass(x));
        var fromArray = ForEach(array, x => new ReadItem(x).Then(y => Ok(y + 1)));
        var fromImmutableArray = ForEach(immutableArray, x => new ReadItem(x));
        var fromReadOnlyList = ForEach(readOnlyList, x => new ReadItemClass(x));
        var nested = ForEach(list, x => ForEach(array, y => new ReadItem(x + y)));
        var chained = Ok(list).Then(xs => ForEach(xs, x => new ReadItem(x)));
        var unitStruct = ForEach(list, x => new CheckItemStruct(x));
        var unitChain = ForEach(list, x => new ReadItem(x).Then(_ => Ok()));
        var unitClass = ForEach(list, x => new CheckItem(x));
        var nestedUnit = ForEach(list, x => ForEach(array, y => new CheckItem(x + y)));

        // assert
        var arrayStep = typeof(IStep<ImmutableArray<int>>);
        Assert.Equal(arrayStep, StaticTypeOf(fromList));
        Assert.Equal(arrayStep, StaticTypeOf(fromImmutableList));
        Assert.Equal(arrayStep, StaticTypeOf(fromArray));
        Assert.Equal(arrayStep, StaticTypeOf(fromImmutableArray));
        Assert.Equal(arrayStep, StaticTypeOf(fromReadOnlyList));
        Assert.Equal(arrayStep, StaticTypeOf(chained));
        Assert.Equal(typeof(IStep<ImmutableArray<ImmutableArray<int>>>), StaticTypeOf(nested));
        Assert.Equal(typeof(IStep<Unit>), StaticTypeOf(unitStruct));
        Assert.Equal(typeof(IStep<Unit>), StaticTypeOf(unitClass));
        Assert.Equal(typeof(IStep<Unit>), StaticTypeOf(unitChain));
        Assert.Equal(typeof(IStep<Unit>), StaticTypeOf(nestedUnit));

        var collected = await TestExecutor.ExecuteAsync(
            fromList,
            cancellationToken: TestContext.Current.CancellationToken);
        var checkedItems = await TestExecutor.ExecuteAsync(
            nestedUnit,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal([1, 2], collected.Value);
        Assert.True(checkedItems.IsOk);
    }

    private static Type StaticTypeOf<T>(T _) => typeof(T);
}

[Step]
public readonly partial record struct ReadItem(int Item)
{
    private int Execute() => Item;
}

[Step]
public sealed partial record ReadItemClass(int Item)
{
    private int Execute() => Item;
}

[Step]
public readonly partial record struct CheckItemStruct(int Item)
{
    private Unit Execute() => default;
}

[Step]
public sealed partial record CheckItem(int Item)
{
    private Unit Execute() => default;
}
