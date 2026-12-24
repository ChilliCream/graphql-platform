using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the identity and type of scalar expressions.
/// </summary>
internal readonly struct ValueExpressionInspector(
    SemanticModel model,
    KnownTypeSymbols symbols,
    int methodStart,
    CancellationToken cancellationToken)
{
    public ValueExpressionInfo? ReadPattern(
        SingleVariableDesignationSyntax pattern,
        ExpressionSyntax? matched,
        ValueReference? selector)
    {
        if (model.GetDeclaredSymbol(pattern, cancellationToken) is not ILocalSymbol variable)
        {
            return null;
        }
        var type = ReadInferredType(variable.Type);
        if (matched is null)
        {
            return type is null ? null : new(null, type, false);
        }

        var source = selector is null ? Read(matched, mode: TypeRead.InferBinding) : null;
        var binding = selector ?? source?.Binding ?? FindReference(matched);
        var keepsValue = source is null or { PreservesIdentity: true };
        if (type is null)
        {
            // A `var` pattern on an unbound value is still a copy of that value.
            return keepsValue ? new(binding, null, true) : null;
        }

        var matchedType = model.GetTypeInfo(matched, cancellationToken).Type;
        bool? preservesIdentity =
            !keepsValue ? false
            : IsUnbound(matchedType) ? null
            : SymbolEqualityComparer.Default.Equals(matchedType, variable.Type)
                || matchedType!.IsReferenceType && variable.Type.IsReferenceType;
        return new(binding, type, preservesIdentity);
    }

    public ValueExpressionInfo? ReadUnit()
        => FlowTypeInspector.Read(model.Compilation, symbols.CompilationUnit) is { } type
            ? new(null, type, false)
            : null;

    public ValueExpressionInfo? Read(
        ExpressionSyntax expression,
        TypeSyntax? target = null,
        TypeRead mode = TypeRead.Default)
    {
        var operand = UnwrapRead(expression);
        var symbol = target is null ? null : model.GetTypeInfo(target, cancellationToken).Type;
        var targetType = FlowTypeInspector.Read(model.Compilation, symbol);
        var preservesIdentity = symbol is null ? null : ReadContextualConversion(expression, symbol);
        if (FindReference(operand) is { } binding)
        {
            if (targetType is null)
            {
                return
                    mode == TypeRead.InferBinding
                    && ReadInferredType(model.GetTypeInfo(expression, cancellationToken).Type) is { } inferred
                    ? new(binding, inferred, true)
                    : null;
            }

            return new(binding, targetType, preservesIdentity);
        }

        if (operand is CastExpressionSyntax
            && model.GetOperation(operand, cancellationToken) is IConversionOperation cast)
        {
            var type = FlowTypeInspector.Read(model.Compilation, cast.Type);
            var preservesCast = true;
            IOperation operation = cast;
            while (operation is IConversionOperation conversion)
            {
                preservesCast &= PreservesIdentity(conversion);
                operation = conversion.Operand;
            }
            if (operation.Syntax is ExpressionSyntax source
                && FindReference(source) is { } variable
                && (targetType ?? type) is { } resultType)
            {
                // A cast of an unbound value has no conversion to inspect. Flow analysis decides from the types.
                return new(
                    variable,
                    resultType,
                    targetType is null && IsUnbound(cast.Operand.Type)
                        ? null
                        : preservesCast
                            && (targetType is null || (preservesIdentity ?? type?.CanPassTo(targetType) == true)));
            }
        }

        var valueType = targetType;
        if (valueType is null && mode != TypeRead.OmitType)
        {
            valueType = ReadInferredType(model.GetTypeInfo(expression, cancellationToken).Type);
        }
        return valueType is null ? null : new(null, valueType, false);
    }

    private bool? ReadContextualConversion(ExpressionSyntax expression, ITypeSymbol target)
    {
        var type = model.GetTypeInfo(expression, cancellationToken);
        if (IsUnbound(type.Type) || !SymbolEqualityComparer.Default.Equals(type.ConvertedType, target))
        {
            return null;
        }

        // Use the whole expression: Roslyn omits the null suppression node from IOperation.
        var conversion = model.GetConversion(expression, cancellationToken);
        return conversion.Exists
            ? !conversion.IsUserDefined && (conversion.IsIdentity || conversion.IsReference)
            : null;
    }

    private FlowTypeInfo? ReadInferredType(ITypeSymbol? type)
        => IsUnbound(type) ? null : FlowTypeInspector.Read(model.Compilation, type);

    // The generator runs before Steps exists. A value from a factory then has an error type, or keeps a type
    // parameter of the extension method that could not bind. Neither is the type of the value.
    internal static bool IsUnbound(ITypeSymbol? type)
        => type is null or { TypeKind: TypeKind.Error } || SymbolExtensions.HasOpenType(type, TypeParameterKind.Method);

    public ValueReference? FindReference(ExpressionSyntax expression)
        => UnwrapRead(expression) switch
        {
            IdentifierNameSyntax name => new(
                name.Identifier.ValueText,
                VariableReferences.Find(model, name, cancellationToken)?.Declaration - methodStart),
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } member => new(
                "this." + member.Name.Identifier.ValueText),
            _ => null
        };

    internal static bool PreservesIdentity(IConversionOperation conversion)
        => conversion.OperatorMethod is null && (conversion.Conversion.IsIdentity || conversion.Conversion.IsReference);

    internal static ExpressionSyntax UnwrapRead(ExpressionSyntax expression)
    {
        expression = SymbolExtensions.Unwrap(expression);
        while (
            expression is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            expression = SymbolExtensions.Unwrap(suppression.Operand);
        }
        return expression;
    }

    internal enum TypeRead
    {
        Default,
        InferBinding,
        OmitType
    }
}
