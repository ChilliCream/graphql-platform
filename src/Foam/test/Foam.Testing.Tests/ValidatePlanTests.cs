using Foam.Tests;

namespace Foam.Testing.Tests;

public sealed class ValidatePlanTests
{
    [Fact]
    public async Task RunAsync_Should_AllocateOnlyForTheWalk_When_ASynchronousPlanSucceeds()
    {
        // arrange
        var group = Group(
            PlanNode.Ok<Request, int>(static (ref request, _) => request.Value),
            PlanNode.Ok<Request, string>("b"));
        var plan = new Plan<Request, (int, string)>(group);
        var request = new Request(1);

        // act
        var result = await PlanNode.RunAsync(plan.Root, request);
        var bytes = Allocations.MeasureSmallestRound(
            () => PlanNode.RunAsync(plan.Root, request).Result.IsOk,
            iterations: 1000);

        // assert
        Assert.True(plan.Root.IsSynchronous);
        Assert.Equal((1, "b"), result.Value);
        // The walk shares its root and its values between the frames of its operators.
        Assert.Equal(72_000, bytes);
    }

    [Fact]
    public async Task Run_Should_CollectTheErrorsInWrittenOrder_When_BranchesOfASynchronousPlanFail()
    {
        // arrange
        var group = Group(
            PlanNode.Fail<Request, int>(static (ref _, _) => Flow.Error("first")),
            PlanNode.Fail<Request, string>(static (ref _, _) => Flow.Error("second")));
        var request = new Request(1);

        // act
        var result = await PlanNode.RunAsync(group, request);

        // assert
        Assert.Equal(new ValidationFailed(["first", "second"]), result.Error.Value);
        Assert.Equal(typeof(ValidationFailed), result.Error.Type);
    }

    [Fact]
    public async Task Run_Should_CheckCancellationBeforeTheNextBranch_When_APreviousBranchFailed()
    {
        // arrange
        using var source = new CancellationTokenSource();
        var later = 0;
        var group = Group(
            PlanNode.Fail<Request, int>(
                (ref _, _) =>
                {
                    source.Cancel();
                    return Flow.Error("first");
                }),
            PlanNode.Ok<Request, string>((ref _, _) => (++later).ToString()));
        var request = new Request(1);

        // act
        var error = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            PlanNode
                .RunAsync(group, request, StepRuntime.Default.CreateContext(cancellationToken: source.Token))
                .AsTask()
        );

