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

    [Fact]
    public async Task AfterCommit_Should_ClearTheCacheOnce_When_TheFirstCommitFails()
    {
        var output = await RunAsync(
            CreateTransactionProject("resources/after-commit", "Fluent"),
            """
            var leases = new LeaseStore { FailedCommits = 1 };
            using var services = leases.CreateServices();
            await new StepExecutor(services).ExecuteAsync(RenameAndClear(1, "Launch"));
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
            var commit = Projects.Commit.Replace(async (step, context) =>
            {
                var result = await step.RunAsync(context);
                source.Cancel();
                return Projects.Commit.Result.From(result);
            });
            await new StepExecutor(new StepRuntime(commit), services)
                .ExecuteAsync(RenameAndClear(1, "Launch"), source.Token);
            Console.WriteLine($"Canceled: {source.IsCancellationRequested}, saved: {leases.Projects.Find(1)?.Name}");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);

        Assert.Equal("Canceled: True, saved: Launch\nbegin, commit, release, clear 1\n", output);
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
            var first = await executor.ExecuteAsync(RenameAndAnnounce(1, "First"));
            Console.WriteLine($"{first.Error is CommitFailed}: {leases.Projects.Find(1)?.Name}, {leases.Outbox.Count}");
            var second = await executor.ExecuteAsync(RenameAndAnnounce(1, "Launch"));
            var message = (ProjectRenamed)leases.Outbox.Single();
            Console.WriteLine($"{second.IsOk}: {leases.Projects.Find(1)?.Name}, {message.Id}, {message.Name}");
            """);

        Assert.Equal("True: Draft, 0\nTrue: Launch, 1, Launch\n", output);
    }

    private static GuideProject CreateTransactionProject(string page, string syntax)
    {
        var project = CreateGuideProject(page, syntax);
        Assert.True(project.TryAddDeclarations(
            """
            public sealed class Lease(LeaseStore store) : IDisposable
            {
                private readonly List<Action> _changes = [];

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
            var result = await new StepExecutor(services).ExecuteAsync({{operation}}(1, 2, "Launch"));
            var error = result.Error is ProjectNotFound { Id: 2 } ? "ProjectNotFound" : "unexpected";
            Console.WriteLine($"{error}: {leases.Projects.Find(1)?.Name}, {leases.Projects.Find(2)?.Name ?? "missing"}");
            Console.WriteLine(string.Join(", ", leases.Trace));
            """);
}
