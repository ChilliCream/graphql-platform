namespace Foam.Testing.Tests;

public sealed class PlanTextTests
{
    [Fact]
    public void ToText_Should_PrintTheLinkedTree_When_APlanContainsACompositionCall()
    {
        // arrange
        var plan = new Plan<ReadTwice, int>(
            PlanNode.Call<ReadTwice, Lookup, int>(
                static (ref request, _) => new(request.Id),
                static () =>
                    PlanNode.CallAsync<Lookup, Reads.ReadNumber, int>(
                        static (ref request, _) => new(request.Id),
                        location: new("/checkout/Lookup.cs", 10, 1))));

        // act
        var text = plan.ToText();

        // assert
        Assert.Equal("Call Foam.Testing.Tests.Lookup\n  Call Foam.Testing.Tests.Reads+ReadNumber\n", text);
    }

    [Fact]
    public void ToText_Should_MarkOnlyTheNodesWithMethods_When_APlanHasCompiledAndWalkedNodes()
    {
        // arrange
        var child = PlanNode
            .Ok<Lookup, int>(1)
            .WithCompiledAsync(
                static (ref _, context) =>
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return new(Flow.Ok(1));
                });
        var call = PlanNode
            .Call<ReadTwice, Lookup, int>(static (ref request, _) => new(request.Id), child)
            .WithCompiledAsync(
                static (ref _, context) =>
                {
                    context.CancellationToken.ThrowIfCancellationRequested();
                    return new(Flow.Ok(1));
                });
        var plan = new Plan<ReadTwice, int>(PlanNode.Ok(call));

        // act
        var text = plan.ToText();
        var stripped = plan.WithoutCompiledMethods().ToText();

        // assert
        Assert.Equal("Ok\n  Call Foam.Testing.Tests.Lookup (compiled)\n    Ok (compiled)\n", text);
        Assert.Equal("Ok\n  Call Foam.Testing.Tests.Lookup\n    Ok\n", stripped);
    }

    [Fact]
    public void ToText_Should_MarkRecursiveLinks_When_APlanLinksBackToItself()
    {
        // arrange
        PlanNode<ReadTwice, int>? root = null;
        root = PlanNode.Call<ReadTwice, ReadTwice, int>(
            static (ref request, _) => request, () => root!);
        var plan = new Plan<ReadTwice, int>(root);

        // act
        var text = plan.ToText();

        // assert
        Assert.Equal("Call Foam.Testing.Tests.ReadTwice\n  (recursive link)\n", text);
    }
}
