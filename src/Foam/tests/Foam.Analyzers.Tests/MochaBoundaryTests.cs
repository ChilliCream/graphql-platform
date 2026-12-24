using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.Analyzers.Tests;

public class MochaBoundaryTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task HandleAsync_Should_ReportAMessageFault_When_TheImportedErrorCannotBeConverted(bool send, bool wait)
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var library = new CompilationTest(Library, "FaultyLibrary").Run();
        var application = new CompilationTest(Application, "Application", library.EmitReference(), withMocha: true);
        application.AddReference(MetadataReference.CreateFromFile(typeof(ServiceProvider).Assembly.Location));
        var compiled = application.Run();
        var context = new AssemblyLoadContext(nameof(MochaBoundaryTests), isCollectible: true);
        try
        {
            Load(library);
            var probe = Load(compiled).GetType("Application.Probe")!;
            var execute = probe.GetMethod("RunAsync")!
                .CreateDelegate<Func<bool, bool, CancellationToken, Task>>();

            // act
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => execute(send, wait, token));

            // assert
            Assert.Equal("Unexpected failure 'External.Unexpected' in Application.Lookup.", exception.Message);
            Assert.Empty(await compiled.AnalyzeAsync());
        }
        finally
        {
            context.Unload();
        }

        Assembly Load(RunResult run)
        {
            using var stream = new MemoryStream();
            var emit = run.Output.Emit(stream, cancellationToken: token);
            if (!emit.Success)
            {
                throw new InvalidOperationException(string.Join(Environment.NewLine, emit.Diagnostics));
            }

            stream.Position = 0;
            return context.LoadFromStream(stream);
        }
    }

    private const string Library = """
        using System.Threading.Tasks;
        using Foam;

        namespace External;

        public sealed record Unavailable;
        public sealed record Unexpected;

        [StepContract(typeof(Unavailable))]
        public sealed record Read(bool Wait) : IStep<int>
        {
            private static readonly Plan<Read, int> s_plan = new(
                PlanNode.LeafAsync<Read, int>(
                    static (ref step, context) => step.Execute(context),
                    CallContract.Empty,
                    []));

            IPlan<int> IStep<int>.Plan => s_plan;

            private async ValueTask<Result<int>> Execute(StepContext context)
            {
                if (Wait)
                {
                    await Task.Yield();
                }
                return Flow.Error(new Unexpected());
            }
        }

        public static class Steps
        {
            [StepFactory]
            public static Read Read(bool wait) => new(wait);
        }
        """;

    private const string Application = """
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using Microsoft.Extensions.DependencyInjection;
        using Mocha.Mediator;

        namespace Application;

        [Step]
        public sealed partial record Lookup(bool Wait) : IQuery<Lookup.Result>
        {
            private IStep<int> Execute() => External.Steps.Read(Wait);
        }

        public static class Probe
        {
            public static async Task RunAsync(bool send, bool wait, CancellationToken token)
            {
                var services = new ServiceCollection();
                services.AddMediator().AddApplicationSteps();
                await using var provider = services.BuildServiceProvider(validateScopes: true);
                await using var scope = provider.CreateAsyncScope();
                var message = new Lookup(wait);
                if (send)
                {
                    await scope.ServiceProvider.GetRequiredService<ISender>().QueryAsync(message, token);
                }
                else
                {
                    var handler = new Lookup.Handler(scope.ServiceProvider);
                    await handler.HandleAsync(message, token);
                }
            }
        }
        """;
}
