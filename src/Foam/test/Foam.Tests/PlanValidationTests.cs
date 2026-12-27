using Microsoft.Extensions.DependencyInjection;

namespace Foam.Tests;

public sealed class PlanValidationTests
{
    [Fact]
    public void Validate_Should_NotResolveServices_When_AllRecordedServicesAreRegistered()
    {
        // arrange
        var probe = new Probe(typeof(Store<string>), typeof(Clock));

        // act
        var result = ValidationRoot.Plan.Validate(probe);
        result.ThrowIfInvalid();

        // assert
        Assert.True(result.IsAvailable);
        Assert.Empty(result.MissingServices);
        Assert.Empty(result.UncheckedSteps);
        Assert.Equal(2, probe.Queries.Count);
    }

    [Fact]
    public void Validate_Should_ListMissingTypesAndCallSites_When_GeneratedCalleesNeedThem()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidationRoot.Plan.Validate(probe);
        var error = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);

        // assert
        var store = Assert.Single(result.MissingServices, item => item.ServiceType == typeof(Store<string>));
        Assert.All(store.Steps, step => Assert.Equal(typeof(ValidationRead<string>), step.StepType));
        Assert.Equal(2, store.Steps.Length);
        var clock = Assert.Single(result.MissingServices, item => item.ServiceType == typeof(Clock));
        var site = Assert.Single(clock.Steps);
        Assert.Equal(typeof(ValidationTimed), site.StepType);
        Assert.EndsWith("PlanValidationTests.cs", site.Location!.Value.Path, StringComparison.Ordinal);
        Assert.Contains($"({site.Location.Value.Line},{site.Location.Value.Column})", error.Message);
        Assert.Equal("FOAM922", error.Data["foam.code"]);
        Assert.Equal("docs/diagnostics/foam922.md", error.Data["foam.docs"]);
        Assert.Equal("https://chillicream.com/docs/foam/diagnostics/foam922", error.HelpLink);
        Assert.DoesNotContain('\n', error.Message);
        Assert.Contains(nameof(Clock), error.Message);
        Assert.Contains(nameof(Store<>), error.Message);
        Assert.Equal(2, probe.Queries.Count);
    }

    [Fact]
    public void Validate_Should_ListEachMissingServiceSiteOnce_When_CallsShareALocation()
    {
        // arrange
        SourceLocation firstLocation = new("Consumer.cs", 8, 12);
        SourceLocation secondLocation = new("Consumer.cs", 5, 12);
        var first = Call(firstLocation);
        var second = Call(secondLocation);
        var duplicate = Call(firstLocation);
        var test = PlanNode.Ok<ValidationRoot, bool>(true);
        var shared = PlanNode.Conditional(test, first, first);
        var root = PlanNode.Conditional(test, shared, PlanNode.Conditional(test, second, duplicate));
        var plan = new Plan<ValidationRoot, int>(root);

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Equal(2, result.MissingServices.Length);
        foreach (var missing in result.MissingServices)
        {
            Assert.Equal([firstLocation, secondLocation], missing.Steps.Select(static site => site.Location));
            Assert.All(missing.Steps, site => Assert.Equal(typeof(ValidationRead<string>), site.StepType));
        }

        static PlanNode<ValidationRoot, int> Call(SourceLocation location)
            => PlanNode.CallAsync<ValidationRoot, ValidationRead<string>, int>(
                static (ref _, _) => throw new NotSupportedException(),
                contract: new() { Services = [typeof(Store<string>), typeof(Clock)] },
                location: location);
    }

    [Fact]
    public void Validate_Should_VisitSharedCalleeOnce_When_ThePlanRecursesAndSharesTheCallee()
    {
        // arrange
        PlanNode<ValidationRoot, int>? root = null;
        var recursive =
            PlanNode.Call<ValidationRoot, ValidationRoot, int>(
                static (ref _, _) => throw new NotSupportedException(),
                () => root!,
                contract: CallContract.Empty);
        var leaf =
            PlanNode.CallAsync<ValidationRoot, ValidationRead<string>, int>(
                static (ref _, _) => throw new NotSupportedException(),
                contract: new() { Services = [typeof(Store<string>)] });
        var shared = PlanNode.Then(leaf, PlanNode.Lambda(PlanNode.Parameter<int>("value"), recursive));
        var first =
            PlanNode.Call<ValidationRoot, ValidationRoot, int>(
                static (ref _, _) => throw new NotSupportedException(),
                () => shared,
                contract: CallContract.Empty);
        var second =
            PlanNode.Call<ValidationRoot, ValidationRoot, int>(
                static (ref _, _) => throw new NotSupportedException(),
                () => shared,
                contract: CallContract.Empty);
        root = PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("value"), second));
        var plan = new Plan<ValidationRoot, int>(root);

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Single(Assert.Single(result.MissingServices).Steps);
        Assert.Empty(result.UncheckedSteps);
    }

    [Fact]
    public void Validate_Should_KeepRecursiveChildDispatchChecked_When_CompiledMethodsAreStrippedAfterRewrite()
    {
        // arrange: the caller-to-wrapper edge closes the cycle from the wrapper entry.
        PlanNode<ValidationWrapper, int> wrapper = null!;
        var caller = CallWrapper(stripConstruction: true);
        var gate = PlanNode.Ok<ValidationWrapper, bool>(true);
        var back = PlanNode.Call<ValidationWrapper, ValidationWrapped, int>(static (ref _, _) => new(), caller);
        wrapper = PlanNode.Conditional(gate, ValidationWrapper.Plan.Root, back);
        var plan = new Plan<ValidationWrapped, int>(CallWrapper(stripConstruction: false));
        var services = new Probe(typeof(Store<string>));

        // act
        var rewritten = plan.Replace(gate, PlanNode.Ok<ValidationWrapper, bool>(true));
        var result = rewritten.RewriteWithoutCompiledMethods().Validate(services);

        // assert
        Assert.True(result.IsAvailable);
        Assert.Empty(result.UncheckedSteps);
        Assert.Contains(typeof(Store<string>), services.Queries);

        PlanNode<ValidationWrapped, int> CallWrapper(bool stripConstruction)
        {
            var child =
                PlanNode.CallAsync<ValidationWrapped, ValidationRead<string>, int>(
                    static (ref _, _) => new(),
                    contract: new() { Services = [typeof(Store<string>)] });
            var childParameter = PlanNode.Parameter<IStep<int>>("child");
            var wrapperParameter = PlanNode.Parameter<ValidationWrapper>("wrapper");
            PlanNode<ValidationWrapped, ValidationWrapper> construction =
                PlanNode.Ok<ValidationWrapped, ValidationWrapper>(
                    (ref _, scope) => new(scope.Get(childParameter)),
                    parametersRead: [childParameter]);
            if (stripConstruction)
            {
                var prefix = PlanNode
                    .Ok<ValidationWrapped, int>(0)
                    .WithCompiledAsync(static (ref _, _) => new(Flow.Ok(0)));
                construction = PlanNode.Then(prefix, PlanNode.Lambda(PlanNode.Parameter<int>("unused"), construction));
            }

            var call =
                PlanNode.CallWithChildArgument<ValidationWrapped, ValidationWrapper, int>(
                    (ref _, scope) => scope.Get(wrapperParameter),
                    () => wrapper,
                    0,
                    childParameter,
                    construction,
                    [wrapperParameter],
                    CallContract.Empty,
                    [],
                    null);
            return PlanNode.Then(
                PlanNode.Invoke(child),
                PlanNode.Lambda(childParameter, PlanNode.Then(construction, PlanNode.Lambda(wrapperParameter, call))));
        }
    }

    [Fact]
    public void Validate_Should_ReportAllCallSites_When_ARecursiveCalleeDispatchesAfterReentry()
    {
        // arrange
        SourceLocation firstLocation = new("Consumer.cs", 5, 9);
        SourceLocation secondLocation = new("Consumer.cs", 6, 9);
        SourceLocation recursiveLocation = new("Wrapper.cs", 10, 9);
        PlanNode<ValidationWrapper, int>? shared = null;
        var reentry =
            PlanNode.Call<ValidationWrapper, ValidationWrapper, int>(
                static (ref root, _) => root,
                () => shared!,
                contract: CallContract.Empty,
                location: recursiveLocation);
        var dispatch =
            PlanNode.CallAsync<ValidationWrapper, IStep<int>, int>(
                static (ref root, _) => root.Child,
                contract: new() { DispatchedChildInput = 0 });
        shared = PlanNode.Then(reentry, PlanNode.Lambda(PlanNode.Parameter<int>("value"), dispatch));
        var first =
            PlanNode.Call<ValidationRoot, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                shared,
                location: firstLocation);
        var second =
            PlanNode.Call<ValidationRoot, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                shared,
                location: secondLocation);
        var plan = new Plan<ValidationRoot, int>(
            PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("value"), second)));

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.All(result.UncheckedSteps, site => Assert.Equal(typeof(ValidationWrapper), site.StepType));
        Assert.Equal(3, result.UncheckedSteps.Length);
        Assert.Contains(result.UncheckedSteps, site => site.Location == firstLocation);
        Assert.Contains(result.UncheckedSteps, site => site.Location == secondLocation);
        Assert.Contains(result.UncheckedSteps, site => site.Location == recursiveLocation);
    }

    [Fact]
    public void Validate_Should_KeepAllocationGrowthLinear_When_ManyLocationsCallALargeSharedPlan()
    {
        // arrange
        const int size = 100;
        var small = BuildPlan(size);
        var large = BuildPlan(4 * size);
        var probe = new Probe();

        // act
        var smallBytes = MeasureValidation(small, probe);
        var largeBytes = MeasureValidation(large, probe);

        // assert
        // Quadruple both the call count and the callee size: a shared walk grows about 4x, a walk per site about 16x.
        var allocations =
            $"Validate allocated {smallBytes} bytes at size {size} and {largeBytes} bytes at size {4 * size}.";
        TestContext.Current.TestOutputHelper?.WriteLine(allocations);
        Assert.True(largeBytes > 2 * smallBytes && largeBytes < 8 * smallBytes, allocations);

        static Plan<ValidationRoot, int> BuildPlan(int size)
        {
            var value = PlanNode.Ok<ValidationWrapper, int>(0);
            PlanNode<ValidationWrapper, int> callee = value;
            for (var i = 0; i < size; i++)
            {
                callee = PlanNode.Then(callee, PlanNode.Lambda(PlanNode.Parameter<int>("value"), value));
            }

            PlanNode<ValidationRoot, int> root = PlanNode.Ok<ValidationRoot, int>(0);
            for (var line = 1; line <= size; line++)
            {
                var call =
                    PlanNode.Call<ValidationRoot, ValidationWrapper, int>(
                        static (ref _, _) => new(new ValidationRead<string>()),
                        callee,
                        contract: CallContract.Empty,
                        location: new("Consumer.cs", line, 9));
                root = PlanNode.Then(root, PlanNode.Lambda(PlanNode.Parameter<int>("value"), call));
            }
            return new(root);
        }

        static long MeasureValidation(Plan<ValidationRoot, int> plan, Probe probe)
            => Allocations.MeasureSmallestRound(
                () =>
                {
                    plan.Validate(probe).ThrowIfInvalid();
                    return true;
                },
                iterations: 1);
    }

    [Fact]
    public void Validate_Should_ReadTheNewCallee_When_APlanIsRewritten()
    {
        // arrange
        var ofStore = ValidationRead<string>.Plan.Root;
        var ofClock =
            PlanNode.LeafAsync<ValidationRead<string>, int>(
                static (ref _, _) => throw new NotSupportedException(),
                new() { Services = [typeof(Clock)] },
                declaredErrors: [],
                location: null);
        var call =
            PlanNode.Call<ValidationRoot, ValidationRead<string>, int>(
                static (ref _, _) => throw new NotSupportedException(),
                ofStore,
                contract: CallContract.Empty);
        var plan = new Plan<ValidationRoot, int>(call);
        var rewritten = plan.Replace(ofStore, ofClock);

        // act
        var originalResult = plan.Validate(new Probe());
        var rewrittenResult = rewritten.Validate(new Probe());

        // assert
        Assert.Equal(typeof(Store<string>), Assert.Single(originalResult.MissingServices).ServiceType);
        Assert.Equal(typeof(Clock), Assert.Single(rewrittenResult.MissingServices).ServiceType);
    }

    [Fact]
    public void Validate_Should_ReportAnIncompleteCall_When_ItAlsoDeclaresAKnownService()
    {
        // arrange
        SourceLocation location = new("Consumer.cs", 8, 12);
        var call =
            PlanNode.CallAsync<ValidationRoot, ValidationRead<string>, int>(
                static (ref _, _) => throw new NotSupportedException(),
                contract: new() { HasCompleteServices = false, Services = [typeof(Store<string>)] },
                location: location);
        var plan = new Plan<ValidationRoot, int>(call);

        // act
        var result = plan.Validate(new Probe());
        var registered = plan.Validate(new Probe(typeof(Store<string>)));
        var error = Assert.Throws<InvalidOperationException>(registered.ThrowIfInvalid);

        // assert
        var uncheckedStep = Assert.Single(result.UncheckedSteps);
        Assert.Equal(typeof(ValidationRead<string>), uncheckedStep.StepType);
        Assert.Equal(location, uncheckedStep.Location);
        Assert.Equal(typeof(Store<string>), Assert.Single(result.MissingServices).ServiceType);
        Assert.Empty(registered.MissingServices);
        Assert.Contains("Consumer.cs(8,12)", error.Message);
    }

    [Fact]
    public void Validate_Should_ReportEachCall_When_TwoCallsLinkThePlanOfTheSameLeaf()
    {
        // arrange
        SourceLocation firstLocation = new("Consumer.cs", 8, 12);
        SourceLocation secondLocation = new("Consumer.cs", 9, 16);
        var first = CallImported(ValidationRead<string>.Plan.Root, firstLocation);
        var second = CallImported(ValidationRead<string>.Plan.Root, secondLocation);
        var plan = new Plan<ValidationRoot, int>(
            PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("ignored"), second)));

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Empty(result.UncheckedSteps);
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(Store<string>), missing.ServiceType);
        Assert.Equal([firstLocation, secondLocation], missing.Steps.Select(static site => site.Location!.Value));
    }

    [Fact]
    public void Validate_Should_Pass_When_TheContractOfALinkedLeafHasDefaultServices()
    {
        // arrange
        var leaf = CreateLeaf(new() { Services = default });
        var plan = new Plan<ValidationRoot, int>(CallImported(leaf, new("Consumer.cs", 8, 12)));

        // act
        var result = plan.Validate(new Probe());

        // assert
        result.ThrowIfInvalid();
    }

    [Fact]
    public void Validate_Should_LeaveTheCallUnchecked_When_ALinkedLeafDispatchesItsChild()
    {
        // arrange
        SourceLocation location = new("Consumer.cs", 8, 12);
        var leaf = CreateLeaf(new() { DispatchedChildInput = 0 });
        var plan = new Plan<ValidationRoot, int>(CallImported(leaf, location));

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Empty(result.MissingServices);
        Assert.Equal(location, Assert.Single(result.UncheckedSteps).Location);
    }

    [Fact]
    public void Validate_Should_CheckTheCallsOfThePlan_When_ALinkedLeafPlanIsAComposition()
    {
        // arrange
        SourceLocation location = new("Consumer.cs", 8, 12);
        var plan = new Plan<ValidationRoot, int>(CallImported(ValidationNested.Plan.Root, location));

        // act
        var missing = plan.Validate(new Probe());
        var registered = plan.Validate(new Probe(typeof(Store<string>), typeof(Clock)));

        // assert
        Assert.Equal(
            [typeof(ValidationRead<string>), typeof(ValidationTimed)],
            missing.MissingServices.Select(static item => Assert.Single(item.Steps).StepType));
        Assert.Empty(missing.UncheckedSteps);
        registered.ThrowIfInvalid();
    }

    [Fact]
    public void Validate_Should_BeUnavailable_When_TheProviderCannotCheckRegistrations()
    {
        // arrange
        var provider = new Provider();

        // act
        var result = ValidationRoot.Plan.Validate(provider);

        // assert
        Assert.False(result.IsAvailable);
        Assert.Empty(result.MissingServices);
        var error = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
        Assert.Equal("FOAM922", error.Data["foam.code"]);
        Assert.Contains("IServiceProviderIsService", error.Message);
    }

    [Fact]
    public void Validate_Should_UseTheRegisteredProbe_When_TheProviderDoesNotImplementIt()
    {
        // arrange
        var probe = new Probe(typeof(Store<string>), typeof(Clock));
        var provider = new Provider(probe);

        // act
        var result = ValidationRoot.Plan.Validate(provider);
        result.ThrowIfInvalid();

        // assert
        Assert.True(result.IsAvailable);
        Assert.Equal(2, probe.Queries.Count);
    }

    [Fact]
    public void Validate_Should_CheckTheVisibleChild_When_AWrapperDispatchesIt()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidationWrapped.Plan.Validate(probe);

        // assert
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(Store<string>), missing.ServiceType);
        var site = Assert.Single(missing.Steps);
        Assert.Equal(typeof(ValidationRead<string>), site.StepType);
        Assert.NotNull(site.Location);
        Assert.Empty(result.UncheckedSteps);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_Should_NotThrow_When_AWrapperDispatchesAServiceFreeChild(bool thisQualified)
    {
        // arrange
        var probe = new Probe();

        // act
        var result = thisQualified
            ? ValidationThisWrappedConstant.Plan.Validate(probe)
            : ValidationWrappedConstant.Plan.Validate(probe);

        // assert
        result.ThrowIfInvalid();
        Assert.Empty(result.UncheckedSteps);
        Assert.Empty(result.MissingServices);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_Should_ReportMissingServices_When_AWrapperReadsItsPositionalChild(bool thisQualified)
    {
        // arrange
        var probe = new Probe();

        // act
        var result = thisQualified
            ? ValidationThisWrapped.Plan.Validate(probe)
            : ValidationWrapped.Plan.Validate(probe);

        // assert
        Assert.Empty(result.UncheckedSteps);
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(Store<string>), missing.ServiceType);
        Assert.Equal(typeof(ValidationRead<string>), Assert.Single(missing.Steps).StepType);
    }

    [Fact]
    public void Validate_Should_NotThrow_When_AWrapperHasAllItsServices()
    {
        // arrange
        var probe = new Probe(typeof(Store<string>));

        // act and assert
        ValidationWrapped.Plan.Validate(probe).ThrowIfInvalid();
    }

    [Fact]
    public void Validate_Should_NotThrow_When_AWrapperForwardsItsVisibleChild()
    {
        // arrange
        var probe = new Probe(typeof(Store<string>));

        // act and assert
        ValidationForwarded.Plan.Validate(probe).ThrowIfInvalid();
    }

    [Fact]
    public void Validate_Should_CheckThroughAWrappedComposition_When_TheChildIsNotTheFirstInput()
    {
        // arrange
        var plan = ValidationWrappedComposition.Plan;

        // act
        var registered = plan.Validate(new Probe(typeof(Store<string>)));
        var incomplete = plan.Validate(new Probe());

        // assert
        registered.ThrowIfInvalid();
        Assert.Empty(incomplete.UncheckedSteps);
        var missing = Assert.Single(incomplete.MissingServices);
        Assert.Equal(typeof(Store<string>), missing.ServiceType);
        var site = Assert.Single(missing.Steps);
        Assert.Equal(typeof(ValidationRead<string>), site.StepType);
        Assert.NotNull(site.Location);
    }

    [Fact]
    public void Validate_Should_RecheckSharedWrapper_When_AnOpaquePathFollowsAVisiblePath()
    {
        // arrange
        var visible = ValidationWrapped.Plan.Root;
        var opaque =
            PlanNode.Call<ValidationWrapped, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                static () => ValidationWrapper.Plan.Root);
        var plan = new Plan<ValidationWrapped, int>(
            PlanNode.Then(visible, PlanNode.Lambda(PlanNode.Parameter<int>("value"), opaque)));

        // act
        var result = plan.Validate(new Probe(typeof(Store<string>)));

        // assert
        Assert.Empty(result.MissingServices);
        Assert.Single(result.UncheckedSteps);
    }

    [Fact]
    public void Validate_Should_NotInheritChildCoverage_When_AWrapperLinksToAnOpaqueRecursivePlan()
    {
        // arrange
        var dispatch = ValidationWrapper.Plan.Root;
        PlanNode<ValidationWrapper, int>? recursive = null;
        var link =
            PlanNode.Call<ValidationWrapper, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                () => recursive!);
        recursive = PlanNode.Then(dispatch, PlanNode.Lambda(PlanNode.Parameter<int>("value"), link));
        // Start with a covered outer call. Its inner link constructs a different wrapper and must not inherit coverage.
        var template = ValidationWrapped.Plan;
        var childCapture = Assert.IsType<ThenNode<ValidationWrapped, ValidationRead<string>, int>>(template.Root);
        var invocation = Assert.IsType<ThenNode<ValidationWrapped, IStep<int>, int>>(childCapture.Continuation.Body);
        var capture = Assert.IsType<ThenNode<ValidationWrapped, ValidationWrapper, int>>(invocation.Continuation.Body);
        var original =
            Assert.IsType<CallNode<ValidationWrapped, ValidationWrapper, int>>(
                capture.Continuation.Body,
                exactMatch: false);
        var covered = PlanNode.CallWithChildArgument(
            original.Create,
            () => recursive,
            0,
            invocation.Continuation.Parameter,
            capture.Source,
            original.ParametersRead,
            original.Contract!,
            original.DeclaredErrors,
            original.Location);
        var plan = template.Replace(original, covered);

        // act
        var result = plan.Validate(new Probe(typeof(Store<string>)));

        // assert
        Assert.Empty(result.MissingServices);
        Assert.Single(result.UncheckedSteps);
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_ARewriteReplacesTheWrapperConstruction()
    {
        // arrange
        var plan = ValidationWrapped.Plan;
        var childCapture = Assert.IsType<ThenNode<ValidationWrapped, ValidationRead<string>, int>>(plan.Root);
        var invocation = Assert.IsType<ThenNode<ValidationWrapped, IStep<int>, int>>(childCapture.Continuation.Body);
        var capture = Assert.IsType<ThenNode<ValidationWrapped, ValidationWrapper, int>>(invocation.Continuation.Body);
        var replacement =
            PlanNode.Ok<ValidationWrapped, ValidationWrapper>(new ValidationWrapper(new ValidationRead<string>()));
        var rewritten = plan.Replace(capture.Source, replacement);

        // act
        var result = rewritten.Validate(new Probe(typeof(Store<string>)));

        // assert
        Assert.Single(result.UncheckedSteps);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public async Task Validate_Should_ReportUncheckedChild_When_AReplacementCopiesTheWrapperContract()
    {
        // arrange
        var plan = ValidationWrapped.Plan;
        var original = FindWrapperCall(plan);
        var replacement =
            PlanNode.Call<ValidationWrapped, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationTimed()),
                original.Plan!,
                original.ParametersRead,
                original.Contract,
                original.DeclaredErrors,
                original.Location);
        var rewritten = plan.Replace(original, replacement);

        // act
        var result = rewritten.Validate(new Probe(typeof(Store<string>)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(rewritten, new ValidationWrapped(), default).AsTask()
        );

        // assert
        Assert.StartsWith("[FOAM904]", error.Message, StringComparison.Ordinal);
        Assert.Contains(typeof(Clock).FullName!, error.Message, StringComparison.Ordinal);
        Assert.Empty(result.MissingServices);
        Assert.Equal(typeof(ValidationWrapper), Assert.Single(result.UncheckedSteps).StepType);
    }

    [Fact]
    public void Validate_Should_NotRequireChildServices_When_OnlyTheCalleeChangesToANonDispatchingPlan()
    {
        // arrange
        var plan = ValidationWrapped.Plan;
        var original = FindWrapperCall(plan);
        var replacement = original.Update(PlanNode.Ok<ValidationWrapper, int>(42));
        var probe = new Probe();

        // act
        var result = plan.Replace(original, replacement).Validate(probe);

        // assert
        Assert.Empty(probe.Queries);
        result.ThrowIfInvalid();
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_UpdateReplacesTheWrapperFactory()
    {
        // arrange
        var plan = ValidationWrapped.Plan;
        var original = FindWrapperCall(plan);
        var replacement = original.Update(
            (ref root, scope) => original.Create(ref root, scope),
            original.ParametersRead);
        var probe = new Probe(typeof(Store<string>));

        // act
        var result = plan.Replace(original, replacement).Validate(probe);

        // assert
        Assert.Equal(typeof(ValidationWrapper), Assert.Single(result.UncheckedSteps).StepType);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public void Validate_Should_ReportTheEnclosingStep_When_AnUncontractedCallHasAConcreteTarget()
    {
        // arrange
        SourceLocation location = new("Consumer.cs", 8, 12);
        var call =
            PlanNode.CallAsync<ValidationRoot, ValidationRead<string>, int>(
                static (ref _, _) => new(),
                location: location);
        var plan = new Plan<ValidationRoot, int>(call);

        // act
        var result = plan.Validate(new Probe());

        // assert
        var site = Assert.Single(result.UncheckedSteps);
        Assert.Equal(typeof(ValidationRoot), site.StepType);
        Assert.Equal(location, site.Location);
    }

    [Fact]
    public void Validate_Should_KeepChildCoverage_When_CompiledMethodsAreStripped()
    {
        // arrange
        var plan = ValidationForwarded.Plan;
        var probe = new Probe(typeof(Store<string>));

        // act
        var result = plan.RewriteWithoutCompiledMethods().Validate(probe);

        // assert
        result.ThrowIfInvalid();
        Assert.Contains(typeof(Store<string>), probe.Queries);
    }

    [Fact]
    public void RewriteWithoutCompiledMethods_Should_RemapTheChildBinding_When_TheWrapperConstructionChanges()
    {
        // arrange
        var child =
            PlanNode.CallAsync<ValidationWrapped, ValidationRead<string>, int>(
                static (ref _, _) => new(),
                contract: new() { Services = [typeof(Store<string>)] });
        var childParameter = PlanNode.Parameter<IStep<int>>("child");
        var wrapperParameter = PlanNode.Parameter<ValidationWrapper>("wrapper");
        var prefix = PlanNode.Ok<ValidationWrapped, int>(0).WithCompiledAsync(static (ref _, _) => new(Flow.Ok(0)));
        var construction = PlanNode.Then(
            prefix,
            PlanNode.Lambda(
                PlanNode.Parameter<int>("unused"),
                PlanNode.Ok<ValidationWrapped, ValidationWrapper>(
                    (ref _, scope) => new(scope.Get(childParameter)),
                    parametersRead: [childParameter])));
        var wrapper =
            PlanNode.CallWithChildArgument<ValidationWrapped, ValidationWrapper, int>(
                (ref _, scope) => scope.Get(wrapperParameter),
                static () => ValidationWrapper.Plan.Root,
                0,
                childParameter,
                construction,
                [wrapperParameter],
                CallContract.Empty,
                [],
                null);
        var plan = new Plan<ValidationWrapped, int>(
            PlanNode.Then(
                PlanNode.Invoke(child),
                PlanNode.Lambda(
                    childParameter,
                    PlanNode.Then(construction, PlanNode.Lambda(wrapperParameter, wrapper)))));
        var probe = new Probe(typeof(Store<string>));

        // act
        var stripped = plan.RewriteWithoutCompiledMethods();
        var result = stripped.Validate(probe);

        // assert
        var invocation = Assert.IsType<ThenNode<ValidationWrapped, IStep<int>, int>>(stripped.Root);
        var capture = Assert.IsType<ThenNode<ValidationWrapped, ValidationWrapper, int>>(invocation.Continuation.Body);
        var strippedConstruction = Assert.IsType<ThenNode<ValidationWrapped, int, ValidationWrapper>>(capture.Source);
        Assert.NotSame(construction, strippedConstruction);
        Assert.False(strippedConstruction.Source.HasCompiledMethod);
        result.ThrowIfInvalid();
        Assert.Contains(typeof(Store<string>), probe.Queries);
    }

    [Fact]
    public void Validate_Should_KeepChildCoverage_When_OnlyTheWrapperPlanChanges()
    {
        // arrange
        var plan = ValidationWrapped.Plan;
        var original = FindWrapperCall(plan);
        var replacement = original.Update(
            PlanNode.Then(
                original.Plan!,
                PlanNode.Lambda(PlanNode.Parameter<int>("value"), PlanNode.Ok<ValidationWrapper, int>(42))));

        // act
        var result = plan.Replace(original, replacement).Validate(new Probe(typeof(Store<string>)));

        // assert
        Assert.NotSame(original, replacement);
        result.ThrowIfInvalid();
    }

    [Fact]
    public async Task Validate_Should_ReportTheChildService_When_AWrapperAndAHandwrittenCallBothReadTheInvoke()
    {
        // arrange
        var child =
            PlanNode.CallAsync<ValidationWrapped, ValidationTimed, int>(
                static (ref _, _) => new(),
                contract: new() { Services = [typeof(Clock)] });
        var childParameter = PlanNode.Parameter<IStep<int>>("child");
        var wrapperParameter = PlanNode.Parameter<ValidationWrapper>("wrapper");
        var construction =
            PlanNode.Ok<ValidationWrapped, ValidationWrapper>(
                (ref _, scope) => new(scope.Get(childParameter)),
                null,
                [childParameter]);
        var wrapper =
            PlanNode.CallWithChildArgument<ValidationWrapped, ValidationWrapper, int>(
                (ref _, scope) => scope.Get(wrapperParameter),
                static () => PlanNode.Ok<ValidationWrapper, int>(0),
                0,
                childParameter,
                construction,
                [wrapperParameter],
                CallContract.Empty,
                [],
                null);
        var run =
            PlanNode.CallAsync<ValidationWrapped, IStep<int>, int>(
                (ref _, scope) => scope.Get(childParameter),
                [childParameter],
                CallContract.Empty);
        var plan = new Plan<ValidationWrapped, int>(
            PlanNode.Then(
                PlanNode.Invoke(child),
                PlanNode.Lambda(
                    childParameter,
                    PlanNode.Then(
                        construction,
                        PlanNode.Lambda(
                            wrapperParameter,
                            PlanNode.Then(wrapper, PlanNode.Lambda(PlanNode.Parameter<int>("value"), run)))))));

        // act
        var result = plan.Validate(new Probe());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StepRuntime.Default.ExecuteAsync(plan, new ValidationWrapped(), default).AsTask()
        );

        // assert
        Assert.StartsWith("[FOAM904]", error.Message, StringComparison.Ordinal);
        Assert.Equal(typeof(Clock), Assert.Single(result.MissingServices).ServiceType);
    }

    [Fact]
    public void Validate_Should_ReportTheChildService_When_AHandwrittenCallConsumesTheInvoke()
    {
        // arrange
        var child =
            PlanNode.CallAsync<ValidationWrapped, ValidationRead<string>, int>(
                static (ref _, _) => new(),
                contract: new() { Services = [typeof(Store<string>)] });
        var parameter = PlanNode.Parameter<IStep<int>>("child");
        var run =
            PlanNode.CallAsync<ValidationWrapped, IStep<int>, int>(
                (ref _, scope) => scope.Get(parameter),
                [parameter],
                CallContract.Empty);
        var plan = new Plan<ValidationWrapped, int>(
            PlanNode.Then(PlanNode.Invoke(child), PlanNode.Lambda(parameter, run)));

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Equal(typeof(Store<string>), Assert.Single(result.MissingServices).ServiceType);
        Assert.Empty(result.UncheckedSteps);
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_AHandwrittenCallHasNoInvokeNode()
    {
        // arrange
        var plan = new Plan<ValidationWrapped, int>(
            PlanNode.Call<ValidationWrapped, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                static () => ValidationWrapper.Plan.Root));

        // act
        var result = plan.Validate(new Probe());

        // assert
        Assert.Single(result.UncheckedSteps);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public void Validate_Should_NotThrow_When_AUsingPlanHasAllItsServices()
    {
        // arrange
        var probe = new Probe(typeof(Store<string>));

        // act
        var result = ValidationUsing.Plan.Validate(probe);

        // assert
        result.ThrowIfInvalid();
        Assert.Contains(typeof(Store<string>), probe.Queries);
    }

    [Fact]
    public void Validate_Should_ReportUncheckedChild_When_TheWrapperIsTheRoot()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidationWrapper.Plan.Validate(probe);

        // assert
        var site = Assert.Single(result.UncheckedSteps);
        Assert.Equal(typeof(ValidationWrapper), site.StepType);
        Assert.NotNull(site.Location);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public void Validate_Should_ReportTheCallerSite_When_AWrapperReceivesAnOpaqueChild()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidationOpaqueCaller.Plan.Validate(probe);

        // assert
        var site = Assert.Single(
            result.UncheckedSteps,
            site => site.Location?.Path.EndsWith("ValidationOpaqueCaller.cs", StringComparison.Ordinal) == true);
        Assert.Equal(typeof(ValidationOpaqueCaller), site.StepType);
        Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);
    }

    [Fact]
    public void Validate_Should_ReportOneUncheckedSite_When_TwoDispatchesShareTheCallerLocation()
    {
        // arrange
        SourceLocation location = new("Consumer.cs", 5, 9);
        var contract = new CallContract { DispatchedChildInput = 0 };
        var first =
            PlanNode.CallAsync<ValidationWrapper, IStep<int>, int>(
                static (ref root, _) => root.Child,
                contract: contract);
        var second =
            PlanNode.CallAsync<ValidationWrapper, IStep<int>, int>(
                static (ref root, _) => root.Child,
                contract: contract);
        var wrapper = PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("value"), second));
        var call =
            PlanNode.Call<ValidationRoot, ValidationWrapper, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                wrapper,
                location: location);
        var plan = new Plan<ValidationRoot, int>(call);

        // act
        var result = plan.Validate(new Probe());
        var error = Assert.Throws<InvalidOperationException>(result.ThrowIfInvalid);

        // assert
        var site = Assert.Single(result.UncheckedSteps);
        Assert.Equal(typeof(ValidationWrapper), site.StepType);
        Assert.Equal(location, site.Location);
        Assert.Equal(2, error.Message.Split("The service requirements of", StringSplitOptions.None).Length);
    }

    [Fact]
    public void Validate_Should_ReportEachUncheckedSiteOnce_When_ARewrittenPlanRunsOneCalleeTwice()
    {
        // arrange
        var first =
            PlanNode.Call<ValidationRoot, ValidationOpaqueCaller, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                static () => ValidationOpaqueCaller.Plan.Root);
        var second =
            PlanNode.Call<ValidationRoot, ValidationOpaqueCaller, int>(
                static (ref _, _) => new(new ValidationRead<string>()),
                static () => ValidationOpaqueCaller.Plan.Root);
        var root = PlanNode.Then(first, PlanNode.Lambda(PlanNode.Parameter<int>("value"), second));
        var plan = new Plan<ValidationRoot, int>(root).Rewrite(new RebuildCallsVisitor());

        // act
        var result = plan.Validate(new Probe(typeof(Store<string>)));

        // assert
        Assert.Collection(
            result.UncheckedSteps,
            site => Assert.Equal(typeof(ValidationWrapper), site.StepType),
            site =>
            {
                Assert.Equal(typeof(ValidationOpaqueCaller), site.StepType);
                Assert.EndsWith("ValidationOpaqueCaller.cs", site.Location!.Value.Path, StringComparison.Ordinal);
            });
    }

    [Fact]
    public void Validate_Should_ReportTheVisibleChildOnce_When_OneWrapperForwardsItToAnother()
    {
        // arrange
        var probe = new Probe();

        // act
        var result = ValidationForwarded.Plan.Validate(probe);

        // assert
        var missing = Assert.Single(result.MissingServices);
        Assert.Equal(typeof(Store<string>), missing.ServiceType);
        var site = Assert.Single(missing.Steps);
        Assert.Equal(typeof(ValidationRead<string>), site.StepType);
        Assert.NotNull(site.Location);
        Assert.Empty(result.UncheckedSteps);
    }

    private static CallNode<ValidationWrapped, ValidationWrapper, int> FindWrapperCall(
        Plan<ValidationWrapped, int> plan)
    {
        var childCapture = Assert.IsType<ThenNode<ValidationWrapped, ValidationRead<string>, int>>(plan.Root);
        var invocation = Assert.IsType<ThenNode<ValidationWrapped, IStep<int>, int>>(childCapture.Continuation.Body);
        var capture = Assert.IsType<ThenNode<ValidationWrapped, ValidationWrapper, int>>(invocation.Continuation.Body);
        return Assert.IsType<CallNode<ValidationWrapped, ValidationWrapper, int>>(
            capture.Continuation.Body,
            exactMatch: false);
    }

    // The contract that the generator writes for a call of a leaf of another assembly.
    private static CallNode<ValidationRoot, ValidationRead<string>, int> CallImported(
        PlanNode leaf,
        SourceLocation location)
        => PlanNode.CallAsync<ValidationRoot, ValidationRead<string>, int>(
            static (ref _, _) => throw new NotSupportedException(),
            contract: new() { LeafPlan = () => leaf, HasCompleteServices = false },
            location: location);

    private static PlanNode CreateLeaf(CallContract contract)
        => PlanNode.LeafAsync<ValidationRead<string>, int>(
            static (ref _, _) => throw new NotSupportedException(),
            contract,
            []);

    private sealed class Probe(params Type[] registered) : IServiceProvider, IServiceProviderIsService
    {
        public HashSet<Type> Queries { get; } = [];

        public bool IsService(Type serviceType)
        {
            Assert.True(Queries.Add(serviceType));
            return registered.Contains(serviceType);
        }

        public object? GetService(Type serviceType) => throw new NotSupportedException();
    }

    private sealed class Provider(Probe? probe = null) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            Assert.Equal(typeof(IServiceProviderIsService), serviceType);
            return probe;
        }
    }
}

