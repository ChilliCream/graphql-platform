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
    Func<SyntaxNode, bool> isGuess,
    CancellationToken cancellationToken,
    INamedTypeSymbol? owner = null,
    MethodTypeArguments? typeArguments = null)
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
        var underlying = ReadUnderlyingType(pattern, matched);
        var declared =
            underlying is not null && SymbolEqualityComparer.Default.Equals(underlying, variable.Type)
                ? underlying
                : PatternVariableTypes.Read(model, pattern, variable.Type, cancellationToken);
        var isGuessed = isGuess(pattern);
        var type = isGuessed ? null : ReadInferredType(matched, declared);
        if (matched is null)
        {
            return type is null ? null : new(null, type, false);
        }

        var source = selector is null ? Read(matched, mode: TypeRead.InferBinding) : null;
        var binding = selector ?? source?.Binding ?? FindReference(matched);
        var keepsValue = source is null or { PreservesIdentity: true };
        if (type is null)
        {
            // A `var` pattern on an unbound value is still a copy of that value. In `is > 1 and var x`, only the plan
            // knows the type that the constant leaves.
            return keepsValue && !(isGuessed && FollowsNarrowing(pattern))
                ? new(binding, null, true) { ExcludesNull = ExcludesNull(model, pattern, cancellationToken) }
                : null;
        }

        var matchedType = model.GetTypeInfo(matched, cancellationToken).Type;
        bool? preservesIdentity =
            !keepsValue ? false
            : IsUnbound(matchedType) || isGuess(matched) ? null
            : SymbolEqualityComparer.Default.Equals(matchedType, declared)
                || matchedType!.IsReferenceType && declared.IsReferenceType;
        return new(binding, type, preservesIdentity);
    }

    // The symbol of `{ } v` over a (string?, int)? has the type (string, int), though C# gives the variable the '?' of
    // the element.
    private ITypeSymbol? ReadUnderlyingType(SingleVariableDesignationSyntax variable, ExpressionSyntax? matched)
        => matched is not null
        && variable.Parent is VarPatternSyntax or RecursivePatternSyntax { Type: null }
        && model.GetTypeInfo(matched, cancellationToken).Type
            is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : null;

    // C# narrows the value by a constant, and by types that are combined with 'or'.
    private static bool FollowsNarrowing(SingleVariableDesignationSyntax variable)
    {
        return variable
            .Ancestors()
            .TakeWhile(static node => node is PatternSyntax)
            .OfType<BinaryPatternSyntax>()
            .Any(both => !both.Left.Span.Contains(variable.Span) && Narrows(both.Left));

        static bool Narrows(PatternSyntax pattern)
            => pattern switch
            {
                RelationalPatternSyntax or TypePatternSyntax => true,
                ConstantPatternSyntax constant => !constant.Expression.IsKind(SyntaxKind.NullLiteralExpression),
                ParenthesizedPatternSyntax inner => Narrows(inner.Pattern),
                BinaryPatternSyntax both => Narrows(both.Left) || Narrows(both.Right),
                _ => false
            };
    }

    // C# removes the '?' for a pattern such as `{ }` or `[..]`, and for a `var` pattern that follows one. It keeps the
    // type after any `not` pattern, also after `not null`.
    private static bool ExcludesNull(
        SemanticModel model,
        SingleVariableDesignationSyntax variable,
        CancellationToken cancellationToken)
    {
        return variable.Parent is RecursivePatternSyntax or ListPatternSyntax
            || variable
                .Ancestors()
                .TakeWhile(static node => node is PatternSyntax)
                .OfType<BinaryPatternSyntax>()
                .Any(both => !both.Left.Span.Contains(variable.Span) && Excludes(both.Left));

        bool Excludes(PatternSyntax pattern)
            => pattern switch
            {
                RecursivePatternSyntax { Type: { } type } => IsValueType(type),
                RecursivePatternSyntax or ListPatternSyntax or RelationalPatternSyntax => true,
                VarPatternSyntax { Designation: ParenthesizedVariableDesignationSyntax } => true,
                DeclarationPatternSyntax { Type: var type } => IsValueType(type),
                TypePatternSyntax { Type: var type } => IsValueType(type),
                // C# parses the name of a type as a constant.
                ConstantPatternSyntax { Expression: var value } => IsValueType(value)
                    || model.GetConstantValue(value, cancellationToken) is { HasValue: true, Value: not null },
                ParenthesizedPatternSyntax inner => Excludes(inner.Pattern),
                BinaryPatternSyntax { RawKind: (int)SyntaxKind.AndPattern } both => Excludes(both.Left)
                    || Excludes(both.Right),
                BinaryPatternSyntax either => Excludes(either.Left) && Excludes(either.Right),
                _ => false
            };

        // An int? that is one of two interfaces is still an int? in C#.
        bool IsValueType(ExpressionSyntax type)
            => model.GetSymbolInfo(type, cancellationToken).Symbol is ITypeSymbol { IsValueType: true };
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
        var targetType = FlowTypeInspector.Read(model.Compilation, Substitute(symbol), owner);
        var preservesIdentity = symbol is null ? null : ReadContextualConversion(expression, symbol);
        if (FindReference(operand) is { } binding)
        {
            if (targetType is null)
            {
                return
                    mode == TypeRead.InferBinding && ReadInferredType(expression, ReadType(expression)) is { } inferred
                    ? new(binding, inferred, true)
                    : null;
            }

            return new(binding, targetType, preservesIdentity);
        }

        if (operand is CastExpressionSyntax
            && OperationBinding.Read(model, operand, cancellationToken) is IConversionOperation cast)
        {
            var type = FlowTypeInspector.Read(model.Compilation, Substitute(cast.Type), owner);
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
                // One cast of an unbound value has no conversion to inspect. Flow analysis decides from the types. It
                // does not see the first of two conversions, which can create another value.
                bool? preservesValue =
                    IsUnbound(operation.Type) || isGuess(source)
                        ? targetType is null && cast.Operand == operation ? null : false
                        : preservesCast
                            && (targetType is null || (preservesIdentity ?? type?.CanPassTo(targetType) == true));
                return new(variable, resultType, preservesValue);
            }
        }

        var valueType = targetType;
        if (valueType is null && mode != TypeRead.OmitType)
        {
            var type = ReadType(expression);
            valueType = ReadInferredType(
                expression,
                type,
                keepsOpenShape: mode == TypeRead.OpenShape && type is { IsTupleType: false });
        }
        if (operand is TupleExpressionSyntax tuple
            && (
                symbol is null
                || symbol is INamedTypeSymbol { IsTupleType: true } declared
                    && declared.TupleElements.Length == tuple.Arguments.Count))
        {
            var items = new ValueExpressionInfo[tuple.Arguments.Count];
            var tupleTarget = symbol as INamedTypeSymbol;
            for (var i = 0; i < items.Length; i++)
            {
                var item = tuple.Arguments[i].Expression;
                var info = Read(item, mode: TypeRead.OmitType);
                if (info is null && FindReference(item) is { } reference)
                {
                    info = new(reference, null, true);
                }
                if (info is not null
                    && tupleTarget is not null
                    && (info.Binding is not null || info.TupleItems.Count > 0))
                {
                    var targetItem = tupleTarget.TupleElements[i].Type;
                    var type = FlowTypeInspector.Read(model.Compilation, targetItem, owner);
                    var keeps = info.PreservesIdentity == false ? false : ReadContextualConversion(item, targetItem);
                    info = new(info.Binding, type, keeps);
                }
                items[i] = info ?? new(null, null, false);
            }
            return new(null, valueType, false) { TupleItems = new(items) };
        }
        return valueType is null ? null : new(null, valueType, false);
    }

    private bool? ReadContextualConversion(ExpressionSyntax expression, ITypeSymbol target)
    {
        var type = model.GetTypeInfo(expression, cancellationToken);
        if (IsUnbound(type.Type)
            || isGuess(expression)
            || !SymbolEqualityComparer.Default.Equals(type.ConvertedType, target))
        {
            return null;
        }

        // Use the whole expression: Roslyn omits the null suppression node from IOperation.
        var conversion = model.GetConversion(expression, cancellationToken);
        return conversion.Exists
            ? !conversion.IsUserDefined && (conversion.IsIdentity || conversion.IsReference)
            : null;
    }

    // A type with an unbound part, such as a tuple that takes in a lambda parameter, is computed after linking.
    private FlowTypeInfo? ReadInferredType(ExpressionSyntax? source, ITypeSymbol? type, bool keepsOpenShape = false)
    {
        type = Substitute(type);
        return
            IsUnbound(type)
            || !keepsOpenShape && HasUnboundPart(type!)
            || source is not null && GuessedLoopTypes.Contains(model, symbols, source, type!, cancellationToken)
            ? null
            : FlowTypeInspector.Read(model.Compilation, type, owner);
    }

    private ITypeSymbol? Substitute(ITypeSymbol? type) => type is null ? null : typeArguments?.Apply(type) ?? type;

    private ITypeSymbol? ReadType(ExpressionSyntax expression)
        => isGuess(expression) ? null : model.GetTypeInfo(expression, cancellationToken).Type;

    // Before factories exist, a value from a factory can have an error type or keep a type
    // parameter of the extension method that could not bind. Neither is the type of the value.
    internal static bool IsUnbound(ITypeSymbol? type)
        => type is null or { TypeKind: TypeKind.Error } || SymbolExtensions.HasOpenType(type, TypeParameterKind.Method);

    internal static bool HasUnboundPart(ITypeSymbol type) => SymbolExtensions.HasTypePart(type, IsUninferred);

    // The type of a value the compiler could not infer has no name. A type that Foam generates has one.
    internal static bool IsUninferred(ITypeSymbol type) => type is { TypeKind: TypeKind.Error, Name.Length: 0 };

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
        OmitType,

        /// <summary>
        /// Keeps the known shape of a type with an unbound part, for the diagnostics that name it. The plan computes the
        /// type of a tuple, so a tuple has no such shape.
        /// </summary>
        OpenShape
    }
}
