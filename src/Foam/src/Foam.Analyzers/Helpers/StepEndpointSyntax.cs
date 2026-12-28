using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class StepEndpointSyntax
{
    public static bool IsMapping(InvocationExpressionSyntax call)
        => (
            call.Expression is MemberBindingExpressionSyntax binding
                ? binding.Name.Identifier.ValueText
                : SymbolExtensions.NameOf(call.Expression))
            is "MapGet"
                or "MapPost"
                or "MapPut"
                or "MapPatch"
                or "MapDelete";

    public static AnonymousFunctionExpressionSyntax? GetHandler(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        var argument =
            arguments.FirstOrDefault(static argument => argument.NameColon?.Name.Identifier.ValueText == "handler")
            ?? arguments.LastOrDefault();
        var expression = argument?.Expression;
        while (true)
        {
            switch (expression)
            {
                case ParenthesizedExpressionSyntax parentheses:
                    expression = parentheses.Expression;
                    break;
                case CastExpressionSyntax cast:
                    expression = cast.Expression;
                    break;
                case PostfixUnaryExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SuppressNullableWarningExpression
                } suppression:
                    expression = suppression.Operand;
                    break;
                default:
                    return expression as AnonymousFunctionExpressionSyntax;
            }
        }
    }
}
