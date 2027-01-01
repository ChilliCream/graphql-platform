using Foam;
using Foam.AotTests;
using Foam.Testing;

await RunAsync_Should_UseTheRewrittenLeaf_When_ThePlanIsRewritten();
await RunAsync_Should_ShareTheOriginalPlan_When_TheCallerIsRewritten();
await RunAsync_Should_RecoverTheDeclaredError_When_TheSourceFails();
await RunAsync_Should_ResumeBothPlans_When_AnAsyncLeafSuspends();
await RunAsync_Should_PreserveQueryValuesAndReleaseOnce_When_UsingALease();
await RunAsync_Should_RecordBothAttempts_When_ADeclaredFailureIsRetried();
await RunAsync_Should_CollectInOrder_When_ForEachRunsAFluentStep();
await RunAsync_Should_Join_When_WhenAllRunsAFluentStep();
await RunAsync_Should_CollectInOrder_When_ParallelForEachRunsAFluentStep();
await RunAsync_Should_CollectEveryError_When_ValidateRunsGeneratedSteps();
await RunAsync_Should_KeepTheSelectedOutcome_When_AResultBranchRunsAStep();
await RunAsync_Should_ReplaceBothCalls_When_APrivateMethodRunsTwice();
await MapErrorMarkerProbe.VerifyAsync();
await StackFrameProbe.VerifyAsync();
await ListenerProbe.VerifyAsync();
await StartupCheckProbe.VerifyAsync();
RetryPipeline.Plan.Validate(new RegistrationProbe()).ThrowIfInvalid();

static async Task RunAsync_Should_UseTheRewrittenLeaf_When_ThePlanIsRewritten()
{
    // arrange
    var request = new Constant(7);
    var rewritten = Rewrite(Constant.Plan);

    // act
    var originalResult = await request.RunAsync(default);
    var rewrittenResult = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

    // assert
    CheckResults("Sync leaf", originalResult, rewrittenResult, 7, 40);
}

static async Task RunAsync_Should_ShareTheOriginalPlan_When_TheCallerIsRewritten()
{
    // arrange
    var request = new SyncPipeline(7);
    var rewritten = Rewrite(SyncPipeline.Plan);

    // act
    var originalResult = await new StepExecutor().ExecuteAsync<int>(request);
    var rewrittenResult = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

    // assert
    CheckResults("Then", originalResult, rewrittenResult, 8, 41);
    Check("Shared plan after rewrite", 8, (await new StepExecutor().ExecuteAsync<int>(new SyncPipeline(7))).Value);
}

static async Task RunAsync_Should_RecoverTheDeclaredError_When_TheSourceFails()
{
    // arrange
    var request = new RecoveryPipeline(7);
    var rewritten = Rewrite(RecoveryPipeline.Plan);

    // act
    var originalResult = await new StepExecutor().ExecuteAsync<int>(request);
    var rewrittenResult = await StepRuntime.Default.ExecuteAsync(rewritten, request, default);

    // assert
    CheckResults("Recover", originalResult, rewrittenResult, 7, 40);
}

static async Task RunAsync_Should_ResumeBothPlans_When_AnAsyncLeafSuspends()
{
    // arrange
    var originalResume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var rewrittenResume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var rewritten = Rewrite(AsyncPipeline.Plan);

    // act
    var original = new StepExecutor().ExecuteAsync<int>(new AsyncPipeline(7, originalResume.Task));
    var replacement = new AsyncPipeline(7, rewrittenResume.Task);
    var pending = StepRuntime.Default.ExecuteAsync(rewritten, replacement, default);

    // assert
    Check("Original async plan before release", false, original.IsCompleted);
    Check("Rewritten async plan before release", false, pending.IsCompleted);
    originalResume.SetResult();
    rewrittenResume.SetResult();
    CheckResults("Async leaf", await original, await pending, 9, 40);
}

static async Task RunAsync_Should_PreserveQueryValuesAndReleaseOnce_When_UsingALease()
{
    // arrange
    var originalLease = new Lease(7);
    var rewrittenLease = new Lease(7);
    var rewritten = Rewrite(ResourceQuery.Plan);

    // act
    var originalResult = await new StepExecutor().ExecuteAsync<int>(new ResourceQuery(originalLease));
    var rewrittenResult = await StepRuntime.Default.ExecuteAsync(rewritten, new ResourceQuery(rewrittenLease), default);

    // assert
    CheckResults("Using / two-value query", originalResult, rewrittenResult, 78, 441);
    Check("Original release count", 1, originalLease.Releases);
    Check("Rewritten release count", 1, rewrittenLease.Releases);
    Console.WriteLine($"Using releases: {originalLease.Releases} -> {rewrittenLease.Releases}");
}

static async Task RunAsync_Should_RecordBothAttempts_When_ADeclaredFailureIsRetried()
{
    // arrange
    var log = new CallLog();

    // act
    var result = await new StepRuntime(log).ExecuteAsync(new RetryPipeline(), default);

    // assert
    Check("Retry failure", new Missing(), result.Error.Value);
    var attempts = log.Calls.Count(static step => step is Values.RejectValue);
    Check("Retry attempts", 2, attempts);
    Console.WriteLine($"Retry attempts: {attempts}");
}

