using Foam.Resilience;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public void Explain_Should_ShowProducedValuesBesideNamedReads_When_WhenAllReadsEarlierValues()
    {
        // arrange
        var plan = WhenAllWithInputs.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            WhenAllWithInputs(int Id)
              returns: int
              can fail with: Busy

              a = ValueSteps.Compute
              b = ValueSteps.Compute
              at the same time
                ValueSteps.Compute (uses a)
                ValueSteps.Compute (uses b)
              ValueSteps.Hold (uses a, the results above)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowProducedValues_When_WhenAllDoesNotReadEarlierValues()
    {
        // arrange
        var plan = WhenAllWithoutInputs.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            WhenAllWithoutInputs()
              returns: int
              can fail with: Busy

              at the same time
                ValueSteps.Compute
                ValueSteps.Compute
              ValueSteps.Hold (uses the results above)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowProducedValuesBesideNamedReads_When_ValidateReadsEarlierValues()
    {
        // arrange
        var plan = ValidateWithInputs.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ValidateWithInputs(int Id)
              returns: int
              can fail with: Busy, ValidationFailed

              a = ValueSteps.Compute
              b = ValueSteps.Compute
              all of these, collecting their errors
                ValueSteps.Hold (uses a)
                  can fail with: Busy
                ValueSteps.Hold (uses b)
                  can fail with: Busy
              ValueSteps.Hold (uses a, the results above)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowProducedValues_When_ValidateDoesNotReadEarlierValues()
    {
        // arrange
        var plan = ValidateWithoutInputs.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ValidateWithoutInputs()
              returns: int
              can fail with: Busy, ValidationFailed

              all of these, collecting their errors
                ValueSteps.Hold
                  can fail with: Busy
                ValueSteps.Hold
                  can fail with: Busy
              ValueSteps.Hold (uses the results above)
                can fail with: Busy
            """,
            text);
    }

    [Fact]
    public void Explain_Should_QualifyBothStepNames_When_TheirShortNamesCollide()
    {
        // arrange
        var plan = LoadBoth.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            LoadBoth(int Id, bool FolderFirst)
              returns: int
              can fail with: Busy

              if
                a = Foam.Tests.PlanExplanation.Folders.Load
                  steps:
                    ValueSteps.Compute
                b = Foam.Tests.PlanExplanation.Files.Load (uses a)
                  can fail with: Busy
                  steps:
                    ValueSteps.Hold
                      can fail with: Busy
                Foam.Tests.PlanExplanation.Folders.Load (uses b)
                  steps: see above
              else
                a = Foam.Tests.PlanExplanation.Files.Load
                  can fail with: Busy
                  steps: see above
                Foam.Tests.PlanExplanation.Folders.Load (uses a)
                  steps: see above
            """,
            text);
    }

    [Fact]
    public void Explain_Should_QualifyTypeArgumentsAndInputs_When_GenericCallsUseDifferentTypesWithOneName()
    {
        // arrange
        var plan = KeepBoth.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            KeepBoth(Foam.Tests.PlanExplanation.Files.Kind Input)
              returns: Foam.Tests.PlanExplanation.Files.Kind

              kind = ValueSteps.Keep<Foam.Tests.PlanExplanation.Folders.Kind>
              ValueSteps.Keep<Foam.Tests.PlanExplanation.Files.Kind>
            """,
            text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explain_Should_QualifyBothErrorsAndConditions_When_TheirShortNamesCollide(bool grouped)
    {
        // arrange
        var root = grouped ? "ConfirmBothGrouped" : "ConfirmBoth";
        var folder = grouped ? "Foam.Tests.PlanExplanation.Folders.Checks.ConfirmFolder" : "ConfirmFolder";
        var file = grouped ? "Foam.Tests.PlanExplanation.Files.Checks.ConfirmFile" : "ConfirmFile";
        const string errors =
            "Foam.Tests.PlanExplanation.Files.Full, " + "Foam.Tests.PlanExplanation.Folders.Full, ProjectNotFound";

        // act
        var text = grouped ? ConfirmBothGrouped.Plan.Explain() : ConfirmBoth.Plan.Explain();

        // assert
        Assert.Equal(
            $$"""
            {{root}}(int Id)
              returns: Project
              can fail with: {{errors}}

              item = GetProjectById
                can fail with: ProjectNotFound
                services: ProjectStore
              {{folder}} (uses item)
                establishes: Foam.Tests.PlanExplanation.Folders.Writable on Item
                can fail with: Foam.Tests.PlanExplanation.Folders.Full
                steps:
                  if
                    continue
                  else
                    fail
              {{file}} (uses item)
                establishes: Foam.Tests.PlanExplanation.Files.Writable on Item
                can fail with: Foam.Tests.PlanExplanation.Files.Full
                steps:
                  if
                    continue
                  else
                    fail
              ProjectCalls.Move (uses item)
                requires: Foam.Tests.PlanExplanation.Folders.Writable on Folder
                requires: Foam.Tests.PlanExplanation.Files.Writable on File
            """,
            text);
    }

    [Fact]
    public void Explain_Should_KeepTheAuthoredHeader_When_ARewriteChangesTheBody()
    {
        // arrange
        var original = RenameProject.Plan;
        var plan = original.Replace(
            original.Root,
            PlanNode.Ok<RenameProject, Project>(new Project(0, "Preview", false)));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RenameProject(int Id, string Name)
              returns: Project
              can fail with: AccessDenied, ProjectNotFound

              return a constant Project
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_ReportTheWrappedErrorsAndDispatch_When_AWrapperIsTheRoot()
    {
        // arrange
        var plan = Retry<int, Busy>.Plan;
        var child = ValueSteps.Hold(-1);
        var step = new Retry<int, Busy>(child, new RetryOn<Busy>(Schedule.Recurs(1)));
        var log = new Foam.Testing.CallLog();
        var executor = new StepExecutor(new StepRuntime(log));

        // act
        var text = plan.Explain();
        var result = await executor.ExecuteAsync((IStep<int>)step, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(typeof(Busy), result.Error.Type);
        Assert.Equal<IStep>([step, child, child], log.Calls);
        Assert.Equal(
            """
            Retry<int, Busy>(IStep<int> Next, RetryOn<Busy> When)
              returns: int
              can fail with: errors of the wrapped step
              run the wrapped step
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ListBothDeferredChildren_When_AHandwrittenCallReadsBoth()
    {
        // arrange
        var left = PlanNode.Parameter<IStep<int>>("left");
        var right = PlanNode.Parameter<IStep<int>>("right");
        var call =
            PlanNode.CallAsync<ReadYear, ValueSteps.Hold, int>(
                static (ref _, _) => ValueSteps.Hold(0),
                [left, right],
                CallContract.Empty,
                [typeof(Busy)]);
        var plan = new Plan<ReadYear, int>(
            PlanNode.Then(
                PlanNode.Invoke(PlanNode.Ok<ReadYear, int>(1)),
                PlanNode.Lambda(
                    left,
                    PlanNode.Then(
                        PlanNode.Invoke(PlanNode.Ok<ReadYear, int>(static (ref _, _) => 2)),
                        PlanNode.Lambda(right, (PlanNode<ReadYear, int>)call)))));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadYear()
              returns: int

              ValueSteps.Hold (uses left, right)
                can fail with: Busy
                wraps:
                  return a constant int
                wraps:
                  return a computed int
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ListADeferredChild_When_NoCallShowsIt()
    {
        // arrange
        var held = PlanNode.Parameter<IStep<int>>("held");
        var plan = new Plan<ReadYear, int>(
            PlanNode.Then(
                PlanNode.Invoke(PlanNode.Ok<ReadYear, int>(1)),
                PlanNode.Lambda(held, PlanNode.Ok<ReadYear, int>(static (ref _, _) => 1, parametersRead: [held]))));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadYear()
              returns: int

              held = a deferred step:
                a constant int
              return a computed int (uses held)
            """,
            text);
    }

    [Fact]
    public void Explain_Should_KeepBothVisibleChildren_When_ARewriteCopiesWrapperConstruction()
    {
        // arrange
        var original = WrapTwice.Plan;
        var plan = original.Rewrite(new CopyPreparedValues());

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(original.Explain(), text);
        Assert.Equal(
            """
            WrapTwice(int Id)
              returns: int
              can fail with: Busy

              ValueSteps.Pass<int>
                wraps:
                  ValueSteps.Pass<int>
                    wraps:
                      ValueSteps.Hold
                        can fail with: Busy
                    steps:
                      run the wrapped step
                steps: see above
            """,
            text);
    }

    [Fact]
    public void Explain_Should_KeepAComputedDefault_When_SwitchCasesAreNotArmIndexes()
    {
        // arrange
        var plan = new Plan<ReadYear, int>(
            PlanNode.Switch(
                PlanNode.Ok<ReadYear, int>(5),
                [PlanNode.Case<ReadYear, int, int>(1, PlanNode.Ok<ReadYear, int>(1))],
                PlanNode.Ok<ReadYear, int>(static (ref _, _) => 105),
                static (a, b) => a == b));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadYear()
              returns: int

              one of
                case 1
                  return a constant int
                otherwise
                  return a computed int
            """,
            text);
    }

    [Fact]
    public void Explain_Should_DeclareAnOptionalScope_When_AResourceIsNotRequired()
    {
        // arrange
        var plan = ReadOptional.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadOptional()
              returns: int
              can use from scope: Project
            """,
            text);
    }
}
