using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class PlanParityIdentityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompareAsync_Should_DetectAnEqualCopy_When_TheProbeIdentifiesTheValue(bool failure)
    {
        // arrange
        var expected = new Payload(42);
        var copy = expected with { };
        PlanNode<Request, Payload> node = failure
            ? PlanNode.Fail<Request, Payload>((ref _, _) => Error(expected))
            : PlanNode.Ok<Request, Payload>(expected);
        var plan = new Plan<Request, Payload>(
            node.WithCompiledAsync((ref _, _) => new(failure ? Error(copy) : Ok(copy))));

        // act
        var report = await PlanParity.CompareAsync(
            plan,
            () =>
                new(new Request(), default)
                {
                    ValueIdentity = value => ReferenceEquals(value, expected) ? "probe payload" : null
                });

        // assert
        Assert.Equal(new(failure ? "Failure payload instance" : "Success value instance", null, "probe payload"),
            Assert.Single(report.Differences));
    }

    [Theory]
    [InlineData(false, "Exception.InnerException.Instance")]
    [InlineData(true, "Exception.InnerExceptions[1].Instance")]
    public async Task CompareAsync_Should_DetectAnEqualCopy_When_AWrapperContainsTheWrongException(
        bool aggregate,
        string path)
    {
        // arrange
        var first = new FormatException("first");
        var expected = Wrap(new IOException("same message"));
        var copy = Wrap(new IOException("same message"));
        var node = PlanNode.Ok<Request, Payload>((ref _, _) => throw expected);
        var plan = new Plan<Request, Payload>(node.WithCompiledAsync((ref _, _) => throw copy));

        // act
        var report = await PlanParity.CompareAsync(
            plan,
            () =>
                new(new Request(), default)
                {
                    ExceptionIdentity = error =>
                        ReferenceEquals(error, expected) || ReferenceEquals(error, copy) ? "wrapper" : null
                });

        // assert
        Assert.Equal(path, Assert.Single(report.Differences).Path);

        Exception Wrap(Exception inner) => aggregate
            ? new AggregateException("wrapper", first, inner)
            : new InvalidOperationException("wrapper", inner);
    }

    [Theory]
    [InlineData(false, "Exception.BodyException.Instance")]
    [InlineData(true, "Exception.BodyFailure payload instance")]
    public async Task CompareAsync_Should_DetectAnEqualCopy_When_CleanupRetainsTheWrongBodyOutcome(
        bool failure,
        string path)
    {
        // arrange
        var fault = new FormatException("release");
        var expected = new Payload(42);
        var copy = expected with { };
        var original = MakePlan(expected, new IOException("body"));
        var alternative = MakePlan(copy, new IOException("body"));
        var plan = new Plan<Request, Payload>(
            original.Root.WithCompiledAsync(
                (ref request, context) => context.Runtime.RunAsync(alternative, request, context)));

        // act
        var report = await PlanParity.CompareAsync(
            plan,
            () =>
                new(new Request(), default)
                {
                    ExceptionIdentity = error => error is CleanupException ? "runtime cleanup wrapper" : null,
                    ValueIdentity = value => ReferenceEquals(value, expected) ? "body payload" : null
                });

        // assert
        Assert.Equal(path, Assert.Single(report.Differences).Path);

        Plan<Request, Payload> MakePlan(Payload value, Exception bodyFault)
        {
            PlanNode<Request, Payload> body = failure
                ? PlanNode.Fail<Request, Payload>((ref _, _) => Error(value))
                : PlanNode.Ok<Request, Payload>((ref _, _) => throw bodyFault);
            return new(PlanNode.Finally(body, PlanNode.Ok<Request, Unit>((ref _, _) => throw fault)));
        }
    }

    private sealed record Payload(int Value);

    private sealed class Request : IStep<Payload>
    {
        private static readonly Plan<Request, Payload> s_plan = new(
            PlanNode.LeafAsync<Request, Payload>(static (ref _, context) => Execute(context), CallContract.Empty, []));

        IPlan<Payload> IStep<Payload>.Plan => s_plan;

        private static ValueTask<Result<Payload>> Execute(StepContext context) => throw new NotSupportedException();
    }
}
