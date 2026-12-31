using System.Reflection;
using System.Runtime.Loader;
using Foam.Testing;

namespace Foam.Analyzers.Tests;

public sealed partial class RecoveringWrapperTests
{
    private const string Application = """
        using System;
        using System.Collections.Immutable;
        using System.Threading.Tasks;
        using Foam;
        using Foam.Resilience;
        using Shop;
        using static App.SExtensions;
        using static Foam.Flow;
        using static Shop.SExtensions;
        namespace App;

        public sealed record Page<T>(ImmutableArray<T> Items);

        public static partial class S
        {
            [Step] public readonly partial record struct GetPage(int Id)
            {
                private async Task<Result<Page<Entry>>> Execute()
                {
                    await Task.Yield();
                    return Id == 1 ? Ok(new Page<Entry>([new(Id)])) : Error(new Broken(Id));
                }
            }
            [Step] public readonly partial record struct Throw
            {
                private static readonly InvalidOperationException s_exception = new("broken");

                private Result<Entry> Execute() => throw s_exception;
            }
        }

        // The second entry never arrives.
        public static partial class S
        {
            [Step] public readonly partial record struct WaitForEntry(int Id)
            {
                private async Task<Result<Entry>> Execute(System.Threading.CancellationToken cancellationToken)
                {
                    if (Id == 2)
                    {
                        await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
                    }
                    return Id < 9 ? Ok(new Entry(Id)) : Error(new NotFound(Id));
                }
            }
            [Step] public sealed partial record Limited<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next.Timeout(TimeSpan.FromMilliseconds(500));
            }
        }

        [Step] public sealed partial record ReadLimited(int Id)
        {
            private IStep<string> Execute()
                => from found in OrNull(Limited(WaitForEntry(Id)))
                   select found == null ? "null" : "entry " + found.Id;
        }
        [Step] public sealed partial record ReadEntry(int Id)
        {
            private IStep<string> Execute()
                => from found in OrNull(
                       from signedIn in SignIn(Id)
                       from entry in GetEntry(Id)
                       where CanWrite(entry)
                       select entry)
                   select found == null ? "null" : "entry " + found.Id;
        }
        [Step] public sealed partial record ReadUnlisted(int Id)
        {
            private IStep<string> Execute()
                => OrNull(from entry in new Unlisted(Id) where CanWrite(entry) select entry)
                    .Map(found => found == null ? "null" : "entry " + found.Id);
        }
        [Step] public sealed partial record ReadPage(int Id)
        {
            private IStep<string> Execute()
                => from page in OrNull(from page in GetPage(Id) where Check(Id) select page)
                   select page == null ? "null" : "items " + page.Items.Length;
        }
        [Step] public sealed partial record ReadThrow(int Id)
        {
            private IStep<string> Execute()
                => OrNull(from signedIn in SignIn(Id) from entry in Throw() select entry).Map(_ => "value");
        }

        public static class Host
        {
            public static async Task<string[]> RunAsync()
            {
                var executor = new StepExecutor();
                Result<Entry?> direct = await executor.ExecuteAsync(OrNull(new Unlisted(2)));
                return
                [
                    $"generic {direct.IsOk} {direct.Value?.Id.ToString() ?? "null"}",
                    "guest " + Describe(await executor.ExecuteAsync(OrGuest(GetEntry(9)))),
                    "guest " + Describe(await executor.ExecuteAsync(OrGuest(GetEntry(1))))
                ];
            }

            // The wrapper handles every error, so its result has no other case.
            private static string Describe(Shop.S.OrGuest.Result result) => result switch { Entry entry => $"{entry.Id}" };
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_ReturnNullForEveryError_When_AWrapperHandlesAll(bool isImported)
    {
        // arrange
        var library = new CompilationTest(Domain, "Shop", withResilience: true);
        library.Add(s_catchAllWrappers, "Wrappers.cs");
        var produced = library.Run();
        produced.AssertValid();
        if (!isImported)
        {
            library.Add(Application, "Application.cs");
        }
        var run = isImported
            ? new CompilationTest(
                Application,
                reference: produced.EmitReference(metadataOnly: true),
                withResilience: true).Run()
            : library.Run();
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var context = new AssemblyLoadContext(nameof(RecoveringWrapperTests), isCollectible: true);
        try
        {
            if (isImported)
            {
                Load(context, produced);
            }
            var assembly = Load(context, run);

            // act and assert
            Assert.Equal("null, entry 1, null, null", await CompareAsync(assembly, "ReadEntry", 0, 1, 2, 9));
            Assert.Equal("entry 1, null", await CompareAsync(assembly, "ReadUnlisted", 1, 2));
            Assert.Equal("items 1, null, null", await CompareAsync(assembly, "ReadPage", 1, 2, 3));
            Assert.Equal("entry 1, null, null", await CompareAsync(assembly, "ReadLimited", 1, 2, 9));
            Assert.Equal("InvalidOperationException", await CompareAsync(assembly, "ReadThrow", 1));
            var execute = assembly.GetType("App.Host", throwOnError: true)!.GetMethod("RunAsync")!;
            Assert.Equal(["generic True null", "guest 2", "guest 1"], await (Task<string[]>)execute.Invoke(null, [])!);
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<string> CompareAsync(Assembly assembly, string step, params int[] ids)
    {
        var type = assembly.GetType("App." + step, throwOnError: true)!;
        var compare = typeof(RecoveringWrapperTests)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Single(static method => method is { Name: nameof(CompareAsync), IsGenericMethodDefinition: true })
            .MakeGenericMethod(type);
        var outcomes = new List<string>();
        foreach (var id in ids)
        {
            outcomes.Add(await (Task<string>)compare.Invoke(null, [Activator.CreateInstance(type, id)])!);
        }
        return string.Join(", ", outcomes);
    }

    private static async Task<string> CompareAsync<TStep>(TStep step) where TStep : IStep<string>
    {
        var plan = (Plan<TStep, string>)step.Plan;
        var report = await PlanParity.CompareAsync(plan, () => new(step, new StepContext()));
        Assert.True(report.HasCompiledRoot);
        Assert.Empty(report.Differences);
        try
        {
            var result = await StepRuntime.Default.RunAsync(plan, step, new StepContext());
            return result.Value;
        }
        catch (InvalidOperationException exception) when (exception.Message == "broken")
        {
            return nameof(InvalidOperationException);
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join('\n', emission.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
