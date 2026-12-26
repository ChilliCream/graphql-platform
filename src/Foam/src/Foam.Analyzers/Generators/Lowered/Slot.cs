using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Generators;

// A variable of a lowered plan and the parameter node that holds it.
internal sealed record Slot(string Name, string Type, string Field)
{
    // Prepared calls may have a more specific factory return type than their plan parameter.
    public string? FactoryReturnType { get; init; }

    public EquatableArray<string> SourceErrors { get; init; }

    public string CaptureType => FactoryReturnType ?? Type;

    // The generated slot holds a dynamic value. The semantic read knows it for the variables that are declared.
    public bool IsDynamic { get; init; }

    // Where the method declares the variable of this slot. A generated slot has none.
    public int Declaration { get; init; } = -1;

    public Slot? Tuple { get; init; }

    public string Item { get; init; } = "";
}
