using static Foam.Flow;
using static Foam.Tests.TypedResults.Steps;

namespace Foam.Tests.TypedResults;

public sealed class TypedResultTests
{
    [Theory]
    [InlineData(1, "Draft")]
    [InlineData(2, "missing 2")]
    [InlineData(-1, "denied")]
    public async Task ExecuteAsync_Should_ExposeValueAndErrorsInAFlatSwitch(int id, string expected)
    {
        IStepExecutor executor = new StepExecutor();
        var result = await executor.ExecuteAsync(GetProject(id), TestContext.Current.CancellationToken);

        var text = result switch
        {
            Project project => project.Name,
            Missing missing => $"missing {missing.Id}",
            Denied => "denied"
        };

        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotRequireANullArm_When_TheValueIsNotNullable()
    {
        IStepExecutor executor = new StepExecutor();
        var texts = new List<string>();

        foreach (var id in new[] { 1, 2, -1 })
        {
            var result = await executor.ExecuteAsync(GetProject(id), TestContext.Current.CancellationToken);
            texts.Add(
                result switch
                {
                    Project project => project.Name,
                    Missing missing => $"missing {missing.Id}",
                    Denied => "denied"
                });
        }

        Assert.Equal(["Draft", "missing 2", "denied"], texts);
    }

    [Fact]
    public async Task Result_Should_ReadOnlyTheActiveOutcome()
    {
        IStepExecutor executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;
        GetProject.Result success = await executor.ExecuteAsync(GetProject(1), token);
        GetProject.Result failure = await executor.ExecuteAsync(GetProject(2), token);

        Assert.True(success.IsOk);
        Assert.Equal(new Project("Draft"), success.Value);
        Assert.True(success.TryGetValue(out var value));
        Assert.Same(success.Value, value);
        Assert.False(success.TryGetError(out var noError));
        Assert.Equal(default, noError);
        Assert.Equal(default, success.Error);

        Assert.False(failure.IsOk);
        var exception = Assert.Throws<InvalidOperationException>(() => failure.Value);
        Assert.Equal("The step failed. Read Error, or check IsOk first.", exception.Message);
        Assert.False(failure.TryGetValue(out var noValue));
        Assert.Null(noValue);
        Assert.True(failure.TryGetError(out var error));
        Assert.True(error is Missing { Id: 2 });
        Assert.True(failure.Error is Missing { Id: 2 });
    }

    [Fact]
    public void Result_Should_ConvertFromTheValueAndEachError()
    {
        GetProject.Result success = new Project("Draft");
        GetProject.Result missing = new Missing(7);
        GetProject.Result denied = new Denied();

        Assert.True(success is Project { Name: "Draft" });
        Assert.True(missing is Missing { Id: 7 });
        Assert.True(denied is Denied);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnASingleCaseForAStepThatCannotFail()
    {
        IStepExecutor executor = new StepExecutor();
        ReadNumber.Result result = await executor.ExecuteAsync(ReadNumber(), TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(42, value);
        Assert.Equal(
            42,
            result switch
            {
                int number => number
            });
    }

    [Theory]
    [InlineData(1, "Draft")]
    [InlineData(2, "missing 2")]
    [InlineData(-1, "denied")]
    [InlineData(0, "offline")]
    public async Task ExecuteAsync_Should_ExposeFailureAlongsideKnownCasesWhenErrorsAreOpen(int id, string expected)
    {
        IStepExecutor executor = new StepExecutor();
        var result = await executor.ExecuteAsync(ReadOpenProject(id), TestContext.Current.CancellationToken);

        var text = result switch
        {
            Project project => project.Name,
            Missing missing => $"missing {missing.Id}",
            Denied => "denied",
            Failure failure => Assert.IsType<string>(failure.Value)
        };

        Assert.Equal(expected, text);
        if (id == 0)
        {
            Assert.True(result.TryGetError(out var error));
            Assert.True(error is Failure { Value: "offline" });
        }
    }

    [Theory]
    [InlineData(null, "no number")]
    [InlineData(7, "7")]
    public async Task ExecuteAsync_Should_MatchNullAsNoUnionValueWithoutLosingSuccess(int? number, string expected)
    {
        IStepExecutor executor = new StepExecutor();
        var result = await executor.ExecuteAsync(ReadNullableNumber(number), TestContext.Current.CancellationToken);

        Assert.True(result.IsOk);
        Assert.True(result.TryGetValue(out var value));
        Assert.Equal(number, value);
        Assert.Equal(number, result.Value);
        Assert.Equal(
            expected,
            result switch
            {
                int count => count.ToString(),
                null => "no number"
            });
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheBoundCase_When_ADerivedTypeFailsARuntimeTagBound()
    {
        IStepExecutor executor = new StepExecutor();
        var payload = new MappedErrorDerived();
        var result = await executor.ExecuteAsync(
            new MapErrorTypedArm(static () => false, payload),
            TestContext.Current.CancellationToken);

        var text = result switch
        {
            int => "value",
            MappedErrorBase error => ReferenceEquals(payload, error) ? nameof(MappedErrorDerived) : "other"
        };

        Assert.Equal(nameof(MappedErrorDerived), text);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheBoundCase_When_AnOpenStepFailsARuntimeTagBound()
    {
        IStepExecutor executor = new StepExecutor();
        ValueType box = new PlainHandlerCode(2);
        var result = await executor.ExecuteAsync(
            new PlainHandlerStructToValueType(box),
            TestContext.Current.CancellationToken);

        Assert.True(result.TryGetError(out _));
        Assert.True(result is ValueType);
        Assert.False(result is Failure);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheUntypedResultAfterMap()
    {
        IStepExecutor executor = new StepExecutor();
        Result<string> result = await executor.ExecuteAsync(
            GetProject(1).Map(project => project.Name),
            TestContext.Current.CancellationToken);

        Assert.Equal("Draft", result.Value);
    }
}

internal sealed record Project(string Name);

internal sealed record Missing(int Id);

internal readonly record struct Denied;

[Step]
internal sealed partial record GetProject(int Id)
{
    private Result<Project> Execute()
        => Id switch
        {
            1 => Ok(new Project("Draft")),
            < 0 => Error(new Denied()),
            _ => Error(new Missing(Id))
        };
}

[Step]
internal sealed partial record ReadNumber
{
    private int Execute() => 42;
}

[Step]
internal sealed partial record ReadNullableNumber(int? Number)
{
    private int? Execute() => Number;
}

[Step]
internal sealed partial record ReadOpenProject(int Id)
{
    private IStep<Project> Execute() => Id == 0 ? new RemoteProject() : GetProject(Id);
}

internal sealed class RemoteProject : IStep<Project>
{
    private static readonly Plan<RemoteProject, Project> s_plan = new(
        PlanNode.LeafAsync<RemoteProject, Project>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<Project> IStep<Project>.Plan => s_plan;

    private ValueTask<Result<Project>> Execute(StepContext context) => new(Error("offline"));
}
