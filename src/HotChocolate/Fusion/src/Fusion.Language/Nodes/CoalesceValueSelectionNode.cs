using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a value selection that evaluates its branches in order and selects the first
/// branch that produces a value that is neither null nor absent.
/// Each branch is an <see cref="IValueSelectionNode"/>, and a valid coalesce must contain
/// at least two branches.
/// </summary>
public sealed class CoalesceValueSelectionNode : IValueSelectionNode
{
    public CoalesceValueSelectionNode(ImmutableArray<IValueSelectionNode> branches)
        : this(null, branches)
    {
    }

    public CoalesceValueSelectionNode(Location? location, ImmutableArray<IValueSelectionNode> branches)
    {
        if (branches.Length < 2)
        {
            throw new ArgumentException(
                "A coalesce value selection must have at least two branches.",
                nameof(branches));
        }

        if (branches.Any(b => b.Kind is FieldSelectionMapSyntaxKind.ChoiceValueSelection
            or FieldSelectionMapSyntaxKind.CoalesceValueSelection))
        {
            throw new ArgumentException(
                "A coalesce value selection cannot contain a choice or another coalesce value selection.",
                nameof(branches));
        }

        Location = location;
        Branches = branches;
    }

    /// <inheritdoc />
    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.CoalesceValueSelection;

    /// <inheritdoc />
    public Location? Location { get; }

    /// <summary>
    /// Gets the branches in evaluation order. The first branch that produces a value that is
    /// neither null nor absent is selected.
    /// </summary>
    public ImmutableArray<IValueSelectionNode> Branches { get; }

    /// <inheritdoc />
    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes() => Branches;

    /// <inheritdoc cref="IFieldSelectionMapSyntaxNode.ToString()" />
    public override string ToString() => this.Print();

    /// <inheritdoc />
    public string ToString(bool indented) => this.Print(indented);

    /// <inheritdoc />
    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
