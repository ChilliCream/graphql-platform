using HotChocolate.Types;
using static Board.Steps;

namespace Board;

[QueryType]
public sealed partial class InstanceQueries
{
    public GetProjectById GetInstanceProject(int id) => GetProjectById(id);
}
