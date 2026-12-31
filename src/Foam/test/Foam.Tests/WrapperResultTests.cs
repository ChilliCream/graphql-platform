using Foam.Resilience;
using static Foam.Flow;
using static Foam.Tests.WrapperResults.WrapperStepsExtensions;

namespace Foam.Tests.WrapperResults;

/// <summary>
/// A wrapper passed straight to the executor returns the error of its child.
/// </summary>
public sealed class WrapperResultTests
{
    [Theory]
    [InlineData("Factory")]
    [InlineData("Variable")]
    [InlineData("Method")]
    [InlineData("InterfaceOfTheExecutor")]
    [InlineData("Twice")]
    [InlineData("AroundAWrapperWithAnError")]
    [InlineData("InsideAWrapperWithAnError")]
    public async Task ExecuteAsync_Should_ReturnTheErrorOfTheChild_When_AGenericWrapperIsExecuted(string form)
    {
        // arrange
        var journal = new Journal();
        var executor = new StepExecutor(journal);
        IStepExecutor injected = executor;
        var stored = Transaction(InsertRow("taken"));
        var token = TestContext.Current.CancellationToken;

        // act
        Result<Unit> result = form switch
        {
            "Factory" => await executor.ExecuteAsync(Transaction(InsertRow("taken")), token),
            "Variable" => await executor.ExecuteAsync(stored, token),
            "Method" => await executor.ExecuteAsync(InsertRow("taken").Transaction(), token),
            "InterfaceOfTheExecutor" => await injected.ExecuteAsync(Transaction(InsertRow("taken")), token),
            "Twice" => await executor.ExecuteAsync(Transaction(Transaction(InsertRow("taken"))), token),
            "AroundAWrapperWithAnError" => await executor.ExecuteAsync(
                Transaction(NamedTransaction(InsertRow("taken"), "rows")),
                token),
            _ => await executor.ExecuteAsync(NamedTransaction(Transaction(InsertRow("taken")), "rows"), token)
        };

        // assert
        Assert.False(result.IsOk);
        Assert.Equal(typeof(DuplicateRow), result.Error.Type);
        Assert.Equal(new DuplicateRow("taken"), result.Error.Value);
        Assert.Contains("release", journal.Entries);
        Assert.DoesNotContain("commit", journal.Entries);
    }

