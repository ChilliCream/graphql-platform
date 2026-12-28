using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Helpers;

internal static class StepEndpointSyntax
{
    public static bool IsMapping(InvocationExpressionSyntax call) => IsMapping(MappingName(call));

    public static string? MappingName(InvocationExpressionSyntax call)
        => call.Expression is MemberBindingExpressionSyntax binding
            ? binding.Name.Identifier.ValueText
            : SymbolExtensions.NameOf(call.Expression);

    public static bool IsMapping(string? name)
        => name is "MapGet" or "MapPost" or "MapPut" or "MapPatch" or "MapDelete";

    public static AnonymousFunctionExpressionSyntax? GetHandler(InvocationExpressionSyntax call)
    {
        var arguments = call.ArgumentList.Arguments;
        var argument =
            arguments.FirstOrDefault(static argument => argument.NameColon?.Name.Identifier.ValueText == "handler")
            ?? arguments.LastOrDefault();
        return GetInlineHandler(argument?.Expression);
    }

    public static SeparatedSyntaxList<ParameterSyntax> GetParameters(AnonymousFunctionExpressionSyntax handler)
        => handler switch
        {
            ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
            SimpleLambdaExpressionSyntax lambda => SyntaxFactory.SingletonSeparatedList(lambda.Parameter),
            AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters,
            _ => default
        };

    public static AnonymousFunctionExpressionSyntax? GetInlineHandler(ExpressionSyntax? expression)
    {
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
