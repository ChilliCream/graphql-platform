using HotChocolate;
using HotChocolate.Types;
using HotChocolate.Types.Relay;

namespace Board;

public static class ProjectOperations
{
    [Query]
    public static GetProjectById GetOperationProject(int id) => new GetProjectById(id);

    [Query]
    public static async Task<FindProjects> GetOperationProjectsAsync(int[] ids, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
        return new FindProjects(ids);
    }

    [Query]
    [UpperCaseName]
    [MarkName]
    public static GetProjectById GetUpperCaseOperationProject(int id) => new GetProjectById(id);

    [Query]
    [GraphQLName("operationByGlobalId")]
    public static GetProjectById GetOperationProjectByGlobalId([ID<Project>] int id) => new GetProjectById(id);

    [Query]
    [GraphQLType<StringType>]
    public static GetProjectId GetOperationIdText(string name) => new GetProjectId(name);
}
