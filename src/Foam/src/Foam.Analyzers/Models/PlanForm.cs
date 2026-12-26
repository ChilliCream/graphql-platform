namespace Foam.Analyzers.Models;

internal enum PlanForm
{
    DynamicallyBuiltStep,
    Handwritten,
    Conditional,
    Switch,
    Pattern,
    Map,
    Lambda,
    MethodGroup,
    Query,
    Typed,
    ResourceFirst,
    ChildFirst,
    OrElse,
    WholeMapError,
    ErrorSwitch,
    MappedError,
    ConvertedMappedErrorArm,
    MappedErrorThrow,
    OrElseStep,
    ForEachUnit,
    ForEachArray,

    // A select that returns the name of the let clause before it, which lowering folds into one projection.
    SelectsLastLet
}
