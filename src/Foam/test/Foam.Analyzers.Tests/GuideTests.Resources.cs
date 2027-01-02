namespace Foam.Analyzers.Tests;

public partial class GuideTests
{
    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task NestedOperations_Should_SaveNothing_When_TheSecondRenameFails(string syntax)
    {
        var output = await RunRenameAsync(syntax, "RenameBoth");

        Assert.Equal("ProjectNotFound: Draft, missing\nbegin, release\n", output);
    }

    [Fact]
    public async Task NestedTransactions_Should_KeepTheInnerChange_When_TheOuterOneFails()
    {
        var output = await RunRenameAsync("Fluent", "RenameSeparately");

        Assert.Equal("ProjectNotFound: Launch, missing\nbegin, begin, commit, release, release\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task JoinedTransaction_Should_SaveAllOrNothing_When_OperationsNest(string syntax)
    {
        var project = CreateGuideProject("resources/transactions", syntax)
            .AddComposition(
                "RenameWithFallback",
                "Project",
                """
                JoinedTransaction(
                    JoinedTransaction(new StageRename(1, "Half").Then(new StageRename(3, "Missing")))
                        .OrElse(error => error switch
                        {
                            ProjectNotFound => new StageRename(2, "Fallback"),
                            _ => error
                        }))
                """);
        var output = await RunAsync(
            project,
            """
            var projects = new ProjectStore();
            using var services = new ServiceCollection()
                .AddSingleton(projects)
                .AddSingleton<LeaseStore>()
                .BuildServiceProvider();
            var executor = new StepExecutor(services);
            projects.Save(new Project(1, "One", Writable: true));
            projects.Save(new Project(2, "Two", Writable: true));
            var missing = await executor.ExecuteAsync(new RenameJoined(1, 3, "Launch"));
            Console.WriteLine($"{missing.Error is ProjectNotFound { Id: 3 }}: {projects.Find(1)?.Name}");
            var handled = await executor.ExecuteAsync(new RenameWithFallback());
            Console.WriteLine($"{handled.Error is CommitFailed}: {projects.Find(1)?.Name}, {projects.Find(2)?.Name}");
            var success = await executor.ExecuteAsync(new RenameJoined(1, 2, "Launch"));
            Console.WriteLine($"{success.IsOk}: {projects.Find(1)?.Name}, {projects.Find(2)?.Name}");
            """);

        Assert.Equal("True: One\nTrue: One, Two\nTrue: Launch, Launch\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task JoinedTransaction_Should_PreventCommit_When_TheJoinedWorkThrowsOrIsCanceled(string syntax)
    {
        var project = CreateGuideProject("resources/transactions", syntax);
        Assert.True(
            project.TryAddDeclarations(
                """
                public static partial class Transactions
                {
                    [Step]
                    public readonly partial record struct Interrupt(bool Cancel)
                    {
                        private void Execute(CancellationTokenSource source, CancellationToken cancellationToken)
                        {
                            if (Cancel)
                            {
                                source.Cancel();
                                cancellationToken.ThrowIfCancellationRequested();
                            }

                            throw new InvalidOperationException("Interrupted");
                        }
                    }
                }
                """));
        var output = await RunAsync(
            project,
            """
            var projects = new ProjectStore();
            projects.Save(new Project(1, "Draft", Writable: true));
            var store = new LeaseStore(projects);
            foreach (var cancel in new[] { false, true })
            {
                using var source = new CancellationTokenSource();
                using var services = new ServiceCollection()
                    .AddSingleton(projects)
                    .AddSingleton(store)
                    .AddSingleton(source)
                    .BuildServiceProvider();
                var executor = new StepExecutor(services);
                using var outer = store.TryOpen()!;
                var work = JoinedTransaction(new StageRename(1, "Launch").Then(Transactions.Interrupt(cancel)));
                try
                {
                    await executor.ExecuteAsync(Provide(work, outer), source.Token);
                }
                catch (InvalidOperationException exception) when (exception.Message == "Interrupted")
                {
                    Console.WriteLine("Exception");
                }
                catch (OperationCanceledException) when (source.IsCancellationRequested)
                {
                    Console.WriteLine("Canceled");
                }

                var result = await executor.ExecuteAsync(Transactions.Commit(outer));
                Console.WriteLine($"{result.Error is CommitFailed}: {projects.Find(1)?.Name}");
            }
            """);

        Assert.Equal("Exception\nTrue: Draft\nCanceled\nTrue: Draft\n", output);
    }

    [Fact]
    public async Task JoinedTransaction_Should_StartFreshOnly_When_TheRetryWrapsTheOuterTransaction()
    {
        var project = CreateGuideProject("resources/transactions", "Fluent");
        Assert.True(
            project.TryAddDeclarations(
                """
                public static partial class Transactions
                {
                    [Step]
                    public readonly partial record struct FailOnce
                    {
                        private Result<Unit> Execute(Counter counter)
                        {
                            counter.RecordCall();
                            return counter.Calls == 1 ? Error(new StoreBusy()) : Ok();
                        }
                    }
                }
                """));
        var output = await RunAsync(
            project,
            """
            foreach (var retryOuter in new[] { false, true })
            {
                var projects = new ProjectStore();
                projects.Save(new Project(1, "Draft", Writable: true));
                var counter = new Counter();
                using var services = new ServiceCollection()
                    .AddSingleton(projects)
                    .AddSingleton<LeaseStore>()
                    .AddSingleton(counter)
                    .BuildServiceProvider();
                var executor = new StepExecutor(services);
                var inner = JoinedTransaction(new StageRename(1, "Launch").Do(Transactions.FailOnce()));
                var retry = On<StoreBusy>(Recurs(1));
                IStep<Project> operation = retryOuter
                    ? JoinedTransaction(inner.Then(Projects.GetById(1))).Retry(retry)
                    : JoinedTransaction(inner.Retry(retry).Then(Projects.GetById(1)));
                var result = await executor.ExecuteAsync(operation);
                var outcome = result.IsOk ? result.Value.Name : result.Error.Value.GetType().Name;
                Console.WriteLine($"{counter.Calls}: {outcome}, {projects.Find(1)?.Name}");
            }
            """);

        Assert.Equal("2: CommitFailed, Draft\n2: Draft, Launch\n", output);
    }

    [Fact]
    public async Task AfterCommit_Should_ClearTheCacheOnce_When_TheFirstCommitFails()
    {
        var output = await RunAsync(
            CreateTransactionProject("resources/after-commit", "Fluent"),
            """
            var leases = new LeaseStore { FailedCommits = 1 };
            using var services = leases.CreateServices();
            await new StepExecutor(services).ExecuteAsync(new RenameAndClear(1, "Launch"));
            Console.WriteLine(leases.Projects.Find(1)?.Name ?? "missing");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);

        Assert.Equal("Launch\nbegin, release, begin, commit, release, clear 1\n", output);
    }

    [Fact]
    public async Task AfterCommit_Should_ClearTheCache_When_TheCallerCancelsDuringTheCommit()
    {
        var output = await RunAsync(
            CreateTransactionProject("resources/after-commit", "Fluent"),
            """
            var leases = new LeaseStore();
            using var services = leases.CreateServices();
            using var source = new CancellationTokenSource();
            var commit = Transactions.Commit.Replace(async (step, context) =>
            {
                var result = await step.RunAsync(context);
                source.Cancel();
                return Transactions.Commit.Result.From(result);
            });
            await new StepExecutor(new StepRuntime(commit), services)
                .ExecuteAsync(new RenameAndClear(1, "Launch"), source.Token);
            Console.WriteLine($"Canceled: {source.IsCancellationRequested}, saved: {leases.Projects.Find(1)?.Name}");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);

        Assert.Equal("Canceled: True, saved: Launch\nbegin, commit, release, clear 1\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task RenameAndNotify_Should_KeepTheCommittedResult_When_TheNotificationFails(string syntax)
    {
        // arrange
        var project = CreateTransactionProject("resources/after-commit", syntax);

        // act
        var output = await RunAsync(
            project,
            """
            var leases = new LeaseStore { FailedCommits = 1 };
            using var services = leases.CreateServices();
            var executor = new StepExecutor(services);
            var first = await executor.ExecuteAsync(new RenameAndNotify(1, "First"));
            var second = await executor.ExecuteAsync(new RenameAndNotify(1, "Launch"));
            Console.WriteLine($"{first.Error is CommitFailed}: {second.Value.Name}");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);

        // assert
        Assert.Equal("True: Launch\nbegin, release, begin, commit, release, notify Launch\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Outbox_Should_StoreTheMessageOnlyWithTheChange_When_TheCommitFailsOrSucceeds(string syntax)
    {
        var output = await RunAsync(
            CreateTransactionProject("resources/after-commit", syntax),
            """
            var leases = new LeaseStore { FailedCommits = 1 };
            using var services = leases.CreateServices();
            var executor = new StepExecutor(services);
            var first = await executor.ExecuteAsync(new RenameAndAnnounce(1, "First"));
            Console.WriteLine($"{first.Error is CommitFailed}: {leases.Projects.Find(1)?.Name}, {leases.Outbox.Count}");
            var second = await executor.ExecuteAsync(new RenameAndAnnounce(1, "Launch"));
            var message = (ProjectRenamed)leases.Outbox.Single();
            Console.WriteLine($"{second.IsOk}: {leases.Projects.Find(1)?.Name}, {message.Id}, {message.Name}");
            """);

        Assert.Equal("True: Draft, 0\nTrue: Launch, 1, Launch\n", output);
    }

    [Fact]
    public async Task ProjectLock_Should_LetOnlyOneRunIn_When_TheKeyIsTheSame()
    {
        var output = await RunWithProjectHeldAsync(
            """
            var second = executor.ExecuteAsync(TimedRename(1)).AsTask();
            var other = await executor.ExecuteAsync(TimedRename(2));
            Console.WriteLine($"{other.IsOk}, {second.IsCompleted}, {entries}");
            release.SetResult();
            Console.WriteLine($"{(await first).IsOk}, {(await second).IsOk}, {entries}");
            """);

        Assert.Equal("True, False, 1\nTrue, True, 2\n", output);
    }

    [Fact]
    public async Task ProjectLock_Should_BeFreeAgain_When_TheWorkFailsOrTheWaitIsCanceled()
    {
        var output = await RunWithProjectHeldAsync(
            """
            using var source = new CancellationTokenSource();
            var waiting = executor.ExecuteAsync(TimedRename(1), source.Token).AsTask();
            source.Cancel();
            try
            {
                await waiting;
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested)
            {
                Console.WriteLine($"Canceled, {entries}");
            }

            release.SetResult();
            await first;
            writable = false;
            var failed = await executor.ExecuteAsync(new RenameLocked(1, "Denied"));
            writable = true;
            var next = await executor.ExecuteAsync(new RenameLocked(1, "Launch"));
            Console.WriteLine($"{failed.Error is AccessDenied}, {next.IsOk}, {entries}");
            """);

        Assert.Equal("Canceled, 1\nTrue, True, 3\n", output);
    }

    [Fact]
    public async Task ProjectLock_Should_ReturnTimedOut_When_AnOperationTakesTheSameKeyTwice()
    {
        var project = CreateGuideProject("resources/locks", "Fluent")
            .AddComposition(
                "LockTwice(int Id)",
                "Project",
                "Projects.GetById(Id).WithProjectLock(Id).WithProjectLock(Id)");
        var output = await RunAsync(
            project,
            """
            using var services = new ServiceCollection().AddSingleton<ProjectLocks>().BuildServiceProvider();
            var clock = new FakeTimeProvider();
            var executor = new StepExecutor(services);
            var run = executor.ExecuteAsync(Provide(new LockTwice(1), (TimeProvider)clock)).AsTask();
            clock.Advance(TimeSpan.FromSeconds(1));
            var result = await run.WaitAsync(TimeSpan.FromSeconds(30));
            Console.WriteLine($"{result.Error.Value is TimedOut}");
            """);

        Assert.Equal("True\n", output);
    }

    private static Task<string> RunWithProjectHeldAsync(string program)
        => RunAsync(
                CreateGuideProject("resources/locks", "Fluent"),
                $$"""
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var entries = 0;
                var writable = true;
                var lookup = Projects.GetById.Replace(async (step, _) =>
                {
                    if (step.Id == 1 && Interlocked.Increment(ref entries) == 1)
                    {
                        entered.SetResult();
                        await release.Task;
                    }

                    return new Project(step.Id, "Draft", writable);
                });
                using var services = new ServiceCollection()
                    .AddSingleton<ProjectLocks>()
                    .AddSingleton<LeaseStore>()
                    .BuildServiceProvider();
                var executor = new StepExecutor(new StepRuntime(lookup), services);
                var clock = new FakeTimeProvider();
                IStep<Project> TimedRename(int id) => Provide(new RenameLocked(id, "Launch"), (TimeProvider)clock);
                var first = executor.ExecuteAsync(TimedRename(1)).AsTask();
                await entered.Task;
                {{program}}
                """)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    private static GuideProject CreateTransactionProject(string page, string syntax)
    {
        var project = CreateGuideProject(page, syntax);
        Assert.True(
            project.TryAddDeclarations(
                """
                public sealed class Lease(LeaseStore store) : IDisposable
                {
                    private readonly List<Action> _changes = [];

                    public Lease Join() => throw new NotSupportedException();

                    public void Stage(Project project) => _changes.Add(() => store.Projects.Save(project));

                    public void AddMessage(object message) => _changes.Add(() => store.Outbox.Add(message));

                    public bool Commit()
                    {
                        if (store.FailedCommits > 0)
                        {
                            store.FailedCommits--;
                            return false;
                        }

                        store.Trace.Add("commit");
                        _changes.ForEach(change => change());
                        return true;
                    }

                    public void Dispose() => store.Trace.Add("release");
                }

                public sealed class ProjectNotifier(LeaseStore store)
                {
                    public Task SendAsync(Project project, CancellationToken cancellationToken)
                    {
                        store.Trace.Add($"notify {project.Name}");
                        throw new HttpRequestException();
                    }
                }

                public sealed class ProjectCache(LeaseStore store)
                {
                    public void Remove(int id) => store.Trace.Add($"clear {id}");
                }

                public sealed class LeaseStore
                {
                    public ProjectStore Projects { get; } = new();
                    public List<string> Trace { get; } = [];
                    public List<object> Outbox { get; } = [];
                    public int FailedCommits { get; set; }

                    public Lease? TryOpen()
                    {
                        Trace.Add("begin");
                        return new Lease(this);
                    }

                    public ServiceProvider CreateServices()
                    {
                        Projects.Save(new Project(1, "Draft", Writable: true));
                        return new ServiceCollection()
                            .AddSingleton(Projects)
                            .AddSingleton(this)
                            .AddSingleton<ProjectCache>()
                            .AddSingleton<ProjectNotifier>()
                            .BuildServiceProvider();
                    }
                }
                """));
        return project;
    }

    private static Task<string> RunRenameAsync(string syntax, string operation)
        => RunAsync(
            CreateTransactionProject("resources/transactions", syntax),
            $$"""
            var leases = new LeaseStore();
            using var services = leases.CreateServices();
            var result = await new StepExecutor(services).ExecuteAsync(new {{operation}}(1, 2, "Launch"));
            var error = result.Error is ProjectNotFound { Id: 2 } ? "ProjectNotFound" : "unexpected";
            Console.WriteLine($"{error}: {leases.Projects.Find(1)?.Name}, {leases.Projects.Find(2)?.Name ?? "missing"}");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);
}
