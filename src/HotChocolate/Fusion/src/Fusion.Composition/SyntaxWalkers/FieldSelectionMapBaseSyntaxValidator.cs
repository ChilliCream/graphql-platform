using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.SyntaxWalkers;

/// <summary>
/// Checks whether a field selection map uses syntax supported by its directive.
/// </summary>
internal sealed class FieldSelectionMapBaseSyntaxValidator() : FieldSelectionMapSyntaxVisitor<bool>(Continue)
{
    public static readonly FieldSelectionMapBaseSyntaxValidator Instance = new();

    public bool IsBaseSyntax(IValueSelectionNode selection)
        => Visit(selection, false).Kind != SyntaxVisitorActionKind.Break;

    public bool IsRequireSyntax(IValueSelectionNode selection)
        => Visit(selection, true).Kind != SyntaxVisitorActionKind.Break;

    protected override ISyntaxVisitorAction Enter(IFieldSelectionMapSyntaxNode node, bool allowExtendedSyntax)
        => node.Kind is FieldSelectionMapSyntaxKind.Name
            or FieldSelectionMapSyntaxKind.Path
            or FieldSelectionMapSyntaxKind.PathSegment
            or FieldSelectionMapSyntaxKind.ObjectFieldSelection
            or FieldSelectionMapSyntaxKind.ObjectValueSelection
            or FieldSelectionMapSyntaxKind.ListValueSelection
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
            || (allowExtendedSyntax && node.Kind is
                FieldSelectionMapSyntaxKind.FunctionCall
                or FieldSelectionMapSyntaxKind.FunctionCallPath
                or FieldSelectionMapSyntaxKind.FunctionCallObjectValueSelection
                or FieldSelectionMapSyntaxKind.FunctionCallListValueSelection
                or FieldSelectionMapSyntaxKind.LiteralValueSelection
                or FieldSelectionMapSyntaxKind.Lambda
                or FieldSelectionMapSyntaxKind.FunctionArgumentList
                or FieldSelectionMapSyntaxKind.FunctionArgumentObject
                or FieldSelectionMapSyntaxKind.FunctionArgumentObjectField
                or FieldSelectionMapSyntaxKind.CoalesceValueSelection)
            ? Continue
            : Break;
}
