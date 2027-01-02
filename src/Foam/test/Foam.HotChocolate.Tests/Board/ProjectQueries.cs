using Foam.HostingFixtures.Domain;
using HotChocolate;
using HotChocolate.Types;
using HotChocolate.Types.Relay;

namespace Board;

[QueryType]
public static partial class ProjectQueries
{
    public static GetProjectById GetProject(int id) => new GetProjectById(id);

    public static FindProject GetMaybeProject(int id) => new FindProject(id);

    public static CountTasks GetTaskCount(int projectId) => new CountTasks(projectId);

    public static GetProjects GetAllProjects() => new GetProjects();

    public static FindProjects GetSelectedProjects(int[] ids) => new FindProjects(ids);

    public static GetProjectGrid GetGrid() => new GetProjectGrid();

    public static GetMarkedProject GetComposedProject(int id) => new GetMarkedProject(id);

    public static WaitForProject GetLateProject(int id) => new WaitForProject(id);

    public static async Task<GetProjectById> GetRequestedProjectAsync(int id, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
        return new GetProjectById(id);
    }

    public static ValueTask<GetProjectById> GetPreparedProjectAsync(int id) => new(new GetProjectById(id));

    public static GetSessionId GetFirstSession() => new GetSessionId();

    public static GetSessionId GetSecondSession() => new GetSessionId();

    [GraphQLName("byGlobalId")]
    public static GetProjectById GetProjectByGlobalId([ID<Project>] int id) => new GetProjectById(id);

    public static GetProjectById GetDefaultProject(ProjectStore projects, int id = 2)
        => new GetProjectById(projects.GetAll()[id - 1].Id);

    [GraphQLType<StringType>]
    public static GetProjectId GetIdText(string name) => new GetProjectId(name);

    [UpperCaseName]
    [MarkName]
    public static GetProjectById GetUpperCaseProject(int id) => new GetProjectById(id);

    /// <summary>
    /// The step is declared in a project that does not reference Hot Chocolate.
    /// </summary>
    public static GetPrice GetCurrentPrice() => new GetPrice();

    public static FindSupplierNumber GetSupplierNumber(int id) => new FindSupplierNumber(id);
}
