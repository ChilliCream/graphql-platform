namespace Foam.Analyzers.Generators;

// A computation over the variables it reads, as a method body and as the delegate of a node.
internal readonly record struct ScopedCompute(string Body, string Function, Slot[] Reads)
{
    // The prefix of a body that calls a member of the composition.
    public const string Receiver = "self.";

    public bool UsesReceiver { get; init; }

    public bool ReadsPrivateInputs { get; init; }

    public string Arguments(string? location = null)
        => Function
        + (location is null ? "" : $", {location}")
        + (
            Reads.Length == 0
                ? ""
                : $", parametersRead: [{string.Join(", ", Reads.Select(static slot => slot.Field).Distinct(StringComparer.Ordinal))}]");
}