    [Theory]
    [InlineData("Asynchronous", typeof(NameMissing))]
    [InlineData("Handwritten", typeof(NameMissing))]
    [InlineData("WithAFailureCase", typeof(NameMissing))]
    [InlineData("MapError", typeof(Translated))]
    [InlineData("NonGenericWrapper", typeof(NameMissing))]
    [InlineData("WrapperWithAnError", typeof(BlankName))]
    public async Task ExecuteAsync_Should_ReturnTheErrorOfTheChild_When_TheChildHasAnotherShape(
        string child,
        Type expected)
    {
        // arrange
        var executor = new StepExecutor(new Journal());
        var token = TestContext.Current.CancellationToken;

        // act
        Result<string> result = child switch
        {
            "Asynchronous" => await executor.ExecuteAsync(Transaction(new FindNameLater(2)), token),
            "Handwritten" => await executor.ExecuteAsync(Transaction(new RemoteName()), token),
            "WithAFailureCase" => await executor.ExecuteAsync(Transaction(new FindRemoteName()), token),
            "MapError" => await executor.ExecuteAsync(Transaction(FindName(2).MapError(_ => new Translated())), token),
            "NonGenericWrapper" => await executor.ExecuteAsync(Transaction(InTenant(FindName(2), "north")), token),
            _ => await executor.ExecuteAsync(Transaction(NamedTransaction(FindName(1), "")), token)
        };

        // assert
        Assert.False(result.IsOk);
        Assert.Equal(expected, result.Error.Type);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheErrorOfTheChild_When_TheChildRunsStepsInParallel()
    {
        // act
        Result<(string, string)> result = await new StepExecutor(new Journal()).ExecuteAsync(
            Transaction(WhenAll(FindName(2), FindName(1))),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new NameMissing(2), result.Error.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheTimeout_When_TheChildHasADeadline()
    {
        // act
        Result<Unit> result = await new StepExecutor(new Journal()).ExecuteAsync(
            Transaction(new WaitForever().Timeout(TimeSpan.FromMilliseconds(10))),
            TestContext.Current.CancellationToken);

        // assert
        Assert.IsType<TimedOut>(result.Error.Value);
    }

    [Theory]
    [InlineData("Factory")]
    [InlineData("Twice")]
    [InlineData("GenericHelper")]
    [InlineData("WithAnErrorOfItsOwn")]
    public async Task ExecuteAsync_Should_ReturnTheFailureCase_When_ANonGenericWrapperIsExecuted(string form)
    {
        // arrange
        var executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;

        // act
        var text = form switch
        {
            "Factory" => Describe(await executor.ExecuteAsync(InTenant(FindName(2), "north"), token)),
            "Twice" => Describe(await executor.ExecuteAsync(InTenant(InTenant(FindName(2), "north"), "south"), token)),
            "GenericHelper" => Describe(await ExecuteTypedAsync(executor, InTenant(FindName(2), "north"))),
            _ => Describe(await executor.ExecuteAsync(InNamedTenant(FindName(2), "north"), token))
        };

        // assert
        Assert.Equal("failure NameMissing { Id = 2 }", text);
    }

    [Fact]
    public async Task ExecuteAsync_Should_KeepTheCaseOfTheWrapper_When_TheWrapperOrItsChildReturnsItsError()
    {
        // arrange
        var executor = new StepExecutor();
        var token = TestContext.Current.CancellationToken;

        // act
        var own = await executor.ExecuteAsync(InNamedTenant(FindName(1), ""), token);
        var child = await executor.ExecuteAsync(InNamedTenant(CheckName("").Then(FindName(1)), "north"), token);

        // assert
        Assert.Equal("blank", Describe(own));
        Assert.Equal("blank", Describe(child));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheValue_When_TheChildSucceeds()
    {
        // arrange
        var journal = new Journal();
        var executor = new StepExecutor(journal);
        var token = TestContext.Current.CancellationToken;

        // act
        var row = await executor.ExecuteAsync(Transaction(InsertRow("free")), token);
        var name = await executor.ExecuteAsync(InTenant(FindName(1), "north"), token);

        // assert
        Assert.True(row.IsOk);
        Assert.Equal(["insert free", "commit", "release"], journal.Entries);
        Assert.Equal("Ada", Describe(name));
        Assert.Equal("Ada", name.Value);
        Assert.False(name.TryGetError(out _));
    }

    [Fact]
    public async Task Result_Should_ExposeTheFailure_When_ANonGenericWrapperFails()
    {
        // act
        var result = await new StepExecutor().ExecuteAsync(
            InTenant(FindName(2), "north"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.False(result.IsOk);
        Assert.False(result.TryGetValue(out _));
        Assert.True(result.TryGetError(out var error));
        Assert.True(error is Failure { Value: NameMissing { Id: 2 } });
        Assert.True(result.Error is Failure { Value: NameMissing { Id: 2 } });
        Assert.Equal(new NameMissing(2), result.ToResult().Error.Value);
    }

    [Theory]
    [InlineData("taken", "north", 1, "duplicate taken", "Ada")]
    [InlineData("free", "north", 2, "added", "missing 2")]
    [InlineData("free", "", 2, "added", "blank")]
    public async Task ExecuteAsync_Should_ReturnTypedErrorsOnly_When_ACompositionCallsTheWrapper(
        string row,
        string tenant,
        int id,
        string expectedRow,
        string expectedName)
    {
        // arrange
        var executor = new StepExecutor(new Journal());
        var token = TestContext.Current.CancellationToken;

        // act
        // Without a Failure arm, both switches are complete only while the compositions stay closed.
        var added = await executor.ExecuteAsync(new AddRow(row), token) switch
        {
            Unit => "added",
            DuplicateRow duplicate => $"duplicate {duplicate.Row}"
        };
        var name = await executor.ExecuteAsync(new FindNameInTenant(id, tenant), token) switch
        {
            string value => value,
            NameMissing missing => $"missing {missing.Id}",
            BlankName => "blank"
        };

        // assert
        Assert.Equal(expectedRow, added);
        Assert.Equal(expectedName, name);
    }

    [Fact]
    public async Task Replace_Should_ReturnAnyFailure_When_AWrapperIsReplaced()
    {
        // arrange
        var rows = WrapperSteps.Transaction<Unit>.Replace((_, _) => new(Error(new Translated())));
        var names = WrapperSteps.InNamedTenant.Replace((_, _) => new(Error(new NameMissing(7))));
        var executor = new StepExecutor(new StepRuntime(rows, names));
        var token = TestContext.Current.CancellationToken;

        // act
        var row = await executor.ExecuteAsync((IStep<Unit>)new AddRow("free"), token);
        var name = await executor.ExecuteAsync(new FindNameInTenant(1, "north"), token);

        // assert
        Assert.Equal(new Translated(), row.Error.Value);
        Assert.True(name is NameMissing { Id: 7 });
    }

    private static string Describe(WrapperSteps.InTenant.Result result)
        => result switch
        {
            string name => name,
            Failure failure => $"failure {failure.Value}"
        };

    private static string Describe(WrapperSteps.InNamedTenant.Result result)
        => result switch
        {
            string name => name,
            BlankName => "blank",
            Failure failure => $"failure {failure.Value}"
        };

    private static ValueTask<TResult> ExecuteTypedAsync<T, TResult>(IStepExecutor executor, ITypedStep<T, TResult> step)
        where TResult : IStepResult<TResult, T>
        => executor.ExecuteAsync(step, TestContext.Current.CancellationToken);
}
