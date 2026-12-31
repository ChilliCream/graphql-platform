using HotChocolate.Types;

namespace Board;

[QueryType]
public sealed partial class InstanceQueries
{
    public GetProjectById GetInstanceProject(int id) => new GetProjectById(id);
}
