using System.Reflection;
using System.Text.RegularExpressions;
using Xunit.Sdk;
using Xunit.v3;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Runs the examples of the guides and checks what the text next to them promises.
/// </summary>
public partial class GuideTests
{
    public static TheoryData<string> Syntaxes => ["Linq", "Fluent"];

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task ForEach_Should_StopAtTheFirstError_When_RunningTheExample(string syntax)
    {
        // arrange
        const string page = "composition/for-each";
        var project = CreateGuideProject(page, syntax)
            .AddComposition(
                "ReserveOrder(ImmutableArray<Line> Lines)",
                "ImmutableArray<string>",
                Example(page, syntax, "Orders.Write.Reserve(line)"));

        // act
        var output = await RunAsync(
            project,
            """
            foreach (var skus in new string[][] { ["C", "A"], ["A", "B", "C"] })
            {
                var log = new CallLog();
                var executor = new StepExecutor(new StepRuntime(log));
                var message = await executor.ExecuteAsync(new ReserveOrder([.. skus.Select(sku => new Line(sku))])) switch
                {
                    ImmutableArray<string> reserved => string.Join(", ", reserved),
                    OutOfStock missing => $"{missing.Sku} is out of stock"
                };
                Console.WriteLine($"{message} ({string.Join(", ", log.Calls.OfType<Orders.Write.Reserve>().Select(step => step.Line.Sku))})");
            }
            """);

        // assert
        Assert.Equal("C, A (C, A)\nB is out of stock (A, B)\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task WhenAll_Should_LetBothStepsWaitAtTheSameTime_When_RunningTheExample(string syntax)
    {
        // arrange
        const string page = "composition/when-all";
        var project = CreateGuideProject(page, syntax)
            .AddComposition("Summarize(int Id)", "string", Example(page, syntax, "Projects.CountMembers(Id)"));

        // act
        var output = await RunAsync(
            project,
            """
            var store = new ProjectStore();
            store.Save(new Project(4, "Draft", Writable: true));
            using var services = new ServiceCollection().AddSingleton(store).AddSingleton<ProjectApi>().BuildServiceProvider();
            foreach (var id in new[] { 4, 99 })
            {
                Console.WriteLine(await new StepExecutor(services).ExecuteAsync(new Summarize(id)) switch
                {
                    string summary => summary,
                    ProjectNotFound missing => $"Cannot find {missing.Id}"
                });
            }

            // Each step continues only after the other one has started.
            var fetching = new TaskCompletionSource();
            var counting = new TaskCompletionSource();
            var fetch = Projects.Fetch.Replace(async (step, _) =>
            {
                fetching.SetResult();
                await counting.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return new Project(step.Id, "Overlapping", Writable: true);
            });
            var count = Projects.CountMembers.Replace(async (_, _) =>
            {
                counting.SetResult();
                await fetching.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return 2;
            });
            var overlapping = await new StepExecutor(new StepRuntime(fetch, count)).ExecuteAsync(new Summarize(1));
            Console.WriteLine(overlapping.Value);
            """);

        // assert
        Assert.Equal("Draft, 12 members\nCannot find 99\nOverlapping, 2 members\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task ParallelForEach_Should_KeepTheOrderAndTheLimit_When_RunningTheExample(string syntax)
    {
        // arrange
        const string page = "composition/when-all";
        var project = CreateGuideProject(page, syntax)
            .AddComposition(
                "FetchProjects(ImmutableArray<int> Ids)",
                "ImmutableArray<Project>",
                Example(page, syntax, "maxDegreeOfParallelism: 8"));

        // act
        var output = await RunAsync(
            project,
            """
            var running = 0;
            var highest = 0;
            var full = new TaskCompletionSource();
            var fetch = Projects.Fetch.Replace(async (step, _) =>
            {
                var current = Interlocked.Increment(ref running);
                highest = Math.Max(highest, current);
                if (current == 8)
                {
                    full.TrySetResult();
                }

                await full.Task.WaitAsync(TimeSpan.FromSeconds(30));
                await Task.Yield();
                Interlocked.Decrement(ref running);
                return step.Id == 99 ? new ProjectNotFound(step.Id) : new Project(step.Id, $"P{step.Id}", Writable: true);
            });
            var executor = new StepExecutor(new StepRuntime(fetch));
            foreach (var ids in new int[][] { [.. Enumerable.Range(1, 12)], [1, 99, 3] })
            {
                Console.WriteLine(await executor.ExecuteAsync(new FetchProjects([.. ids])) switch
                {
                    ImmutableArray<Project> projects => string.Join(" ", projects.Select(project => project.Name)),
                    ProjectNotFound missing => $"Cannot find {missing.Id}"
                });
            }

            Console.WriteLine($"{highest} at once");
            """);

        // assert
        Assert.Equal("P1 P2 P3 P4 P5 P6 P7 P8 P9 P10 P11 P12\nCannot find 99\n8 at once\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Validate_Should_PrintTheDocumentedMessage_When_BothInputsAreInvalid(string syntax)
    {
        // arrange
        const string page = "errors/handling-errors";
        var project = CreateGuideProject(page, syntax)
            .AddComposition(
                "NewProject(string Name, string Owner)",
                "Project",
                Example(page, syntax, "Projects.Write.Add(Name, Owner)"));

        // act
        var output = await RunAsync(
            project,
            $$"""
            var ct = CancellationToken.None;
            using var services = new ServiceCollection().AddSingleton<ProjectStore>().BuildServiceProvider();
            var executor = new StepExecutor(services);
            foreach (var (name, owner) in new[] { ("Ab", "ada"), ("Launch", "ada@shop") })
            {
            {{Example(page, "", "static string Describe")}}
                Console.WriteLine(message);
            }
            """);

        // assert
        Assert.Contains("With `Ab` as the name and `ada` as the owner", Read(page), StringComparison.Ordinal);
        Assert.Equal(
            $"{Assert.Single(OutputBlock().Matches(Read(page))).Groups["text"].Value}Created Launch\n",
            output);
    }

    [Fact]
    public async Task Validate_Should_KeepTheGroupAsOneEntry_When_TheInnerGroupReplacesItsError()
    {
        // arrange
        const string page = "errors/handling-errors";
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition(
                "Flat(string Name, string Contact, string Owner)",
                "int",
                "Validate(Projects.CanUseName(Name), Validate(Projects.CanUseName(Contact), Projects.CanUseEmail(Owner))).Map((_, _) => 1)")
            .AddComposition(
                "CheckContact(string Contact, string Owner)",
                "(Unit, Unit)",
                Example(page, "", "new ContactRejected"))
            .AddComposition(
                "Grouped(string Name, string Contact, string Owner)",
                "int",
                "Validate(Projects.CanUseName(Name), new CheckContact(Contact, Owner)).Map((_, _) => 1)");

        // act
        var output = await RunAsync(
            project,
            """
            var executor = new StepExecutor();
            var flat = await executor.ExecuteAsync(new Flat("Ab", "Cd", "ada"));
            var grouped = await executor.ExecuteAsync(new Grouped("Ab", "Cd", "ada"));
            Console.WriteLine(flat is ValidationFailed all ? string.Join(", ", all.Errors.Select(error => error.GetType().Name)) : "");
            Console.WriteLine(grouped is ValidationFailed groups ? string.Join(", ", groups.Errors.Select(error => error.GetType().Name)) : "");
            """);

        // assert
        Assert.Equal("NameTooShort, NameTooShort, InvalidEmail\nNameTooShort, ContactRejected\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task OrElse_Should_CreateTheProject_When_OnlyTheLookupFindsNothing(string syntax)
    {
        // arrange
        const string page = "errors/handling-errors";
        var project = CreateGuideProject(page, syntax)
            .AddComposition(
                "EnsureProject(int Id)",
                "Project",
                Example(page, syntax, "Projects.Write.Create(missing.Id)"));

        // act
        var output = await RunAsync(
            project,
            """
            var store = new ProjectStore();
            store.Save(new Project(1, "Draft", Writable: true));
            using var services = new ServiceCollection().AddSingleton(store).BuildServiceProvider();
            foreach (var id in new[] { 1, 2 })
            {
                var log = new CallLog();
                var result = await new StepExecutor(new StepRuntime(log), services).ExecuteAsync(new EnsureProject(id));
                Console.WriteLine($"{result.Value.Name} ({string.Join(", ", log.Calls.Select(step => step.GetType().Name))})");
            }
            """);

        // assert
        Assert.Equal("Draft (EnsureProject, GetById)\nNew (EnsureProject, GetById, Create)\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Retry_Should_MakeFourAttempts_When_TheStoreStaysBusy(string syntax)
    {
        // arrange
        const string page = "errors/retry";
        var project = CreateGuideProject(page, syntax)
            .AddComposition("Open", "Lease", Example(page, syntax, "Transactions.Begin()"));

        // act
        var output = await RunAsync(
            project,
            """
            foreach (var busy in new[] { 2, 10 })
            {
                var store = new LeaseStore { BusyTries = busy };
                var clock = new FakeTimeProvider();
                using var services = new ServiceCollection().AddSingleton(store).BuildServiceProvider();
                var run = new StepExecutor(services).ExecuteAsync(Provide(new Open(), (TimeProvider)clock)).AsTask();
                while (!run.IsCompleted)
                {
                    clock.Advance(TimeSpan.FromSeconds(1));
                    await Task.Yield();
                }

                Console.WriteLine($"{(await run).IsOk} {store.Tries}");
            }
            """);

        // assert
        Assert.Equal("True 3\nFalse 4\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Retry_Should_FollowTheError_When_TheLimitIsTransient(string syntax)
    {
        // arrange
        const string page = "errors/retry";
        var project = CreateGuideProject(page, syntax)
            .AddComposition("Import(int Id)", "Project", Example(page, syntax, "error.IsTransient"));

        // act
        var output = await RunAsync(
            project,
            """
            foreach (var isTransient in new[] { true, false })
            {
                var source = new ImportSource();
                source.Errors.Enqueue(new RateLimited(isTransient, TimeSpan.Zero));
                source.Errors.Enqueue(new RateLimited(isTransient, TimeSpan.Zero));
                using var services = new ServiceCollection().AddSingleton(source).BuildServiceProvider();
                var result = await new StepExecutor(services).ExecuteAsync(new Import(1));
                Console.WriteLine($"{result.IsOk} {source.Calls}");
            }
            """);

        // assert
        Assert.Equal("True 3\nFalse 1\n", output);
    }

    [Fact]
    public async Task Retry_Should_MultiplyTheAttempts_When_TwoErrorsAreRetried()
    {
        // arrange
        const string page = "errors/retry";
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition("Import(int Id)", "Project", Example(page, "", "On<StoreBusy>(Recurs(1))"));

        // act
        var output = await RunAsync(
            project,
            """
            var limited = new RateLimited(IsTransient: true, RetryAfter: null);
            var source = new ImportSource();
            foreach (var error in new object[] { limited, limited, new StoreBusy(), limited, limited, limited, limited })
            {
                source.Errors.Enqueue(error);
            }

            using var services = new ServiceCollection().AddSingleton(source).BuildServiceProvider();
            var result = await new StepExecutor(services).ExecuteAsync(new Import(1));
            Console.WriteLine($"{result.IsOk} {source.Calls}");
            """);

        // assert
        Assert.Contains(
            "This example can call `Projects.Write.Import` up to six times.",
            Read(page),
            StringComparison.Ordinal);
        Assert.Equal("False 6\n", output);
    }

    [Fact]
    public async Task CountCalls_Should_CountAttemptsOrTheWholeCall_When_PlacedBeforeOrAfterRetry()
    {
        // arrange
        const string page = "wrapping-steps";
        var positions = Example(page, "", "// Counts every attempt.").Split("\n\n");
        Assert.Equal(2, positions.Length);
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition("CountAttempts", "Lease", positions[0])
            .AddComposition("CountOnce", "Lease", positions[1]);

        // act
        var output = await RunAsync(
            project,
            """
            foreach (var step in new IStep<Lease>[] { new CountAttempts(), new CountOnce() })
            {
                var counter = new Counter();
                using var services = new ServiceCollection()
                    .AddSingleton(counter)
                    .AddSingleton(new LeaseStore { BusyTries = 1 })
                    .BuildServiceProvider();
                var result = await new StepExecutor(services).ExecuteAsync(step);
                Console.WriteLine($"{result.IsOk} {counter.Calls}");
            }
            """);

        // assert
        Assert.Equal("True 2\nTrue 1\n", output);
    }

    [Theory]
    [InlineData("new LoadProjects([1, 2, 3, 4])")]
    [InlineData("new LoadProjectsAtOnce([1, 2, 3, 4])")]
    [InlineData("new LoadProjects([1, 2]).Then(_ => new LoadProjectsAtOnce([3, 4]))")]
    public async Task LimitCalls_Should_ReturnTheLimitError_When_ALoopMakesTooManyCalls(string expression)
    {
        // arrange
        const string page = "wrapping-steps";
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition("LoadAll", "ImmutableArray<Project>", expression);
        var registration = Example(page, "", "new CallBudget(20)").Replace("(20)", "(3)");

        // act
        var output = await RunAsync(
            project,
            $$"""
            var store = new ProjectStore();
            foreach (var id in Enumerable.Range(1, 4))
            {
                store.Save(new Project(id, $"P{id}", Writable: true));
            }

            var services = new ServiceCollection();
            services.AddSingleton(store).AddSingleton<ProjectApi>();
            {{registration}}
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var log = new CallLog();
            var executor = new StepExecutor(new StepRuntime(log), scope.ServiceProvider);
            IStep<ImmutableArray<Project>> step = new LoadAll();
            var result = await executor.ExecuteAsync(step);
            Console.WriteLine($"{result.Error.Value}: {log.Calls.OfType<Projects.Fetch>().Count()}");
            """);

        // assert
        Assert.Equal("CallLimitReached { Limit = 3 }: 3\n", output);
    }

    [Fact]
    public async Task LimitCalls_Should_CountEachAttempt_When_PlacedBeforeRetry()
    {
        // arrange
        const string page = "wrapping-steps";
        var positions = Example(page, "", "// Limits each attempt.").Split("\n\n");
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition("LimitAttempts", "Lease", positions[0])
            .AddComposition("LimitOnce", "Lease", positions[1]);

        // act
        var output = await RunAsync(
            project,
            """
            foreach (var step in new IStep<Lease>[] { new LimitAttempts(), new LimitOnce() })
            {
                var store = new LeaseStore { BusyTries = int.MaxValue };
                using var services = new ServiceCollection()
                    .AddSingleton(store)
                    .AddScoped(_ => new CallBudget(3))
                    .BuildServiceProvider();
                using var scope = services.CreateScope();
                var log = new CallLog();
                var executor = new StepExecutor(new StepRuntime(log), scope.ServiceProvider);
                var result = await executor.ExecuteAsync(step);
                var checks = log.Calls.OfType<Calls.Use>().Count();
                Console.WriteLine($"{result.Error.Value.GetType().Name}: calls={store.Tries}, checks={checks}");
            }
            """);

        // assert
        Assert.Equal("CallLimitReached: calls=3, checks=4\nStoreBusy: calls=5, checks=1\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task CountMiss_Should_KeepTheError_When_TheProjectIsMissing(string syntax)
    {
        // arrange
        const string page = "wrapping-steps";
        var project = CreateGuideProject(page, syntax)
            .AddComposition("Find(int Id)", "Project", Example(page, syntax, "Projects.CountMiss(missing.Id)"));

        // act
        var output = await RunAsync(
            project,
            """
            var counter = new Counter();
            var store = new ProjectStore();
            store.Save(new Project(1, "Draft", Writable: true));
            using var services = new ServiceCollection().AddSingleton(store).AddSingleton(counter).BuildServiceProvider();
            foreach (var id in new[] { 1, 99 })
            {
                var message = await new StepExecutor(services).ExecuteAsync(new Find(id)) switch
                {
                    Project project => project.Name,
                    ProjectNotFound missing => $"Cannot find {missing.Id}"
                };
                Console.WriteLine($"{message} ({counter.Calls})");
            }
            """);

        // assert
        Assert.Equal("Draft (0)\nCannot find 99 (1)\n", output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Transaction_Should_OpenANewOneForEachAttempt_When_TheCommitFails(string syntax)
    {
        // arrange
        const string page = "resources/transactions";
        var project = CreateGuideProject(page, syntax)
            .AddComposition(
                "RenameInTransaction(int Id, string Name)",
                "Project",
                Example(page, "", "Transaction(new StageRename(Id, Name))"));
        Assert.True(
            project.TryAddDeclarations(
                """
                public sealed class Lease(LeaseStore store) : IDisposable
                {
                    public Lease Join() => throw new NotSupportedException();

                    public void Stage(Project project) => store.Trace.Add("stage");

                    public bool Commit()
                    {
                        store.Trace.Add("commit");
                        return store.FailedCommits-- <= 0;
                    }

                    public void Dispose() => store.Trace.Add("release");
                }

                public sealed class LeaseStore
                {
                    public int FailedCommits { get; set; }

                    public List<string> Trace { get; } = [];

                    public Lease? TryOpen()
                    {
                        Trace.Add("begin");
                        return new Lease(this);
                    }
                }
                """));

        // act
        var output = await RunAsync(
            project,
            """
            var projects = new ProjectStore();
            projects.Save(new Project(1, "Draft", Writable: true));
            projects.Save(new Project(2, "Locked", Writable: false));
            foreach (var (id, failures) in new[] { (1, 1), (1, 9), (2, 0) })
            {
                var leases = new LeaseStore { FailedCommits = failures };
                using var services = new ServiceCollection().AddSingleton(projects).AddSingleton(leases).BuildServiceProvider();
                var message = await new StepExecutor(services).ExecuteAsync(new RenameInTransaction(id, "Launch")) switch
                {
                    Project project => project.Name,
                    var other => other.Error switch
                    {
                        AccessDenied => "denied",
                        CommitFailed => "commit failed",
                        _ => "unexpected"
                    }
                };
                Console.WriteLine($"{message}: {string.Join(", ", leases.Trace)}");
            }
            """);

        // assert
        Assert.Equal(
            """
            Launch: begin, stage, commit, release, begin, stage, commit, release
            commit failed: begin, stage, commit, release, begin, stage, commit, release, begin, stage, commit, release
            denied: begin, release

            """.ReplaceLineEndings("\n"),
            output);
    }

    [Theory]
    [InlineData("AddDiagnosticEventListener<FetchListener>")]
    [InlineData("new StepRuntime(new FetchListener(logger))")]
    public async Task Listener_Should_WriteTheDocumentedLog_When_TheProjectDoesNotExist(string registration)
    {
        // arrange
        const string page = "observing-steps";
        var project = CreateGuideProject(page, "Fluent");
        Assert.True(project.TryAddDeclarations(
            """
            public sealed class ConsoleLogger<T> : ILogger<T>
            {
                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

                public bool IsEnabled(LogLevel logLevel) => true;

                public void Log<TState>(
                    LogLevel logLevel,
                    EventId eventId,
                    TState state,
                    Exception? exception,
                    Func<TState, Exception?, string> formatter)
                {
                    Console.WriteLine($"{(logLevel == LogLevel.Warning ? "warn" : "info")}: {typeof(T).FullName}[{eventId.Id}]");
                    Console.WriteLine($"      {formatter(state, exception)}");
                }
            }
            """));
        var example = Example(page, "", registration);
        var program = example.StartsWith("services.", StringComparison.Ordinal)
            ? $$"""
                var services = new ServiceCollection();
                services.AddSingleton<ProjectStore>().AddSingleton<ProjectApi>();
                services.AddSingleton(typeof(ILogger<>), typeof(ConsoleLogger<>));
                {{example}}
                using var provider = services.BuildServiceProvider();
                using var scope = provider.CreateScope();
                var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
                """
            : $$"""
                var logger = new ConsoleLogger<FetchListener>();
                using var services = new ServiceCollection()
                    .AddSingleton<ProjectStore>()
                    .AddSingleton<ProjectApi>()
                    .BuildServiceProvider();
                {{example}}
                """;

        // act
        var output = await RunAsync(project, $"{program}\nawait executor.ExecuteAsync(new FindProject(99));");

        // assert
        var expected = OutputBlock()
            .Matches(Read(page))
            .Select(match => match.Groups["text"].Value)
            .Single(text => text.Contains("FetchListener", StringComparison.Ordinal));
        Assert.Equal(Elapsed().Replace(expected, "took"), Elapsed().Replace(output, "took"));
    }

    [Theory]
    [InlineData(
        "WithTracing",
        "Projects.Fetch in NotifyRename: ok\nProjects.SendRenameMail in NotifyRename: ok\nNotifyRename in no span: ok\n"
            + "Projects.Fetch in NotifyRename: ProjectTracker.ProjectNotFound\nNotifyRename in no span: ProjectTracker.ProjectNotFound\n")]
    [InlineData(
        "step => step.Type == typeof(Projects.Fetch)",
        "Projects.Fetch in no span: ok\nProjects.Fetch in no span: ProjectTracker.ProjectNotFound\n")]
    public async Task Tracing_Should_RecordTheDescribedSpans_When_UsingTheDocumentedRegistration(
        string registration,
        string expected)
    {
        // arrange
        const string page = "observing-steps";
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition(
                "NotifyRename(int Id)",
                "Unit",
                "Projects.Fetch(Id).Then(project => Projects.SendRenameMail(project))");

        // act
        var output = await RunAsync(
            project,
            $$"""
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "ChilliCream.Foam",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = span => Console.WriteLine(
                    $"{span.DisplayName} in {span.Parent?.DisplayName ?? "no span"}: {span.GetTagItem("error.type") ?? "ok"}")
            };
            ActivitySource.AddActivityListener(listener);

            var store = new ProjectStore();
            store.Save(new Project(1, "Draft", Writable: true));
            var services = new ServiceCollection();
            services.AddSingleton(store).AddSingleton<ProjectApi>().AddSingleton<ProjectMailer>();
            {{Example(page, "", registration)}}
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();
            await executor.ExecuteAsync(new NotifyRename(1));
            await executor.ExecuteAsync(new NotifyRename(99));
            """);

        // assert
        Assert.Equal(expected, output);
    }

    [Fact]
    public async Task Metrics_Should_CountRunsByStepAndError_When_UsingTheDocumentedRegistration()
    {
        // arrange
        const string page = "observing-steps";
        var project = CreateGuideProject(page, "Fluent")
            .AddComposition(
                "NotifyRename(int Id)",
                "Unit",
                "Projects.Fetch(Id).Then(project => Projects.SendRenameMail(project))");

        // act
        var output = await RunAsync(
            project,
            $$"""
            using System.Diagnostics.Metrics;

            var store = new ProjectStore();
            store.Save(new Project(1, "Draft", Writable: true));
            var services = new ServiceCollection();
            services.AddSingleton(store).AddSingleton<ProjectApi>().AddSingleton<ProjectMailer>();
            {{Example(page, "", "WithMetrics")}}
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();

            // The meter is shared by every test in the process. Count only this program's runs.
            var collecting = new AsyncLocal<bool>();
            var runs = new List<string>();
            using var listener = new MeterListener();
            listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == Telemetry.MeterName && instrument.Name == "foam.step.duration")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
            {
                if (collecting.Value)
                {
                    var attributes = tags.ToArray().ToDictionary();
                    runs.Add($"{attributes["foam.step.type"]}: {attributes.GetValueOrDefault("error.type") ?? "ok"}");
                }
            });
            listener.Start();
            collecting.Value = true;
            await executor.ExecuteAsync(new NotifyRename(1));
            await executor.ExecuteAsync(new NotifyRename(99));
            collecting.Value = false;
            foreach (var (outcome, count) in runs.CountBy(run => run).OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                Console.WriteLine($"{outcome}: {count}");
            }
            """);

        // assert
        Assert.Equal(
            "ProjectTracker.NotifyRename: ProjectTracker.ProjectNotFound: 1\n"
                + "ProjectTracker.NotifyRename: ok: 1\n"
                + "ProjectTracker.Projects.Fetch: ProjectTracker.ProjectNotFound: 1\n"
                + "ProjectTracker.Projects.Fetch: ok: 1\n"
                + "ProjectTracker.Projects.SendRenameMail: ok: 1\n",
            output);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Testing_Should_PassEveryTest_When_RunningTheTestsOfThePage(string syntax)
    {
        // arrange
        const string page = "testing";
        var examples = GuideExample.ReadAll(Read(page)).Where(example => example.Syntax.Length == 0 || example.Syntax == syntax);
        var written = examples.Sum(example => TestMarker().Count(example.Code));
        var project = CreateGuideProject(page, syntax).AddExample(Example(page, "", "FakeTimeProvider"));

        // act
        var passed = await RunTestsAsync(
            project.Compile(),
            // This test compiles against the steps of the test project, which exist only in memory here.
            except: "RenameConditionTests");

        // assert
        Assert.Equal(written, passed + 1);
    }

    [Theory]
    [MemberData(nameof(Syntaxes))]
    public async Task Testing_Should_ReportTheMissingCheck_When_CompilingTheSourceOfTheBuildTest(string syntax)
    {
        // arrange
        var test = Example("testing", syntax, "FoamCompilation.Verify");
        var source = test.Split("\"\"\"")[1];
        var project = CreateGuideProject("testing", syntax).AddExample(source);

        // act
        var issue = Assert.Single(await project.Compile().Run().AnalyzeAsync());

        // assert
        Assert.Contains($"Assert.Equal(\"{issue.Id}\", diagnostic.Id);", test, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Testing_Should_HoldTheCheck_When_TheReplacementWaits()
    {
        // arrange
        var project = CreateGuideProject("testing", "Fluent");
        var test = project
            .AddExample(
                $$"""
                using ProjectTracker;

                {{Example("testing", "", "Task.Delay(TimeSpan.FromSeconds(30)")}}
                {{Example("testing", "", "new Pause()")}}
                var lookup = Projects.GetById.Replace((step, _) => new(new Project(step.Id, "Draft", Writable: false)));
                var run = new StepExecutor(new StepRuntime(held, lookup)).ExecuteAsync(new RenameProject(1, "Launch")).AsTask();
                try
                {
                    await pause.Reached.WaitAsync(TimeSpan.FromSeconds(30));
                    Console.WriteLine($"{run.IsCompleted}");
                }
                finally
                {
                    pause.Release();
                }
                Console.WriteLine($"{await run is AccessDenied}");

                using var cancellation = new CancellationTokenSource();
                var waiting = new StepExecutor(new StepRuntime(slow, lookup))
                    .ExecuteAsync(new RenameProject(1, "Launch"), cancellation.Token)
                    .AsTask();
                cancellation.Cancel();
                Console.WriteLine($"{await Task.WhenAny(waiting) == waiting && waiting.IsCanceled}");
                """)
            .Compile();
        test.Add(
            """
            namespace ProjectTracker.Tests;

            public static class ProjectChecks
            {
                public static StepReplacement Denied { get; } = Projects.CanWrite.Replace((step, _) => new(new AccessDenied(step.Project.Id)));

                public static IStep<Project> Work => Projects.GetById(1);
            }
            """,
            "ProjectChecks.cs");

        // act
        var output = await RunProgramAsync(test);

        // assert
        Assert.Equal("False\nTrue\nTrue\n", output);
    }

    private static Task<string> RunAsync(GuideProject project, string program)
        => RunProgramAsync(project.AddExample($"using ProjectTracker;\n\n{program}").Compile());

    /// <summary>
    /// Runs the xUnit tests that the compilation declares, and returns their number.
    /// </summary>
    private static async Task<int> RunTestsAsync(CompilationTest compilation, string? except = null)
    {
        var run = compilation.Run();
        run.AssertValid();
        using var stream = new MemoryStream();
        Assert.True(run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken).Success);
        var tests = Assembly
            .Load(stream.ToArray())
            .GetTypes()
            .Where(type => type.Name != except)
            .SelectMany(type => type.GetMethods())
            .Where(method => method.IsDefined(typeof(FactAttribute)))
            .ToArray();
        foreach (var test in tests)
        {
            await using var tracker = new DisposalTracker();
            var rows = new List<object?[]>();
            foreach (var data in ExtensibilityPointFactory.GetMethodDataAttributes(test))
            {
                rows.AddRange((await data.GetData(test, tracker)).Select(row => row.GetData()));
            }

            if (test.IsDefined(typeof(TheoryAttribute)))
            {
                Assert.NotEmpty(rows);
            }

            foreach (var row in rows.DefaultIfEmpty([]))
            {
                if (test.Invoke(Activator.CreateInstance(test.DeclaringType!), row) is Task task)
                {
                    await task;
                }
            }
        }

        return tests.Length;
    }

    [GeneratedRegex(@"took \S+")]
    private static partial Regex Elapsed();

    [GeneratedRegex(@"^\s*\[(Fact|Theory)\]$", RegexOptions.Multiline)]
    private static partial Regex TestMarker();
}
