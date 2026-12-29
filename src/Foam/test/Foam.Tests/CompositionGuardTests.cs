using static Foam.Flow;

namespace Foam.Tests;

public sealed class CompositionGuardTests
{
    [Fact]
    public void Then_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, IStep<int>> next = value => Ok(value);
        Func<int, Result<Unit>> check = _ => Ok();

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Then(next));
        Assert.Throws<ArgumentNullException>("source", () => missing.Then(step));
        Assert.Throws<ArgumentNullException>("source", () => missing.Then(check));
        Assert.Throws<ArgumentNullException>("next", () => step.Then((Func<int, IStep<int>>)null!));
        Assert.Throws<ArgumentNullException>("next", () => step.Then((IStep<int>)null!));
        Assert.Throws<ArgumentNullException>("check", () => step.Then((Func<int, Result<Unit>>)null!));
    }

    [Fact]
    public void Do_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, IStep<int>> next = value => Ok(value);
        Func<int, Result<Unit>> check = _ => Ok();

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Do(next));
        Assert.Throws<ArgumentNullException>("source", () => missing.Do(step));
        Assert.Throws<ArgumentNullException>("source", () => missing.Do(check));
        Assert.Throws<ArgumentNullException>("next", () => step.Do((Func<int, IStep<int>>)null!));
        Assert.Throws<ArgumentNullException>("work", () => step.Do((IStep<int>)null!));
        Assert.Throws<ArgumentNullException>("check", () => step.Do((Func<int, Result<Unit>>)null!));
    }

    [Fact]
    public void OrElse_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<object, object> next = _ => Ok(1);

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.OrElse(next));
        Assert.Throws<ArgumentNullException>("source", () => missing.OrElse(step));
        Assert.Throws<ArgumentNullException>("handler", () => step.OrElse((Func<object, object>)null!));
        Assert.Throws<ArgumentNullException>("fallback", () => step.OrElse((IStep<int>)null!));
    }

    [Fact]
    public void Map_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, int> project = value => value;

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Map(project));
        Assert.Throws<ArgumentNullException>("map", () => step.Map((Func<int, int>)null!));
    }

    [Fact]
    public void MapError_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<object, object> project = error => error;

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.MapError(project));
        Assert.Throws<ArgumentNullException>("selector", () => step.MapError(null!));
    }

    [Fact]
    public void IfNull_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<string?> missingReference = null!;
        IStep<int?> missingValue = null!;
        IStep<string?> reference = Ok<string?>("value");
        IStep<int?> value = Ok<int?>(1);

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missingReference.IfNull(() => Error(0)));
        Assert.Throws<ArgumentNullException>("source", () => missingValue.IfNull(() => Error(0)));
        Assert.Throws<ArgumentNullException>("failure", () => reference.IfNull(null!));
        Assert.Throws<ArgumentNullException>("failure", () => value.IfNull(null!));
    }

    [Fact]
    public void Select_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, int> project = value => value;

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Select(project));
        Assert.Throws<ArgumentNullException>("project", () => step.Select((Func<int, int>)null!));
        Assert.Throws<ArgumentNullException>("next", () => step.Select((Func<int, IStep<int>>)null!));
    }

    [Fact]
    public void SelectMany_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, IStep<int>> next = value => Ok(value);
        Func<int, int, int> combine = (left, right) => left + right;

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.SelectMany(next, combine));
        Assert.Throws<ArgumentNullException>("bind", () => step.SelectMany(null!, combine));
        Assert.Throws<ArgumentNullException>("project", () => step.SelectMany(next, (Func<int, int, int>)null!));
        Assert.Throws<ArgumentNullException>("next", () => step.SelectMany(next, (Func<int, int, IStep<int>>)null!));
    }

    [Fact]
    public void Where_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);
        Func<int, IStep<Unit>> predicate = _ => Ok();

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Where(predicate));
        Assert.Throws<ArgumentNullException>("check", () => step.Where(null!));
    }

    [Fact]
    public void Finally_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);

        // act and assert
        Assert.Throws<ArgumentNullException>("source", () => missing.Finally(Ok()));
        Assert.Throws<ArgumentNullException>("cleanup", () => step.Finally(null!));
    }

    [Fact]
    public void Provide_Should_RejectArguments_When_Null()
    {
        // arrange
        IStep<int> missing = null!;
        IStep<int> step = Ok(1);

        // act and assert
        Assert.Throws<ArgumentNullException>("child", () => Provide(missing, "resource"));
        Assert.Throws<ArgumentNullException>("resource", () => Provide<int, string>(step, null!));
        Assert.Throws<ArgumentNullException>("child", () => Provide(missing, CancellationToken.None, () => Error(0)));
        Assert.Throws<ArgumentNullException>("onCancellation", () => Provide(step, CancellationToken.None, null!));
    }

    [Fact]
    public void When_Should_RejectTheAction_When_NullEvenIfSkipped()
    {
        // arrange
        IStep<Unit> action = null!;

        // act and assert
        Assert.Throws<ArgumentNullException>("action", () => Flow.When(false, action));
    }

    [Fact]
    public void Fail_Should_RejectTheError_When_Null()
    {
        // arrange
        string error = null!;

        // act and assert
        Assert.Throws<ArgumentNullException>("error", () => Error(error));
    }
}
