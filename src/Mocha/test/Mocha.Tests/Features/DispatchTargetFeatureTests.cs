
namespace Mocha.Tests.Features;

public sealed class DispatchTargetFeatureTests
{
    [Fact]
    public void Initialize_Should_ClearTarget_When_TargetIsSet()
    {
        // arrange
        var feature = new DispatchTargetFeature { Target = _ => ValueTask.CompletedTask };

        // act
        feature.Initialize(new object());

        // assert
        Assert.Null(feature.Target);
    }

    [Fact]
    public void Reset_Should_ClearTarget_When_TargetIsSet()
    {
        // arrange
        var feature = new DispatchTargetFeature { Target = _ => ValueTask.CompletedTask };

        // act
        feature.Reset();

        // assert
        Assert.Null(feature.Target);
    }
}