        // assert
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, later);
    }

    [Fact]
    public async Task Visit_Should_KeepTheNode_When_TheVisitorChangesNothing()
    {
        // arrange
        var group = Group(PlanNode.Ok<Request, int>(1), PlanNode.Ok<Request, string>("b"));

        // act
        var visited = new IdentityVisitor().Visit(group);

        // assert
        Assert.Same(group, visited);
        Assert.Equal((1, "b"), (await PlanNode.RunAsync(group, new Request(0))).Value);
    }

    [Fact]
    public async Task Visit_Should_ReachEveryBranchAndKeepTheLocation_When_TheVisitorReplacesALeaf()
    {
        // arrange
        var location = new SourceLocation("Validate.cs", 3, 5);
        var leaf = PlanNode.Ok<Unit, int>(1);
        var group = PlanNode.Validate(
            [
                PlanNode.ValidateBranch<Unit, (int, int), int>(
                    leaf,
                    static (ref values, value) => values.Item1 = value),
                PlanNode.ValidateBranch<Unit, (int, int), int>(leaf, static (ref values, value) => values.Item2 = value)
            ],
            location);

        // act
        var rewritten = Assert.IsType<ValidateNode<Unit, (int, int)>>(new ReplaceOne().Visit(group));

        // assert
        Assert.Equal(location, rewritten.Location);
        Assert.Equal((2, 2), (await PlanNode.RunAsync(rewritten, default)).Value);
        Assert.Equal((1, 1), (await PlanNode.RunAsync(group, default)).Value);
    }

    [Fact]
    public void Validate_Should_Throw_When_ThereIsNoBranch()
    {
        // act
        var error = Assert.Throws<ArgumentException>(() => PlanNode.Validate<Request, (int, string)>([]));

        // assert
        Assert.Equal("branches", error.ParamName);
    }

    [Fact]
    public void Update_Should_Throw_When_TheNumberOfBranchesDiffers()
    {
        // arrange
        var group = Group(PlanNode.Ok<Request, int>(1), PlanNode.Ok<Request, string>("b"));

        // act
        var unchanged = group.Update([.. group.Branches]);
        var error = Assert.Throws<ArgumentException>(() => group.Update([group.Branches[0]]));

        // assert
        Assert.Same(group, unchanged);
        Assert.Equal("branches", error.ParamName);
    }

    [Fact]
    public void Plan_Should_FindAnUnboundRead_When_ItIsInTheLastBranch()
    {
        // arrange
        var unbound = PlanNode.Parameter<string>("unbound");
        var group = Group(
            PlanNode.Ok<Request, int>(1),
            PlanNode.Ok<Request, string>((ref _, scope) => scope.Get(unbound), parametersRead: [unbound]));

        // act
        var error = Assert.Throws<InvalidOperationException>(() => new Plan<Request, (int, string)>(group));

        // assert
        Assert.Equal("FOAM920", error.Data["foam.code"]);
        Assert.Contains("'unbound'", error.Message);
    }

    [Fact]
    public void ToText_Should_PrintValidateWithItsBodies()
    {
        // arrange
        var plan = new Plan<Request, (int, string)>(
            Group(PlanNode.Ok<Request, int>(1), PlanNode.Fail<Request, string>(static (ref _, _) => Flow.Error("b"))));

        // act
        var text = plan.ToText();

        // assert
        Assert.Equal("Validate\n  Ok\n  Fail\n", text);
    }

    [Fact]
    public async Task ReplaceAsync_Should_ResumeTheGroup_When_ABranchOfAGeneratedValidateWaits()
    {
        // arrange
        var release = new TaskCompletionSource();
        var plan =
            ValidateNumbers.Plan.ReplaceAsync<Reads.ReadNumber, ReadLater, int>(step =>
                new(new TaskCompletionSource(), ReadAfterReleaseAsync(step.Id))
            );
        var request = new ValidateNumbers(7);

        // act
        var original = await StepRuntime.Default.ExecuteAsync(ValidateNumbers.Plan, request, default);
        var pending = StepRuntime.Default.ExecuteAsync(plan, request, default).AsTask();
        var wasPending = !pending.IsCompleted;
        release.SetResult();
        var result = await pending.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // assert
        Assert.True(wasPending);
        Assert.False(plan.Root.IsSynchronous);
        Assert.Equal(original.Value, result.Value);

        async Task<int> ReadAfterReleaseAsync(int id)
        {
            await release.Task;
            return id;
        }
    }

    private static ValidateNode<Request, (int, string)> Group(
        PlanNode<Request, int> first,
        PlanNode<Request, string> second)
        => PlanNode.Validate([
            PlanNode.ValidateBranch<Request, (int, string), int>(
                first,
                static (ref values, value) => values.Item1 = value),
            PlanNode.ValidateBranch<Request, (int, string), string>(
                second,
                static (ref values, value) => values.Item2 = value)
        ]);

    private sealed class IdentityVisitor : PlanVisitor;

    private sealed class ReplaceOne : PlanVisitor
    {
        protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
            => node is OkNode<Unit, int> ? PlanNode.Ok<Unit, int>(2) : base.VisitOk(node);
    }

    private sealed record Request(int Value) : IStep<(int, string)>
    {
        IPlan<(int, string)> IStep<(int, string)>.Plan => throw new NotSupportedException();
    }
}