[Step]
internal sealed partial record ValidationRoot
{
    private IStep<int> Execute() => new ValidationNested().Then(_ => new ValidationRead<string>());
}

[Step]
internal sealed partial record ValidationNested
{
    private IStep<int> Execute() => new ValidationRead<string>().Then(_ => new ValidationTimed());
}

[Step]
internal sealed partial record ValidationRead<T>
{
    private int Execute(Store<T> store) => throw new NotSupportedException();
}

[Step]
internal sealed partial record ValidationTimed
{
    private ValueTask<int> Execute(Clock clock) => throw new NotSupportedException();
}

[Step]
internal sealed partial record ValidationWrapped
{
    private IStep<int> Execute() => new ValidationWrapper(new ValidationRead<string>());
}

[Step]
internal sealed partial record ValidationWrapper(IStep<int> Child)
{
    private IStep<int> Execute() => Child.Map(static value => value);
}

[Step]
internal sealed partial record ValidationThisWrapper(IStep<int> Child)
{
    private IStep<int> Execute() => this.Child.Map(static value => value);
}

[Step]
internal sealed partial record ValidationThisWrapped
{
    private IStep<int> Execute() => new ValidationThisWrapper(new ValidationRead<string>());
}

[Step]
internal sealed partial record ValidationConstant
{
    private int Execute() => 42;
}

