using Foam.Analyzers.Models;
using static Foam.Analyzers.Helpers.CompositionOperationFlags;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// The composition operations by name, each once. A site that tests for a name asks the table for the property that it
/// means, so that the lists of names cannot drift apart.
/// </summary>
internal static class CompositionOperationTable
{
    private static readonly CompositionOperation s_then = new(
        "Then",
        PlanOperationKind.Bind,
        Fluent | Continuation | Projection | Combinator | ComposedArgument);

    private static readonly CompositionOperation s_do = new(
        "Do",
        PlanOperationKind.Do,
        Fluent | Continuation | Projection | Combinator | ComposedArgument);

    private static readonly CompositionOperation s_map = new(
        "Map",
        PlanOperationKind.Bind,
        Fluent | Projection | Combinator);

    private static readonly CompositionOperation s_mapError = new(
        "MapError",
        PlanOperationKind.Fallback,
        Fluent | ErrorHandler | Combinator);

    private static readonly CompositionOperation s_orElse = new(
        "OrElse",
        PlanOperationKind.Fallback,
        Fluent | ErrorHandler | Combinator | ComposedArgument);

    private static readonly CompositionOperation s_when = new(
        "When",
        PlanOperationKind.When,
        Fluent | Combinator | ComposedArgument);

    private static readonly CompositionOperation s_ifNull = new(
        "IfNull",
        PlanOperationKind.IfNull,
        Fluent | Combinator);

    private static readonly CompositionOperation s_finally = new(
        "Finally",
        PlanOperationKind.Finally,
        Fluent | Combinator | ComposedArgument);

    private static readonly CompositionOperation s_where = new(
        "Where",
        PlanOperationKind.Where,
        Combinator | ComposedArgument);

    private static readonly CompositionOperation s_select = new("Select", PlanOperationKind.Select, Combinator);

    private static readonly CompositionOperation s_selectMany = new(
        "SelectMany",
        PlanOperationKind.From,
        Combinator | ComposedArgument);

    private static readonly CompositionOperation s_ok = new("Ok", PlanOperationKind.Ok, FlowFunction | LeafOutcome);

    private static readonly CompositionOperation s_error = new(
        "Error",
        PlanOperationKind.Fail,
        FlowFunction | LeafOutcome);

    private static readonly CompositionOperation s_provide = new(
        "Provide",
        PlanOperationKind.Provide,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_using = new(
        "Using",
        PlanOperationKind.Using,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_forEach = new(
        "ForEach",
        PlanOperationKind.ForEach,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_parallelForEach = new(
        "ParallelForEach",
        PlanOperationKind.ParallelForEach,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_whenAll = new(
        "WhenAll",
        PlanOperationKind.WhenAll,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_validate = new(
        "Validate",
        PlanOperationKind.Validate,
        FlowFunction | ComposedArgument);

    private static readonly CompositionOperation s_choice = new(
        "Choice",
        PlanOperationKind.Choice,
        FlowFunction | ComposedArgument);

    public static IReadOnlyList<CompositionOperation> All { get; } =
    [
        s_then,
        s_do,
        s_map,
        s_mapError,
        s_orElse,
        s_when,
        s_ifNull,
        s_finally,
        s_where,
        s_select,
        s_selectMany,
        s_ok,
        s_error,
        s_provide,
        s_using,
        s_forEach,
        s_parallelForEach,
        s_whenAll,
        s_validate,
        s_choice
    ];

    public static CompositionOperation? Find(string? name)
        => name switch
        {
            "Then" => s_then,
            "Do" => s_do,
            "Map" => s_map,
            "MapError" => s_mapError,
            "OrElse" => s_orElse,
            "When" => s_when,
            "IfNull" => s_ifNull,
            "Finally" => s_finally,
            "Where" => s_where,
            "Select" => s_select,
            "SelectMany" => s_selectMany,
            "Ok" => s_ok,
            "Error" => s_error,
            "Provide" => s_provide,
            "Using" => s_using,
            "ForEach" => s_forEach,
            "ParallelForEach" => s_parallelForEach,
            "WhenAll" => s_whenAll,
            "Validate" => s_validate,
            "Choice" => s_choice,
            _ => null
        };

    public static bool Has(string? name, CompositionOperationFlags flags)
        => Find(name) is { } operation && (operation.Flags & flags) == flags;
}
