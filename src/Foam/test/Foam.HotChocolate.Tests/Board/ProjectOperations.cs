using HotChocolate;
using HotChocolate.Types;
using HotChocolate.Types.Relay;
using static Board.Steps;

namespace Board;

public static class ProjectOperations
{
    [Query]
    public static GetProjectById GetOperationProject(int id) => GetProjectById(id);

    [Query]
    public static async Task<FindProjects> GetOperationProjectsAsync(int[] ids, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
        return FindProjects(ids);
    }

    [Query]
    [UpperCaseName]
    [MarkName]
    public static GetProjectById GetUpperCaseOperationProject(int id) => GetProjectById(id);

    [Query]
    [GraphQLName("operationByGlobalId")]
    public static GetProjectById GetOperationProjectByGlobalId([ID<Project>] int id) => GetProjectById(id);

    [Query]
    [GraphQLType<StringType>]
    public static GetProjectId GetOperationIdText(string name) => GetProjectId(name);
}
