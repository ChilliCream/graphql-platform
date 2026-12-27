using CookieCrumble;
using HotChocolate.Execution;
using HotChocolate.Fetching;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.HotChocolate.Tests;

/// <summary>
/// Tests steps that load through a DataLoader that Hot Chocolate generates in the same project.
/// </summary>
public sealed class DataLoaderStepTests
{
    // Each task names the project ids of the call that loaded it.
    private const string Source = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using GreenDonut;
        using HotChocolate;
        using HotChocolate.Types;
        using static Board.Steps;
        using static Foam.Flow;

        [assembly: Module("BoardTypes")]

        namespace Board;

        public sealed record Project(int Id);

        public static class TaskLoaders
        {
            [DataLoader]
            internal static async Task<Dictionary<int, string>> GetTaskByProjectIdAsync(
                IReadOnlyList<int> projectIds,
                CancellationToken cancellationToken)
            {
                await Task.Yield();
                return projectIds.ToDictionary(id => id, id => $"{id} of {string.Join(", ", projectIds.Order())}");
            }
        }

        [Step]
        public readonly partial record struct GetProjectTask(int ProjectId)
        {
            private async Task<string> Execute(ITaskByProjectIdDataLoader tasks, CancellationToken cancellationToken)
                => await tasks.LoadAsync(ProjectId, cancellationToken) ?? "none";
        }

        [Step]
        public sealed partial record GetTasks(ImmutableArray<int> ProjectIds)
        {
            private IStep<ImmutableArray<string>> Execute() => ParallelForEach(ProjectIds, id => GetProjectTask(id));
        }

        [QueryType]
        public static partial class Queries
        {
            public static Project GetProject(int id) => new(id);

            public static GetTasks GetAllTasks() => GetTasks([1, 2, 3]);
        }

        [ObjectType<Project>]
        public static partial class ProjectNode
        {
            public static GetProjectTask GetTask([Parent] Project project) => GetProjectTask(project.Id);
        }
        """;

    [Fact]
    public async Task Execute_Should_LoadAllKeysInOneCall_When_StepsOfSeveralParentsUseADataLoader()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "{ first: project(id: 1) { task } second: project(id: 2) { task } }",
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "first": {
                  "task": "1 of 1, 2"
                },
                "second": {
                  "task": "2 of 1, 2"
                }
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_LoadAllKeysInOneCall_When_ParallelForEachRunsTheStep()
    {
        // arrange
        var executor = await CreateExecutorAsync();

        // act
        var result = await executor.ExecuteAsync("{ allTasks }", TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "allTasks": [
                  "1 of 1, 2, 3",
                  "2 of 1, 2, 3",
                  "3 of 1, 2, 3"
                ]
              }
            }
            """);
    }

    // A batch waits half a second for more keys, so a slow machine does not split it.
    private static Task<IRequestExecutor> CreateExecutorAsync()
        => TestSchema.CreateExecutorAsync(
            static builder =>
                builder.AddDefaultBatchDispatcher(
                    new BatchDispatcherOptions { BatchSettleTimeUs = 500_000, MaxBatchWaitTimeUs = 0 }),
            Source);
}
