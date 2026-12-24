using Foam.Analyzers.Analyzers;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class PlanInspector
{
    private List<(string Name, ISymbol? Symbol)>? _failureParameters;
    private List<(string Name, ISymbol? Symbol, string Binding, bool IsTyped)>? _failureAliases;

    private PlanOperationInfo ReadWholeRecovery(
        InvocationExpressionSyntax call,
        MemberAccessExpressionSyntax member,
        ExpressionSyntax argument,
        bool map)
    {
        var source = Read(member.Expression);
        var handler = (member.Name.Identifier.ValueText, LocationInfo.AtPlanSite(member.Name.Identifier.GetLocation()));
        if (ReadLambda(argument) is not { } lambda)
        {
            if (map || SymbolExtensions.Unwrap(argument) is AnonymousFunctionExpressionSyntax)
            {
                return Unsupported(argument);
            }
            return new RecoveryOperationInfo(At(call), new([source, Read(argument)]), handler)
            {
                Source = Source(member.Expression),
                FallbackExpression = Source(argument),
                SourceCode = FixSuggestion.ReadCode(member.Expression),
                FallbackCode = FixSuggestion.ReadCode(argument),
                ErrorParameter = RecoveryErrorParameter(argument),
                Syntax = new() { Form = PlanForm.OrElseStep }
            };
        }

        var name = lambda.Input.Identifier.ValueText;
        var parameters = _failureParameters ??= [];
        parameters.Add((name, Model.GetDeclaredSymbol(lambda.Input, CancellationToken)));
        try
        {
            if (lambda
                    .Body.DescendantNodesAndSelf()
                    .OfType<IdentifierNameSyntax>()
                    .FirstOrDefault(identifier =>
                        FailureBinding(identifier) == name && !IsFailurePosition(identifier)
                    ) is
                { } unsupported)
            {
                return Unsupported(unsupported, Errors.DirectErrorValue.Id, Source(unsupported), name);
            }
            var body = map ? ReadMappedError(lambda.Body) : ReadOrElseResult(lambda.Body);
            return new RecoveryOperationInfo(At(call), new([source, body]), handler)
            {
                Binding = name,
                HandlerOperand =
                    map && FindOperationSyntax(lambda.Body, body) is { } translation
                        ? OperandInspector.ReadExpression(translation, _methodStart)
                        : null,
                IsWrapperDiagnosticSuppressed =
                    lambda.Body.DescendantNodesAndSelf().Any(static node => node is SwitchExpressionSyntax)
                    && IsWrapperDiagnosticSuppressed(call),
                Syntax = ContinuationSyntax(
                    lambda.Input,
                    map ? PlanForm.WholeMapError : PlanForm.OrElse,
                    PlanRole.Error)
            };
        }
        finally
        {
            parameters.RemoveAt(parameters.Count - 1);
        }
    }

    private bool IsWrapperDiagnosticSuppressed(InvocationExpressionSyntax call)
    {
        // Evaluate FOAM507 at the same authored call span used when it is reported.
        var diagnostic = Diagnostic.Create(Errors.RecoveryInsideWrapper, call.GetLocation(), "");
        return !CompilationWithAnalyzers
            .GetEffectiveDiagnostics([diagnostic], Model.Compilation)
            .Any(static issue => !issue.IsSuppressed);
    }

    private PlanOperationInfo ReadOrElseResult(ExpressionSyntax expression) => Read(expression, orElseResult: true);

    private PlanOperationInfo ReadMappedError(ExpressionSyntax expression, ITypeSymbol? switchType = null)
    {
        CancellationToken.ThrowIfCancellationRequested();
        expression = SymbolExtensions.Unwrap(expression);
        if (ReadReturnedError(expression) is { } binding)
        {
            return new FailureReadOperationInfo(At(expression), binding)
            {
                MappedSourceBinding = _failureParameters![_failureParameters.Count - 1].Name
            };
        }
        if (expression is CastExpressionSyntax cast
            && SymbolExtensions.Unwrap(cast.Expression) is SwitchExpressionSyntax or ConditionalExpressionSyntax
            && HandlerRules.IsObjectCast(cast, Model, CancellationToken))
        {
            return ReadMappedError(cast.Expression, switchType);
        }
        if (expression is ThrowExpressionSyntax)
        {
            return new FailOperationInfo(At(expression), null) { Syntax = new() { Form = PlanForm.MappedErrorThrow } };
        }
        var type = Model.GetTypeInfo(expression, CancellationToken).Type;
        if (expression is SwitchExpressionSyntax match
            && (switchType is null || SymbolEqualityComparer.Default.Equals(type, switchType)))
        {
            // The lambda's converted type is object, not the type used to convert each arm.
            var natural =
                type is { TypeKind: not (TypeKind.Error or TypeKind.Dynamic) }
                && type.SpecialType != SpecialType.System_Object
                    ? type
                    : null;
            if (natural is not null
                && GeneratedTypeNames.For(Model.Compilation).FindUnavailable(natural) is { } unavailable)
            {
                foreach (var arm in match.Arms)
                {
                    if (RequiresNamedConversion(arm.Expression, natural))
                    {
                        return Unsupported(
                            match,
                            Errors.TypeCannotBeNamed.Id,
                            TypeNameDiagnostic.Reason(unavailable),
                            unavailable.TypeName());
                    }
                }

                // These arms box to the same value without spelling the natural type.
                natural = null;
            }
            var noNaturalType = type is null or { TypeKind: TypeKind.Error };
            var defaultOnly =
                noNaturalType
                && match.Arms.All(static arm =>
                    UntargetedArm(arm.Expression)
                        is ThrowExpressionSyntax
                            or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression }
                );
            return ReadSwitch(
                match,
                arm =>
                    noNaturalType
                    && (
                        UntargetedArm(arm) is CollectionExpressionSyntax
                        || defaultOnly && UntargetedArm(arm).IsKind(SyntaxKind.DefaultLiteralExpression))
                        ? Unsupported(
                            SymbolExtensions.Unwrap(arm),
                            Errors.UnrecognizedPlanConstruct.Id,
                            Source(arm)) with
                        {
                            MissingMapErrorSwitchType = true
                        }
                        : ReadMappedError(arm, natural));
        }
        if (expression is ConditionalExpressionSyntax conditional
            && (
                switchType is null && FindContractErrorName(type) is null
                || conditional
                    .DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Any(identifier => FailureBinding(identifier) is not null)))
        {
            return ReadConditional(conditional, arm => ReadMappedError(arm, switchType));
        }
        if (ReadErrorWrapper(expression) is { } wrapper)
        {
            var tag = SymbolExtensions.FindFailureType(Model, wrapper, CancellationToken);
            var tagName = FindContractErrorName(tag);
            return new FailOperationInfo(At(expression), tagName)
            {
                ConversionType = "global::Foam.Failure",
                ErrorType = tagName is not null && tag is not null ? ErrorTypeInfo.From(tag, Model.Compilation) : null,
                MappedSourceBinding = CanAliasMappedError(wrapper.ArgumentList.Arguments[0].Expression, null, tag, null)
                    ? _failureParameters![_failureParameters.Count - 1].Name
                    : null,
                ExpressionOperands = new(OperandInspector.ReadSource(expression, _methodStart)),
                Syntax = new() { Form = PlanForm.MappedError }
            };
        }
        string? conversion = null;
        var error = type;
        if (switchType is not null
            && (
                NeedsTargetType(expression)
                || !SymbolEqualityComparer.Default.Equals(type, switchType) && !PreservesBoxedValue(type, switchType)))
        {
            conversion = GeneratedTypeNames.For(Model.Compilation).Format(switchType, runtime: true);
            error = switchType;
        }
        if (error is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            // Nullable boxing yields either an underlying value or null, not a boxed Nullable<T>.
            error = nullable.TypeArguments[0];
            if (conversion is null && SymbolEqualityComparer.Default.Equals(type, nullable))
            {
                conversion = GeneratedTypeNames.For(Model.Compilation).Format(nullable, runtime: true);
            }
        }
        // A bare mapped error is tagged after boxing. A contract can name an exact allocation
        // through a cast, or use the static type as an upper bound when the runtime type may vary.
        var name = FindContractErrorName(error);
        var form = conversion is not null ? PlanForm.ConvertedMappedErrorArm : PlanForm.MappedError;
        ErrorTypeInfo? errorType = null;
        if (name is not null && error is not null)
        {
            var exact =
                error.IsValueType || error is not IArrayTypeSymbol && error.IsSealed ? error
                : conversion is null ? ReadMappedAllocation(expression) : null;
            if (exact is not null && FindContractErrorName(exact) is { } exactName)
            {
                conversion ??= name != exactName ? name : null;
                name = exactName;
                errorType = ErrorTypeInfo.From(exact, Model.Compilation);
            }
            else
            {
                errorType = ErrorTypeInfo.From(error, Model.Compilation) with { IsRuntimeTagBound = true };
            }
        }

        return new FailOperationInfo(At(expression), name)
        {
            ErrorType = errorType,
            ConversionType = conversion,
            MappedSourceBinding =
                errorType?.CanContainBoxedFailure == true || CanAliasMappedError(expression, type, error, switchType)
                    ? _failureParameters![_failureParameters.Count - 1].Name
                    : null,
            ExpressionOperands = new(OperandInspector.ReadSource(expression, _methodStart)),
            Syntax = new() { Form = form }
        };
    }

    private bool CanAliasMappedError(
        ExpressionSyntax expression,
        ITypeSymbol? type,
        ITypeSymbol? error,
        ITypeSymbol? switchType)
    {
        // Returning a bare value type boxes a new object, even if the value came from the error.
        if (error?.IsValueType == true)
        {
            return false;
        }

        // A target conversion can replace a fresh operand with an existing reference.
        if (switchType is not null
            && type is not null
            && !SymbolEqualityComparer.Default.Equals(type, switchType)
            && !PreservesBoxedValue(type, switchType))
        {
            return true;
        }

        return CanAlias(Model.GetOperation(UntargetedArm(expression), CancellationToken));

        static bool CanAlias(IOperation? operation)
            => operation switch
            {
                IConversionOperation { OperatorMethod: null, Conversion.IsUserDefined: false } conversion => CanAlias(
                    conversion.Operand),
                // String constructors can return the shared empty string.
                IObjectCreationOperation { Type.SpecialType: not SpecialType.System_String }
                or IAnonymousObjectCreationOperation
                or IArrayCreationOperation
                or IThrowOperation => false,
                IConditionalOperation conditional => CanAlias(conditional.WhenTrue) || CanAlias(conditional.WhenFalse),
                ISwitchExpressionOperation match => match.Arms.Any(static arm => CanAlias(arm.Value)),
                _ => operation is not { Type.IsValueType: true, Type.TypeKind: not TypeKind.Error }
                    && operation?.ConstantValue is not { HasValue: true, Value: null }
            };
    }

    private ITypeSymbol? ReadMappedAllocation(ExpressionSyntax expression)
    {
        var operation = Model.GetOperation(UntargetedArm(expression), CancellationToken);
        while (operation is IConversionOperation { OperatorMethod: null, Conversion.IsReference: true } conversion)
        {
            operation = conversion.Operand;
        }
        return operation is IObjectCreationOperation or IArrayCreationOperation ? operation.Type : null;
    }

    private bool RequiresNamedConversion(ExpressionSyntax expression, ITypeSymbol target)
    {
        expression = UntargetedArm(expression);
        if (expression is ThrowExpressionSyntax
            || target.IsReferenceType
                && (
                    expression.IsKind(SyntaxKind.NullLiteralExpression)
                    || expression.IsKind(SyntaxKind.DefaultLiteralExpression))
            || FailureBinding(expression) is not null)
        {
            return false;
        }

        var type = Model.GetTypeInfo(expression, CancellationToken).Type;
        var sameType = SymbolEqualityComparer.Default.Equals(type, target);
        if (expression is ConditionalExpressionSyntax conditional && (sameType || type is null))
        {
            return RequiresNamedConversion(conditional.WhenTrue, target)
                || RequiresNamedConversion(conditional.WhenFalse, target);
        }
        if (sameType && expression is SwitchExpressionSyntax match)
        {
            return match.Arms.Any(arm => RequiresNamedConversion(arm.Expression, target));
        }
        return NeedsTargetType(expression) || !sameType && !PreservesBoxedValue(type, target);
    }

    private bool PreservesBoxedValue(ITypeSymbol? type, ITypeSymbol target)
        => type is not null
        && (
            Model.Compilation.ClassifyConversion(type, target)
                is { IsImplicit: true, IsReference: true }
                    or { IsBoxing: true }
            || target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                && SymbolEqualityComparer.Default.Equals(type, nullable.TypeArguments[0]));

    private static bool NeedsTargetType(ExpressionSyntax arm)
        => UntargetedArm(arm)
            is CollectionExpressionSyntax
                or ImplicitObjectCreationExpressionSyntax
                or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression };

    private static ExpressionSyntax UntargetedArm(ExpressionSyntax arm)
    {
        arm = SymbolExtensions.Unwrap(arm);
        while (
            arm is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            arm = SymbolExtensions.Unwrap(suppression.Operand);
        }
        return arm;
    }

    // A typed alias (a declaration or recursive pattern variable) names the error only where it is
    // returned. Elsewhere it is an ordinary value that the arm may read and switch on.
    private string? FailureBinding(ExpressionSyntax expression, bool includeTypedAliases = false)
    {
        if (_failureParameters is not { Count: > 0 } parameters
            || SymbolExtensions.Unwrap(expression) is not IdentifierNameSyntax identifier)
        {
            return null;
        }
        if (_failureAliases is { Count: > 0 } aliases)
        {
            for (var i = aliases.Count - 1; i >= 0; i--)
            {
                var (name, symbol, binding, isTyped) = aliases[i];
                if (name == identifier.Identifier.ValueText)
                {
                    var actual = Model.GetSymbolInfo(identifier, CancellationToken).Symbol;
                    return
                        (includeTypedAliases || !isTyped)
                        && (actual is null || SymbolEqualityComparer.Default.Equals(actual, symbol))
                        ? binding
                        : null;
                }
            }
        }
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            var (name, parameter) = parameters[i];
            if (name == identifier.Identifier.ValueText)
            {
                var actual = Model.GetSymbolInfo(identifier, CancellationToken).Symbol;
                return actual is null || SymbolEqualityComparer.Default.Equals(actual, parameter) ? name : null;
            }
        }
        return null;
    }

    private InvocationExpressionSyntax? ReadErrorWrapper(ExpressionSyntax expression)
        => SymbolExtensions.Unwrap(expression) is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } call
        && SymbolExtensions.NameOf(call.Expression) == "Error"
        && _factories.IsFlowCall(call)
            ? call
            : null;

    private string? ReadReturnedError(ExpressionSyntax expression)
    {
        expression = UnwrapObjectCasts(expression);
        return FailureBinding(expression, includeTypedAliases: true)
            ?? (
                ReadErrorWrapper(expression) is { } wrapper
                    ? FailureBinding(wrapper.ArgumentList.Arguments[0].Expression, includeTypedAliases: true)
                    : null);
    }

    // Boxing a reference type to object keeps the same instance.
    private ExpressionSyntax UnwrapObjectCasts(ExpressionSyntax expression)
    {
        expression = SymbolExtensions.Unwrap(expression);
        return expression is CastExpressionSyntax cast && HandlerRules.IsObjectCast(cast, Model, CancellationToken)
            ? UnwrapObjectCasts(cast.Expression)
            : expression;
    }

    // A cast to object is accepted only where the error is returned. A switch on the cast is not an error
    // switch, and the plan cannot read an error wrapper around a cast.
    private bool IsFailurePosition(ExpressionSyntax expression, bool isCast = false)
    {
        var value = expression;
        while (value.Parent is ParenthesizedExpressionSyntax parentheses)
        {
            value = parentheses;
        }
        return value.Parent switch
        {
            CastExpressionSyntax cast => HandlerRules.IsObjectCast(cast, Model, CancellationToken)
                && IsFailurePosition(cast, isCast: true),
            SwitchExpressionSyntax match => !isCast && match.GoverningExpression == value,
            SwitchExpressionArmSyntax arm => arm.Expression == value,
            ConditionalExpressionSyntax choice => choice.WhenTrue == value || choice.WhenFalse == value,
            LambdaExpressionSyntax lambda => lambda.Body == value,
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } => !isCast
                && ReadErrorWrapper(call) is not null
                && IsHandlerResultPosition(call),
            _ => false
        };
    }

    private static bool IsHandlerResultPosition(ExpressionSyntax result)
    {
        while (result.Parent is ParenthesizedExpressionSyntax parentheses)
        {
            result = parentheses;
        }
        return result.Parent is LambdaExpressionSyntax
            || result.Parent is SwitchExpressionArmSyntax { Expression: var arm } && arm == result
            || result.Parent is ConditionalExpressionSyntax conditional
                && (conditional.WhenTrue == result || conditional.WhenFalse == result);
    }

    private bool IsExhaustiveErrorSwitch(SwitchExpressionSyntax match, EquatableArray<ErrorPatternInfo> patterns)
        => patterns.Any(static pattern => pattern.CoversAll && !pattern.HasGuard)
        || Model.GetOperation(match, CancellationToken) is ISwitchExpressionOperation { IsExhaustive: true };

    private ErrorPatternInfo ReadErrorPattern(SwitchExpressionArmSyntax arm)
        => HandlerRules.ReadPattern(arm, Model, CancellationToken);
}
