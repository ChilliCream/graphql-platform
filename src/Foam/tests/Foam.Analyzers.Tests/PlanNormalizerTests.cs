using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Tests;

public sealed class PlanNormalizerTests
{
    [Fact]
    public void Normalize_Should_MakeACallWithAChildAWrapper_When_AnalysisKeptTheAuthoredKind()
    {
        // arrange
        var child = Call("Read");
        var call = Call("Guarded", child);

        // act
        var normalized = PlanNormalizer.Normalize(call);

        // assert
        Assert.Equal(PlanOperationKind.Wrapper, normalized.FlowKind);
        Assert.Equal("Guarded", normalized.FlowName);
        Assert.Same(child, Assert.Single(normalized.FlowChildren));
    }

    [Fact]
    public void Normalize_Should_MakeEveryWrapperOfTheChainOne_When_AWrapperHoldsAWrapper()
    {
        // arrange
        var inner = Call("Retry", Call("Read"));
        var outer = Call("Guarded", inner);

        // act
        var normalized = PlanNormalizer.Normalize(outer);

        // assert
        Assert.Equal(PlanOperationKind.Wrapper, normalized.FlowKind);
        var middle = Assert.Single(normalized.FlowChildren);
        Assert.Equal(PlanOperationKind.Wrapper, middle.FlowKind);
        Assert.Equal(PlanOperationKind.Call, Assert.Single(middle.FlowChildren).FlowKind);
    }

    [Fact]
    public void Normalize_Should_ReturnTheSameTree_When_NoCallHasAChild()
    {
        // arrange
        var first = Call("Read");
        var second = new VariableOperationInfo(default, new("value")) { FlowKind = PlanOperationKind.Variable };
        var root = new SequenceOperationInfo(default)
        {
            FlowKind = PlanOperationKind.Sequence,
            FlowChildren = new([first, second])
        };

        // act
        var normalized = PlanNormalizer.Normalize(root);

        // assert
        Assert.Same(root, normalized);
    }

    [Fact]
    public void Normalize_Should_KeepTheSiblings_When_AWrapperIsBelowASequence()
    {
        // arrange
        var plain = Call("Read");
        var wrapped = Call("Guarded", Call("Load"));
        var root = new SequenceOperationInfo(default)
        {
            FlowKind = PlanOperationKind.Sequence,
            FlowChildren = new([plain, wrapped])
        };

        // act
        var normalized = PlanNormalizer.Normalize(root);

        // assert
        Assert.Equal(PlanOperationKind.Sequence, normalized.FlowKind);
        Assert.Same(plain, normalized.FlowChildren[0]);
        Assert.Equal(PlanOperationKind.Wrapper, normalized.FlowChildren[1].FlowKind);
    }

    private static PlanOperationInfo Call(string name, params PlanOperationInfo[] children)
        => new CallOperationInfo(default, name, default, 0)
        {
            FlowKind = PlanOperationKind.Call,
            FlowName = name,
            FlowChildren = new(children)
        };
}
