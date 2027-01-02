using Foam.TestingFixtures;
using static Foam.Flow;

namespace Foam.Testing.Tests;

public sealed class AssumeTests
{
    private static readonly Document s_document = new(2, "Old");
    private readonly StepExecutor _executor = new();

    [Fact]
    public async Task Assume_Should_KeepTheTypedResult_When_AGroupedStepIsNestedInARecord()
    {
        // arrange
        var step = new GroupedDocuments.Edits.ReadTitle(s_document);

        // act
        var result = await _executor.ExecuteAsync(step.Assume<Writable>(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("Old", result.Value);
    }

    [Theory]
    [InlineData("Launch", "renamed to Launch")]
    [InlineData("Taken", "Taken is taken")]
    public async Task Assume_Should_KeepTheTypedResult_When_AReferencedLeafRuns(string title, string expected)
    {
        // act
        var result = await _executor.ExecuteAsync(
            new Rename(s_document, title).Assume<Writable>().Assume<Active>(),
            TestContext.Current.CancellationToken);

        // assert
        var text = result switch
        {
            Document document => $"renamed to {document.Title}",
            TitleTaken taken => $"{taken.Title} is taken"
        };
        Assert.Equal(expected, text);
    }

    [Theory]
    [InlineData(2, "Old")]
    [InlineData(-1, "-1 is missing")]
    public async Task Assume_Should_KeepTheTypedResult_When_ALeafOfTheTestProjectRuns(int id, string expected)
    {
        // act
        var result = await _executor.ExecuteAsync(
            new PublishDocument(s_document with { Id = id }).Assume<Active>().Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        var text = result switch
        {
            string title => title,
            Missing missing => $"{missing.Id} is missing"
        };
        Assert.Equal(expected, text);
    }

    [Fact]
    public async Task Assume_Should_CoverTheInputsOfTheStep_When_ACompositionRuns()
    {
        // act
        var referenced = await _executor.ExecuteAsync(
            new RenameTwice(s_document, "New").Assume<Writable>().Assume<Active>(),
            TestContext.Current.CancellationToken);
        var local = await _executor.ExecuteAsync(
            new PublishRenamed(s_document, "New").Assume<Writable>().Assume<Active>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("New", referenced.Value.Title);
        Assert.Equal("Old", local.Value);
    }

    [Fact]
    public async Task Assume_Should_CoverAllInputs_When_TwoInputsHaveTheSameCondition()
    {
        // arrange
        var other = new Document(3, "Other");

        // act
        var referenced = await _executor.ExecuteAsync(
            new CopyTitle(s_document, other).Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var local = await _executor.ExecuteAsync(
            new JoinTitles(s_document, other).Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Document(3, "Old"), referenced.Value);
        Assert.Equal("Old, Other", local.Value);
    }

    [Fact]
    public async Task Assume_Should_WorkInsideOfProvide_When_TheRecordRequiresAScope()
    {
        // act
        var referenced = await _executor.ExecuteAsync(
            Provide(new WriteAudit("start").Assume<AuditScope>(), new AuditScope()),
            TestContext.Current.CancellationToken);
        var local = await _executor.ExecuteAsync(
            Provide(new SignAudit().Assume<AuditScope>(), new AuditScope()),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("audit: start", referenced.Value);
        Assert.Equal("signed", local.Value);
    }

    [Fact]
    public async Task Assume_Should_KeepTheTypeArguments_When_TheStepIsGeneric()
    {
        // act
        var number = await _executor.ExecuteAsync(
            Conditions.Echo(5).Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var nothing = await _executor.ExecuteAsync(
            Conditions.Echo<string?>(null).Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var text = await _executor.ExecuteAsync(
            Conditions.Echo("text").Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var pair = await _executor.ExecuteAsync(
            Conditions.Echo((Left: 1, Right: 2)).Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(5, number.Value);
        Assert.Null(nothing.Value);
        Assert.Equal(4, text.Value.Length);
        Assert.Equal(2, pair.Value.Right);
    }

    [Fact]
    public async Task Assume_Should_TakeTheConditionOfTheCall_When_ATypeParameterNamesIt()
    {
        // act
        var referenced = await _executor.ExecuteAsync(
            new UseChecked<int, Active>(6).Assume<Active>(),
            TestContext.Current.CancellationToken);
        var local = await _executor.ExecuteAsync(
            new UseProven<string, Writable>("proven").Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(6, referenced.Value);
        Assert.Equal("proven", local.Value);
    }

    [Fact]
    public async Task Assume_Should_WorkOnBothSteps_When_AWrapperHasAGuardedChild()
    {
        // act
        var referenced = await _executor.ExecuteAsync(
            Conditions
                .Guard(new Rename(s_document, "Child").Assume<Writable>().Assume<Active>(), s_document)
                .Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var local = await _executor.ExecuteAsync(
            new WhileWritable<string>(
                new PublishDocument(s_document).Assume<Writable>().Assume<Active>(),
                s_document).Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("Child", referenced.Value.Title);
        Assert.Equal("Old", local.Value);
    }

    // C# infers the type argument of a wrapper from code that does not exist yet when Foam generates the method.
    [Fact]
    public async Task Assume_Should_WorkOnAReferencedWrapper_When_TheCallWritesTheTypeArgument()
    {
        // arrange
        var stored = Conditions.Echo(1L).Assume<Writable>();

        // act
        var local = await _executor.ExecuteAsync(
            Conditions.Guard<int>(Reads.ReadNumber(7), s_document).Assume<Writable>(),
            TestContext.Current.CancellationToken);
        var variable = await _executor.ExecuteAsync(
            Conditions.Guard<long>(stored, s_document).Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(7, local.Value);
        Assert.Equal(1L, variable.Value);
    }

    [Fact]
    public async Task Assume_Should_BindToTheStep_When_ATestCreatesTheRecordInALambda()
    {
        // act
        var titles = await Task.WhenAll(
            new[] { "First", "Second" }.Select(async title =>
            {
                var result = await _executor.ExecuteAsync(
                    new Rename(s_document, title).Assume<Writable>().Assume<Active>(),
                    TestContext.Current.CancellationToken);
                return result.Value.Title;
            }));

        // assert
        Assert.Equal(["First", "Second"], titles);
    }

    [Fact]
    public async Task Assume_Should_BindToAnInternalStep_When_TheTestProjectSeesIt()
    {
        // act
        var result = await _executor.ExecuteAsync(
            new Archive(s_document).Assume<Writable>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, result.Value);
    }

    [Fact]
    public async Task Assume_Should_LeaveNoTraceInTheLog_When_AStepRuns()
    {
        // arrange
        var log = new CallLog();
        var executor = new StepExecutor(new StepRuntime(log));

        // act
        await executor.ExecuteAsync(
            new Rename(s_document, "New").Assume<Writable>().Assume<Active>(),
            TestContext.Current.CancellationToken);
        await executor.ExecuteAsync(
            new PublishDocument(s_document).Assume<Writable>().Assume<Active>(),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([new Rename(s_document, "New"), new PublishDocument(s_document)], log.Calls);
    }
}