static async Task RunAsync_Should_CollectInOrder_When_ForEachRunsAFluentStep()
{
    // arrange
    var step = Flow.ForEach(new[] { 3, 1, 2 }, static value => new Constant(value));

    // act
    var result = await new StepExecutor().ExecuteAsync(step);

    // assert
    var values = string.Join(", ", result.Value);
    Check("ForEach result", "3, 1, 2", values);
    Console.WriteLine($"ForEach: {values}");
}

static async Task RunAsync_Should_Join_When_WhenAllRunsAFluentStep()
{
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var step = Flow.WhenAll(Values.ReadLater(7, resume.Task), new Constant(8));
    var pending = new StepExecutor().ExecuteAsync(step);
    Check("WhenAll before release", false, pending.IsCompleted);
    resume.SetResult();
    var result = await pending;
    Check("WhenAll tuple", (7, 8), result.Value);
    Console.WriteLine($"WhenAll: {result.Value}");
}

static async Task RunAsync_Should_CollectEveryError_When_ValidateRunsGeneratedSteps()
{
    // arrange
    var plans = new[] { ValidatePipeline.Plan, ValidatePipeline.Plan.WithoutCompiledMethods() };

    foreach (var plan in plans)
    {
        // act
        var succeeded = await StepRuntime.Default.ExecuteAsync(plan, new ValidatePipeline(1, 2, 3), default);
        var failed = await StepRuntime.Default.ExecuteAsync(plan, new ValidatePipeline(-1, 2, -3), default);

        // assert
        var errors = ((ValidationFailed)failed.Error.Value).Errors;
        var rejected = string.Join(", ", errors.Select(static error => ((Negative)error).Value));
        Check("Validate value", 6, succeeded.Value);
        Check("Validate errors", "-1, -3", rejected);
        Console.WriteLine($"Validate: {succeeded.Value}; rejected {rejected}");
    }
}

static async Task RunAsync_Should_KeepTheSelectedOutcome_When_AResultBranchRunsAStep()
{
    // arrange
    var plan = ResultBranch.Plan;
    Check("Result branch compiled", true, plan.Root.HasCompiledMethod);

    foreach (var variant in new[] { plan, plan.WithoutCompiledMethods() })
    {
        // act
        var failed = await StepRuntime.Default.ExecuteAsync(variant, new ResultBranch(-1), default);
        var value = await StepRuntime.Default.ExecuteAsync(variant, new ResultBranch(0), default);
        var converted = await StepRuntime.Default.ExecuteAsync(variant, new ResultBranch(7), default);

        // assert
        Check("Wrapped branch error", new Missing(), failed.Error.Value);
        Check("Wrapped branch error tag", typeof(Missing), failed.Error.Type);
        Check("Value branch", 17, value.Value);
        Check("Converted branch", 7, converted.Value);
        Console.WriteLine($"Result branch: {failed.Error.Type.Name}, {value.Value}, {converted.Value}");
    }
}

static async Task RunAsync_Should_ReplaceBothCalls_When_APrivateMethodRunsTwice()
{
    // arrange
    var request = new PrivatePipeline(7);
    var plan = PrivatePipeline.Plan;
    var walked = plan.WithoutCompiledMethods();
    var replacement = Values.ReadValue.Replace(static (step, _) => new(step.Value + 10)).In<PrivatePipeline>(call: 1);
    var runtime = new StepRuntime(replacement);

    // act
    var compiledResult = await runtime.ExecuteAsync(plan, request, default);
    var walkedResult = await runtime.ExecuteAsync(walked, request, default);

    // assert
    Check("Private pipeline compiled", true, plan.Root.HasCompiledMethod);
    Check("Private pipeline walked", false, walked.Root.HasCompiledMethod);
    Check("Compiled private calls", 28, compiledResult.Value);
    Check("Walked private calls", 28, walkedResult.Value);
    Console.WriteLine($"Private calls: {compiledResult.Value}, {walkedResult.Value}");
}

static async Task RunAsync_Should_CollectInOrder_When_ParallelForEachRunsAFluentStep()
{
    var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var step = Flow.ParallelForEach(new[] { 3, 1, 2 }, value => Values.ReadLater(value, resume.Task), 2);
    var pending = new StepExecutor().ExecuteAsync(step);
    Check("ParallelForEach before release", false, pending.IsCompleted);
    resume.SetResult();
    var result = await pending;
    var values = string.Join(", ", result.Value);
    Check("ParallelForEach result", "3, 1, 2", values);
    Console.WriteLine($"ParallelForEach: {values}");
}

static Plan<TRoot, int> Rewrite<TRoot>(Plan<TRoot, int> plan) where TRoot : IStep<int>
{
    var visitor = new ReplaceFirstRead();
    var rewritten = plan.Rewrite(visitor);
    Check("Call replacements", 1, visitor.Replacements);
    return rewritten;
}

static void CheckResults(string scenario, Result<int> original, Result<int> rewritten, int expected, int replacement)
{
    Check(scenario, expected, original.Value);
    Check($"{scenario} after rewrite", replacement, rewritten.Value);
    Console.WriteLine($"{scenario}: {original.Value} -> {rewritten.Value}");
}

static void Check<TValue>(string scenario, TValue expected, TValue actual) where TValue : notnull
{
    if (!EqualityComparer<TValue>.Default.Equals(expected, actual))
    {
        throw ThrowHelper.Unexpected(scenario, expected, actual);
    }
}
