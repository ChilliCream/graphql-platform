using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Generators;

internal sealed partial class CompiledMethodPrinter
{
    // C# does not let a type implement an interface that has dynamic in it. At run time, dynamic is an object.
    private static string InterfaceName(string type, string owner)
    {
        if (type.IndexOf("dynamic", StringComparison.Ordinal) < 0 || HidesDynamic(owner))
        {
            return type;
        }

        var name = SyntaxFactory.ParseTypeName(type);
        return name
            .ReplaceNodes(
                FindDynamic(name),
                static (_, part) =>
                    SyntaxFactory
                        .PredefinedType(SyntaxFactory.Token(SyntaxKind.ObjectKeyword))
                        .WithTriviaFrom(part))
            .ToFullString();
    }

    // With a dynamic argument, C# would bind the call at run time and make its result dynamic too.
    private static string Pass(Slot slot, string value, string owner)
        => slot.CaptureType is "dynamic" or "dynamic?" && !HidesDynamic(owner) ? "(object)" + value : value;

    // The name of the step lists its type parameters. One that is named dynamic hides the type.
    private static bool HidesDynamic(string owner) => FindDynamic(SyntaxFactory.ParseTypeName(owner)).Any();

    // A declared type that is named dynamic has its namespace or global in front.
    private static IEnumerable<IdentifierNameSyntax> FindDynamic(TypeSyntax type)
        => type.DescendantNodesAndSelf()
            .OfType<IdentifierNameSyntax>()
            .Where(static part =>
                part.Identifier.Text == "dynamic"
                && part.Parent is not (QualifiedNameSyntax or AliasQualifiedNameSyntax)
            );
}
