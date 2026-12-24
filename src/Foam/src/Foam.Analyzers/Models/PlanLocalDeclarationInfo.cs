namespace Foam.Analyzers.Models;

/// <summary>
/// A variable that the plan binds. The position is relative to the method start.
/// </summary>
internal readonly record struct PlanLocalDeclarationInfo(string Name, int Position, PlanRole Role, int Child)
{
    public ValueReference Reference => new(Name, Position);

    public ParameterTypeInfo? ParameterType { get; init; }
}
