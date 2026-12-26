using Foam.HostingFixtures.Domain;
using HotChocolate;
using HotChocolate.Types;
using HotChocolate.Types.Relay;
using static Board.Steps;
using static Foam.HostingFixtures.Domain.Steps;

namespace Board;

[QueryType]
public static partial class ProjectQueries
{
    public static GetProjectById GetProject(int id) => GetProjectById(id);

    public static FindProject GetMaybeProject(int id) => FindProject(id);

    public static CountTasks GetTaskCount(int projectId) => CountTasks(projectId);

    public static GetProjects GetAllProjects() => GetProjects();

    public static FindProjects GetSelectedProjects(int[] ids) => FindProjects(ids);

    public static GetProjectGrid GetGrid() => GetProjectGrid();

    public static GetMarkedProject GetComposedProject(int id) => GetMarkedProject(id);

    public static WaitForProject GetLateProject(int id) => WaitForProject(id);

    public static async Task<GetProjectById> GetRequestedProjectAsync(int id, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken);
        return GetProjectById(id);
    }

    public static ValueTask<GetProjectById> GetPreparedProjectAsync(int id) => new(GetProjectById(id));

    public static GetSessionId GetFirstSession() => GetSessionId();

    public static GetSessionId GetSecondSession() => GetSessionId();

    [GraphQLName("byGlobalId")]
    public static GetProjectById GetProjectByGlobalId([ID<Project>] int id) => GetProjectById(id);

    public static GetProjectById GetDefaultProject(ProjectStore projects, int id = 2)
        => GetProjectById(projects.GetAll()[id - 1].Id);

    [GraphQLType<StringType>]
    public static GetProjectId GetIdText(string name) => GetProjectId(name);

    [UpperCaseName]
    [MarkName]
    public static GetProjectById GetUpperCaseProject(int id) => GetProjectById(id);

    /// <summary>
    /// The step is declared in a project that does not reference Hot Chocolate.
    /// </summary>
    public static GetPrice GetCurrentPrice() => GetPrice();

    public static FindSupplierNumber GetSupplierNumber(int id) => FindSupplierNumber(id);
}
