using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.SyntaxWalkers;

/// <summary>
/// Checks whether a field selection map uses only base syntax.
/// </summary>
internal sealed class FieldSelectionMapBaseSyntaxValidator() : FieldSelectionMapSyntaxVisitor<bool>(Continue)
{
    public static readonly FieldSelectionMapBaseSyntaxValidator Instance = new();

    public bool IsBaseSyntax(IValueSelectionNode selection)
        => Visit(selection, false).Kind != SyntaxVisitorActionKind.Break;

    protected override bool OnBeforeEnter(
        IFieldSelectionMapSyntaxNode node,
        IFieldSelectionMapSyntaxNode? parent,
        bool context)
        => parent is PathListValueSelectionNode or ListValueSelectionNode;

    protected override ISyntaxVisitorAction Enter(IFieldSelectionMapSyntaxNode node, bool context)
        => node.Kind is FieldSelectionMapSyntaxKind.Name
            or FieldSelectionMapSyntaxKind.Path
            or FieldSelectionMapSyntaxKind.PathSegment
            or FieldSelectionMapSyntaxKind.ObjectFieldSelection
            or FieldSelectionMapSyntaxKind.ObjectValueSelection
            or FieldSelectionMapSyntaxKind.PathObjectValueSelection
            or FieldSelectionMapSyntaxKind.PathListValueSelection
            or FieldSelectionMapSyntaxKind.ChoiceValueSelection
            or FieldSelectionMapSyntaxKind.Argument
            or FieldSelectionMapSyntaxKind.ObjectField
            or FieldSelectionMapSyntaxKind.IntValue
            or FieldSelectionMapSyntaxKind.FloatValue
            or FieldSelectionMapSyntaxKind.StringValue
            or FieldSelectionMapSyntaxKind.BooleanValue
            or FieldSelectionMapSyntaxKind.NullValue
            or FieldSelectionMapSyntaxKind.EnumValue
            or FieldSelectionMapSyntaxKind.ListValue
            or FieldSelectionMapSyntaxKind.ObjectValue
            || node.Kind == FieldSelectionMapSyntaxKind.ListValueSelection && context
            ? Continue
            : Break;
}