[Step]
internal sealed partial record ValidationWrappedConstant
{
    private IStep<int> Execute() => new ValidationWrapper(new ValidationConstant());
}

[Step]
internal sealed partial record ValidationThisWrappedConstant
{
    private IStep<int> Execute() => new ValidationThisWrapper(new ValidationConstant());
}

[Step]
internal sealed partial record ValidationWrappedComposition
{
    private IStep<int> Execute() => new ValidationSecondChild(1, new ValidationReadComposition());
}

[Step]
internal sealed partial record ValidationSecondChild(int Offset, IStep<int> Child)
{
    private IStep<int> Execute() => Child.Map(value => value + Offset);
}

[Step]
internal sealed partial record ValidationReadComposition
{
    private IStep<int> Execute() => new ValidationRead<string>().Map(static value => value);
}

[Step]
internal sealed partial record ValidationUsing
{
    private IStep<int> Execute() => Flow.Using(new ValidationAcquire(), _ => new ValidationRead<string>());
}

[Step]
internal sealed partial record ValidationAcquire
{
    private ValidationLease Execute() => new();
}

internal sealed class ValidationLease : IDisposable
{
    public void Dispose() { }
}

[Step]
internal sealed partial record ValidationForwarded
{
    private IStep<int> Execute() => new ValidationOpaqueCaller(new ValidationRead<string>());
}

internal sealed class Store<T>;

internal sealed class Clock;
