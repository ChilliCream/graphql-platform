namespace HotChocolate.Fusion.Planning.Search;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SerialPlannerSearchCollection
{
    public const string Name = "Serial planner search";
}
