using HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.SyntaxWalkers;

/// <summary>
/// Checks whether a field selection map uses syntax supported by its directive.
/// </summary>
internal sealed class FieldSelectionMapBaseSyntaxValidator()
    : FieldSelectionMapSyntaxVisitor<(bool AllowExtendedSyntax, bool IsListProjection)>(Continue)
{
    public static readonly FieldSelectionMapBaseSyntaxValidator Instance = new();

    public bool IsBaseSyntax(IValueSelectionNode selection)
        => Visit(selection, (false, false)).Kind != SyntaxVisitorActionKind.Break;

    public bool IsRequireSyntax(IValueSelectionNode selection)
        => Visit(selection, (true, false)).Kind != SyntaxVisitorActionKind.Break;

    protected override (bool AllowExtendedSyntax, bool IsListProjection) OnBeforeEnter(
        IFieldSelectionMapSyntaxNode node,
        IFieldSelectionMapSyntaxNode? parent,
        (bool AllowExtendedSyntax, bool IsListProjection) context)
        => (context.AllowExtendedSyntax,
            parent is PathListValueSelectionNode or ListValueSelectionNode
                || (context.AllowExtendedSyntax && parent is FunctionCallListValueSelectionNode));

    protected override ISyntaxVisitorAction Enter(
        IFieldSelectionMapSyntaxNode node,
        (bool AllowExtendedSyntax, bool IsListProjection) context)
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
            || (node.Kind == FieldSelectionMapSyntaxKind.ListValueSelection
                && context.IsListProjection)
            || (context.AllowExtendedSyntax && node.Kind is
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
