using Foam.ForwardingFixtures;
using Foam.Tests.GeneratedRecursion;
using Foam.Tests.GeneratedValidate;
using Foam.Tests.GroupedStepNames;
using Foam.Tests.Transactions;
namespace Foam.Tests.PlanExplanation;

public sealed partial class PlanExplainTests
{
    [Fact]
    public void Explain_Should_ShowGroupsWithoutNamespaces_When_StepsShareAShortName()
    {
        // arrange
        var plan = DeleteBoth.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            DeleteBoth()
              returns: int

              Clients.Write.Delete
              Apis.Write.Delete
            """,
            text);
    }

    [Fact]
    public void Explain_Should_KeepQualifiedNestedErrorNames_When_TheErrorsShareAShortName()
    {
        // arrange
        var plan = new Plan<DeleteBoth, int>(
            PlanNode.CallAsync<DeleteBoth, Clients.Write.Delete, int>(
                static (ref _, _) => new(),
                contract: CallContract.Empty,
                declaredErrors: [typeof(Clients.Write.Delete.Error), typeof(Apis.Write.Delete.Error)]));
        const string errors =
            "Foam.Tests.GroupedStepNames.Clients.Write.Delete.Error, "
            + "Foam.Tests.GroupedStepNames.Apis.Write.Delete.Error";

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            $$"""
            DeleteBoth()
              returns: int

              Clients.Write.Delete
                can fail with: {{errors}}
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowTheOperationContractAndSteps_When_ThePlanRenamesAProject()
    {
        // arrange
        var plan = RenameProject.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RenameProject(int Id, string Name)
              returns: Project
              can fail with: AccessDenied, ProjectNotFound

              project = GetProjectById
                can fail with: ProjectNotFound
                services: ProjectStore
              ProjectCalls.CanWrite (uses project)
                establishes: Writable on Project
                can fail with: AccessDenied
                steps:
                  if
                    continue
                  else
                    fail
              updated = Rename (uses project)
                requires: Writable on Project
                services: ProjectStore
              return a computed Project (uses updated)
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowAlternativesAndExpandSharedStepsOnce_When_APlanBranchesAndRecovers()
    {
        // arrange
        var plan = PreviewProject.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            PreviewProject(int Id, bool AllowPlaceholder)
              returns: Project
              can fail with: ProjectNotFound

              if
                ProjectCalls.FindOrPreview
                  steps:
                    GetProjectById
                      can fail with: ProjectNotFound
                      services: ProjectStore
                    on failure
                      one of (uses error)
                        case 1
                          missing = a computed ProjectNotFound (uses error)
                          return a computed Project (uses missing)
                        case 2
                          fail (uses error)
              else
                project = ProjectCalls.FindOrPreview
                  steps: see above
                GetProjectById (uses project)
                  can fail with: ProjectNotFound
                  services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowHowTheBranchUsesTheAnswer_When_APlanChecksABool()
    {
        // arrange
        var plan = RenameIfAllowed.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            RenameIfAllowed(int Id, string Name)
              returns: Project
              can fail with: AccessDenied, ProjectNotFound

              project = GetProjectById
                can fail with: ProjectNotFound
                services: ProjectStore
              allowed = ProjectCalls.MayEdit (uses project)
              if (uses allowed)
                continue
              else
                fail (uses project)
              updated = Rename (uses project)
                requires: Writable on Project
                services: ProjectStore
              return a computed Project (uses updated)
            """,
            text);
    }

    [Fact]
    public void Explain_Should_NumberOnlyTheAuthoredArms_When_APlanUsesASwitch()
    {
        // arrange
        var plan = PickProject.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            PickProject(int Kind)
              returns: Project
              can fail with: ProjectNotFound

              one of
                case 1
                  GetProjectById
                    can fail with: ProjectNotFound
                    services: ProjectStore
                case 2
                  return a computed Project
                case 3
                  GetProjectById
                    can fail with: ProjectNotFound
                    services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowTheItemBodyInOrder_When_APlanUsesForEach()
    {
        // arrange
        var plan = ReadProjects.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadProjects(IReadOnlyList<int> Ids)
              returns: ImmutableArray<Project>
              can fail with: ProjectNotFound

              for each id, in order
                GetProjectById (uses id)
                  can fail with: ProjectNotFound
                  services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowTheItemBodyAsConcurrent_When_APlanUsesParallelForEach()
    {
        // arrange
        var plan = ReadProjectsTogether.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadProjectsTogether(IReadOnlyList<int> Ids)
              returns: ImmutableArray<Project>
              can fail with: ProjectNotFound

              for each id, several at the same time
                GetProjectById (uses id)
                  can fail with: ProjectNotFound
                  services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowAllBranchesAsConcurrent_When_APlanUsesWhenAll()
    {
        // arrange
        var plan = ReadSeveralProjects.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadSeveralProjects(int First, int Second, int Third, int Fourth)
              returns: ValueTuple<Project, Project, Project, Project>
              can fail with: ProjectNotFound

              at the same time
                GetProjectById
                  can fail with: ProjectNotFound
                  services: ProjectStore
                GetProjectById
                  can fail with: ProjectNotFound
                  services: ProjectStore
                GetProjectById
                  can fail with: ProjectNotFound
                  services: ProjectStore
                GetProjectById
                  can fail with: ProjectNotFound
                  services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowEveryBranchAndItsErrors_When_APlanUsesValidate()
    {
        // arrange
        var plan = CheckPair.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            CheckPair(int First, int Second)
              returns: ValueTuple<int, int>
              can fail with: ValidationFailed

              all of these, collecting their errors
                Checks.CheckValue
                  can fail with: Weak
                Checks.CheckValue
                  can fail with: Weak
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowCleanupAfterTheBody_When_APlanUsesFinally()
    {
        // arrange
        var plan = ReadAndRelease.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadAndRelease(int Id)
              returns: Project
              can fail with: ProjectNotFound

              GetProjectById
                can fail with: ProjectNotFound
                services: ProjectStore
              at the end, always
                ProjectCalls.ReleaseProject
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowTheChildAndScopedWork_When_AWrapperUsesUsingAndProvide()
    {
        // arrange
        var plan = AddItem.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            AddItem()
              returns: int
              can fail with: CommitFailed, WriteFailed

              Writes.Transaction<int>
                can fail with: CommitFailed
                wraps:
                  Writes.Insert
                    needs in scope: Lease
                    can fail with: WriteFailed
                    services: Database
                steps:
                  tx = Writes.Begin
                    services: Database
                  using tx
                    with Lease in scope
                      run the wrapped step
                    Writes.Commit (uses tx)
                      can fail with: CommitFailed
                      services: Database
                    at the end, always
                      Writes.Release (uses tx)
                        services: Database
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ShowOnlyTheHeaderWithServices_When_ThePlanIsALeaf()
    {
        // arrange
        var plan = GetProjectById.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            GetProjectById(int Id)
              returns: Project
              can fail with: ProjectNotFound
              services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_DescribeInputRequirements_When_ThePlanIsALeaf()
    {
        // arrange
        var plan = Rename.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            Rename(Project Project, string Name)
              returns: Project
              requires: Writable on Project
              services: ProjectStore
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ReferBackToTheRoot_When_ACompositionRecurses()
    {
        // arrange
        var plan = Self.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            Self(int Depth, bool Reject)
              returns: int
              can fail with: Rejected

              if
                Leaves.End
                  can fail with: Rejected
              else
                Self
                  can fail with: Rejected
                  steps: see above
            """,
            text);
    }

    [Fact]
    public void Explain_Should_SayWhatIsUnknown_When_ACallHasNoContract()
    {
        // arrange
        var plan = new Plan<PickProject, Project>(
            PlanNode.CallAsync<PickProject, GetProjectById, Project>(
                static (ref step, _) => new GetProjectById(step.Kind)));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            PickProject(int Kind)
              returns: Project
              can fail with: ProjectNotFound

              GetProjectById
                conditions, errors and services: unknown
            """,
            text);
    }

    [Fact]
    public void Explain_Should_MarkOpenErrorsAndPartialServices_When_MetadataIsIncomplete()
    {
        // arrange
        var plan = new Plan<OpenPlan, int>(
            PlanNode.CallAsync<OpenPlan, ReadCurrentYear, int>(
                static (ref _, _) => new ReadCurrentYear(),
                contract: new CallContract
                {
                    RequiresResources = ["global::System.Collections.Generic.IReadOnlyList<global::System.Int32>"],
                    Services = [typeof(TimeProvider)],
                    HasCompleteServices = false
                }));

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            OpenPlan(IStep<int> Child)
              returns: int
              can fail with: errors of the wrapped step
              can fail with: errors that Foam does not know

              ReadCurrentYear
                needs in scope: IReadOnlyList<int>
                services: TimeProvider
                services: not all known
            """,
            text);
    }

    [Fact]
    public void Explain_Should_ReadServicesFromTheLeafPlan_When_TheLeafIsInAnotherAssembly()
    {
        // arrange
        var plan = ReadYear.Plan;

        // act
        var text = plan.Explain();

        // assert
        Assert.Equal(
            """
            ReadYear()
              returns: int

              ReadCurrentYear
                services: TimeProvider
            """,
            text);
    }

    [Fact]
    public async Task Explain_Should_NotInvokeTheFactoryOrResolveAService_When_APlanContainsAServiceCall()
    {
        // arrange
        var services = new YearServices();
        var context = StepRuntime.Default.CreateContext(services, TestContext.Current.CancellationToken);
        var factoryCalls = 0;
        var plan = new Plan<ReadYear, int>(
            PlanNode.CallAsync<ReadYear, ReadCurrentYear, int>(
                (ref _, _) =>
                {
                    factoryCalls++;
                    return new ReadCurrentYear();
                },
                contract: new CallContract { Services = [typeof(TimeProvider)] }));

        // act
        var text = plan.Explain();
        var callsAfterExplain = factoryCalls;
        var resolutionsAfterExplain = services.Resolutions;
        var result = await StepRuntime.Default.ExecuteAsync(plan, new ReadYear(), context);

        // assert
        Assert.Equal((0, 0), (callsAfterExplain, resolutionsAfterExplain));
        Assert.True(result.IsOk);
        Assert.Equal((1, 1), (factoryCalls, services.Resolutions));
        Assert.Equal(
            """
            ReadYear()
              returns: int

              ReadCurrentYear
                services: TimeProvider
            """,
            text);
    }
}
