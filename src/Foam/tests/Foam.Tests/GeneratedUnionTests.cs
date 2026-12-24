using System.Runtime.CompilerServices;
using static Foam.Flow;
using static Foam.Tests.Steps;

namespace Foam.Tests;

public sealed class GeneratedUnionTests
{
    [Fact]
    public void Error_Should_MatchTheConvertedCase()
    {
        var missing = new UnionMissing(42);
        var denied = new UnionDenied(17);
        ReadUnionError.Error missingError = missing;
        ReadUnionError.Error deniedError = denied;

        Assert.True(missingError is UnionMissing match && ReferenceEquals(missing, match));
        Assert.True(deniedError is UnionDenied deniedMatch && denied == deniedMatch);
        Assert.Equal(42, Classify(missingError));
        Assert.Equal(17, Classify(deniedError));
    }

    [Fact]
    public void Error_Should_MatchNull_When_Empty() => Assert.Equal(-1, Classify(default));

    [Fact]
    public void Error_Should_MatchTheDerivedCase_When_ABaseCaseHoldsAnInstanceOfIt()
    {
        var derived = new UnionDerived();
        ReadUnionOverlap.Error baseError = (UnionBase)derived;
        ReadUnionOverlap.Error derivedError = derived;
        var projected = ReadUnionOverlap.Result.From(Error<UnionBase>(derived)).Error;

        Assert.True(baseError is UnionDerived match && ReferenceEquals(derived, match));
        Assert.True(baseError is UnionBase);
        Assert.Equal("derived", ClassifyDerivedFirst(baseError));
        Assert.Equal("derived", ClassifyDerivedFirst(derivedError));
        Assert.Equal("derived", ClassifyDerivedFirst(projected));
        Assert.Equal("base", ClassifyDerivedFirst(new UnionBase()));
        Assert.Equal("empty", ClassifyDerivedFirst(default));
    }

    [Fact]
    public void Error_Should_MatchTheStructCase_When_AnInterfaceCaseHoldsItBoxed()
    {
        var code = new UnionCode(7);
        ReadUnionOverlapStruct.Error boxed = (IUnionCoded)code;
        ReadUnionOverlapStruct.Error direct = code;
        var projected = ReadUnionOverlapStruct.Result.From(Error<IUnionCoded>(code)).Error;

        Assert.True(boxed is UnionCode boxedMatch && boxedMatch == code);
        Assert.True(boxed is IUnionCoded);
        Assert.True(direct is UnionCode directMatch && directMatch == code);
        Assert.True(direct is IUnionCoded { Id: 7 });
        Assert.True(projected is UnionCode projectedMatch && projectedMatch == code);
        Assert.Equal("code", ClassifyCodeFirst(boxed));
        Assert.Equal("code", ClassifyCodeFirst(direct));
        Assert.Equal("code", ClassifyCodeFirst(projected));
        Assert.Equal("empty", ClassifyCodeFirst(default));
    }

    [Fact]
    public void Error_Should_NotAllocate_When_CreatingAndSwitchingOnAStructCase()
    {
        var id = 0;

        var allocated = Allocations.MeasureSmallestRound(
            () =>
            {
                var expected = id++;
                return CreateAndClassify(expected) == expected;
            },
            iterations: 4096);

        Assert.Equal(0, allocated);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int CreateAndClassify(int id) => Classify(new UnionDenied(id));

    private static int Classify(ReadUnionError.Error error)
        => error switch
        {
            UnionMissing missing => missing.Id,
            UnionDenied denied => denied.Id,
            null => -1
        };

    private static string ClassifyDerivedFirst(ReadUnionOverlap.Error error)
        => error switch
        {
            UnionDerived => "derived",
            UnionBase => "base",
            null => "empty"
        };

    private static string ClassifyCodeFirst(ReadUnionOverlapStruct.Error error)
        => error switch
        {
            UnionCode => "code",
            IUnionCoded => "interface",
            null => "empty"
        };
}

internal sealed record UnionMissing(int Id);

internal readonly record struct UnionDenied(int Id);

[Step]
internal sealed partial record ReadUnionError(int Id)
{
    private Result<int> Execute() => Id == 0 ? Error(new UnionMissing(Id)) : Error(new UnionDenied(Id));
}

internal record UnionBase;

internal sealed record UnionDerived : UnionBase;

internal interface IUnionCoded
{
    int Id { get; }
}

internal readonly record struct UnionCode(int Id) : IUnionCoded;

[Step]
internal sealed partial record ReadUnionOverlap(int Id)
{
    private Result<int> Execute() => Id == 0 ? Error<UnionBase>(new UnionDerived()) : Error(new UnionDerived());
}

[Step]
internal sealed partial record ReadUnionOverlapStruct(int Id)
{
    private Result<int> Execute() => Id == 0 ? Error<IUnionCoded>(new UnionCode(Id)) : Error(new UnionCode(Id));
}
