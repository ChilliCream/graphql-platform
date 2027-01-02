using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class DeclarationInspector
{
    private static ExecutionMethod? ReadExecutionMethod(InspectionContext context)
    {
        var type = context.Type;
        var symbols = context.Symbols;
        var site = context.Site;
        var diagnostics = context.Diagnostics;
        var cancellationToken = context.CancellationToken;
        const string methodName = "Execute";
        var methods = type.GetMembers(methodName);
        if (methods.Length != 1
            || methods[0] is not IMethodSymbol { IsStatic: false, IsGenericMethod: false } method
            || method.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken)
                is not MethodDeclarationSyntax body
            || body.Body is null && body.ExpressionBody is null
            || method.Parameters.Any(static p => p.RefKind != RefKind.None))
        {
            var found = methods.IsEmpty
                ? DeclarationInspector_ReadExecutionMethod_FoundMissing
                : string.Format(
                    DeclarationInspector_ReadExecutionMethod_Found,
                    string.Join(
                        ", ",
                        methods.Select(static member =>
                            member is IMethodSymbol candidate ? Signature(candidate) : member.Kind + " " + member.Name
                        )));
            var signature = methods.OfType<IMethodSymbol>().FirstOrDefault() is { } candidate
                ? $"{candidate.ReturnType} Execute({string.Join(", ", candidate.Parameters.Select(static parameter => $"{parameter.Type} {CSharpIdentifier.Escape(parameter.Name)}"))})"
                : "Result<Unit> Execute()";
            diagnostics.Add(
                FoamDiagnosticBuilder
                    .Create(Errors.InvalidExecuteMember, site)
                    .Step(type.TypeName())
                    .What(string.Format(DeclarationInspector_ReadExecutionMethod_What, type.Name))
                    .Found(found)
                    .Guide(string.Format(DeclarationInspector_ReadExecutionMethod_Guide, signature))
                    .Build());
            return null;
        }

        var kind = ExecutionMethod.TaskKind(method.ReturnType);
        var result =
            kind != ExecutionMethodKind.Sync && method.ReturnType is INamedTypeSymbol { Arity: 1 } task
                ? task.TypeArguments[0]
                : method.ReturnType;
        var shape = ClassifyReturn(method, symbols, kind, result);
        if (shape is null)
        {
            ReportInvalidReturn(context, method, body, result, kind);
            return null;
        }
        if (shape == ExecutionReturn.Composition)
        {
            kind = ExecutionMethodKind.Composition;
        }
        var value = shape switch
        {
            ExecutionReturn.Composition or ExecutionReturn.Result => ((INamedTypeSymbol)result).TypeArguments[0],
            ExecutionReturn.Nothing => symbols.CompilationUnit,
            _ => result
        };
        if (value is null)
        {
            return null;
        }
        if (shape is ExecutionReturn.Value or ExecutionReturn.Result && ContainsDynamic(value))
        {
            context.Diagnostics.Add(
                InvalidExecuteResult(context, method, body)
                    .Guide(DeclarationInspector_ReadExecutionMethod_GuideDynamicReturn)
                    .Avoid(DeclarationInspector_ReadExecutionMethod_Avoid)
                    .Build());
            return null;
        }
        var parameters = default(EquatableArray<ExecutionParameterInfo>);
        if (!method.Parameters.IsEmpty)
        {
            var classified = new List<ExecutionParameterInfo>(method.Parameters.Length);
            foreach (var parameter in method.Parameters)
            {
                var authored = body.ParameterList.Parameters[parameter.Ordinal];
                if (context.WriteType(parameter.Type, authored.Type ?? (SyntaxNode)authored) is not { } name)
                {
                    return null;
                }
                classified.Add(ClassifyExecutionParameter(parameter, symbols, name));
            }
            parameters = new(classified);
        }
        return new ExecutionMethod(method, body, kind, value, parameters) { Return = shape.Value };
    }

    private static ExecutionReturn? ClassifyReturn(
        IMethodSymbol method,
        KnownTypeSymbols symbols,
        ExecutionMethodKind kind,
        ITypeSymbol result)
    {
        if (method.RefKind != RefKind.None
            || method.IsAsync && method.ReturnsVoid
            || result.IsRefLikeType
            || result is ITypeParameterSymbol { AllowsRefLikeType: true }
            || result.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error)
        {
            return null;
        }
        if (result.IsDefinition(symbols.Step))
        {
            return kind == ExecutionMethodKind.Sync && method.Parameters.IsEmpty ? ExecutionReturn.Composition : null;
        }
        if (method.ReturnsVoid
            || kind != ExecutionMethodKind.Sync && method.ReturnType is INamedTypeSymbol { Arity: 0 })
        {
            return ExecutionReturn.Nothing;
        }
        if (ExecutionMethod.TaskKind(result) != ExecutionMethodKind.Sync)
        {
            return null;
        }
        if (result.IsDefinition(symbols.Result))
        {
            return ExecutionReturn.Result;
        }
        return IsConcreteStepReturn(result, symbols) ? null : ExecutionReturn.Value;
    }

    private static bool ContainsDynamic(ITypeSymbol type)
        => type switch
        {
            IDynamicTypeSymbol => true,
            IArrayTypeSymbol array => ContainsDynamic(array.ElementType),
            INamedTypeSymbol named => named.TypeArguments.Any(ContainsDynamic)
                || named.ContainingType is { } containing && ContainsDynamic(containing),
            _ => false
        };

    private static bool IsConcreteStepReturn(ITypeSymbol result, KnownTypeSymbols symbols)
        => result is INamedTypeSymbol named
        && (
            named.HasAttribute(symbols.StepAttribute)
            || named.AllInterfaces.Any(item => item.IsDefinition(symbols.Step)));

    private static void ReportInvalidReturn(
        InspectionContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax body,
        ITypeSymbol result,
        ExecutionMethodKind kind)
    {
        var parameterList = body.ParameterList.ToString();
        var diagnostic = InvalidExecuteResult(context, method, body);
        if (method.IsAsync && method.ReturnsVoid)
        {
            diagnostic
                .Fix(FoamMessage.SingleLine($"async ValueTask Execute{parameterList}"))
                .Avoid(DeclarationInspector_ReportInvalidReturn_Avoid);
        }
        else if (result.IsDefinition(context.Symbols.Step))
        {
            diagnostic
                .Fix($"{result} Execute()")
                .Avoid(DeclarationInspector_ReportInvalidReturn_AvoidExecutionParameters);
        }
        else if (IsConcreteStepReturn(result, context.Symbols))
        {
            diagnostic.Guide(DeclarationInspector_ReportInvalidReturn_Guide);
        }
        else if (kind != ExecutionMethodKind.Sync
            && ExecutionMethod.TaskKind(result) != ExecutionMethodKind.Sync)
        {
            diagnostic
                .Fix(FoamMessage.SingleLine($"{(method.IsAsync ? "async " : "")}{result} Execute{parameterList}"))
                .Avoid(DeclarationInspector_ReportInvalidReturn_AvoidNestedTask);
        }
        else
        {
            diagnostic.Guide(DeclarationInspector_ReportInvalidReturn_GuideUnsupportedReturn);
        }
        context.Diagnostics.Add(diagnostic.Build());
    }

    private static FoamDiagnosticBuilder InvalidExecuteResult(
        InspectionContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax body)
        => FoamDiagnosticBuilder
            .Create(Errors.InvalidExecuteResult, body.ReturnType.GetLocation())
            .Step(context.Type.TypeName())
            .What(string.Format(DeclarationInspector_InvalidExecuteResult_What, context.Type.Name))
            .Found(string.Format(DeclarationInspector_InvalidExecuteResult_Found, Signature(method)));

    internal static string Signature(IMethodSymbol method)
        => $"{(method.IsStatic ? "static " : "")}{method.ReturnType} {method.Name}"
        + (method.IsGenericMethod ? $"<{string.Join(", ", method.TypeParameters)}>" : "")
        + $"({string.Join(", ", method.Parameters.Select(static p => p.ToDisplayString()))})";

    private static ExecutionParameterInfo ClassifyExecutionParameter(
        IParameterSymbol parameter,
        KnownTypeSymbols symbols,
        string name)
    {
        if (parameter.HasAttribute(symbols.ScopedAttribute))
        {
            return new(
                name,
                parameter.NullableAnnotation == NullableAnnotation.Annotated
                    ? ParameterSource.OptionalScope
                    : ParameterSource.Scoped);
        }
        return new(
            name,
            name switch
            {
                "global::System.Threading.CancellationToken" => ParameterSource.Cancellation,
                "global::Foam.StepContext" => ParameterSource.Context,
                _ => ParameterSource.Required
            });
    }

    private static bool ValidateWrapper(
        InspectionContext context,
        ExecutionMethod execution,
        EquatableArray<StepInputInfo> inputs,
        MediatorMessageInfo? message)
    {
        var type = context.Type;
        var diagnostics = context.Diagnostics;
        var kind = execution.Kind;
        var childCount = inputs.Count(static input => input.IsChild);
        if (type.Arity > 0 && childCount == 0 && kind != ExecutionMethodKind.Composition)
        {
            return ValidateGenericLeaf(context, execution, message);
        }
        if (type.Arity > StepIdentityInfo.MaximumArity
            || childCount > 1
            || childCount > 0 && (kind != ExecutionMethodKind.Composition || message is not null)
            || type.Arity > 0 && !IsGenericWrapper(type.TypeParameters[0], execution.ValueType, inputs)
            || type.Arity == 2 && !IsUnconstrained(type.TypeParameters[1]))
        {
            diagnostics.Add(InvalidWrapperSignature(context, execution, inputs, message, childCount));
            return false;
        }
        return true;
    }

    private static bool ValidateGenericLeaf(
        InspectionContext context,
        ExecutionMethod execution,
        MediatorMessageInfo? message)
    {
        var arity = context.Type.Arity;
        if (arity > StepIdentityInfo.MaximumArity)
        {
            context.Diagnostics.Add(
                InvalidGenericLeaf(
                    context,
                    string.Format(
                        DeclarationInspector_InvalidGenericLeaf_FoundArity,
                        Signature(execution.Symbol),
                        arity),
                    DeclarationInspector_ValidateGenericLeaf_GuideArity));
            return false;
        }
        if (message is not null)
        {
            context.Diagnostics.Add(
                InvalidGenericLeaf(
                    context,
                    string.Format(DeclarationInspector_InvalidGenericLeaf_FoundMessage, Signature(execution.Symbol)),
                    DeclarationInspector_ValidateGenericLeaf_GuideMessage));
            return false;
        }
        if (execution.Return == ExecutionReturn.Result
            && SymbolExtensions.HasOpenType(execution.ValueType))
        {
            var value = execution.ValueType.ToDisplayString(SymbolExtensions.s_nestedTypeFormat);
            context.Diagnostics.Add(OpenGenericLeafResult(context, execution, value, isError: false));
            return false;
        }
        return true;
    }

    private static DiagnosticInfo OpenGenericLeafResult(
        InspectionContext context,
        ExecutionMethod execution,
        string type,
        bool isError)
        => InvalidGenericLeaf(
            context,
            string.Format(
                isError
                    ? DeclarationInspector_OpenGenericLeafResult_FoundError
                    : DeclarationInspector_OpenGenericLeafResult_FoundValue,
                Signature(execution.Symbol),
                type),
            DeclarationInspector_OpenGenericLeafResult_Guide);

    private static DiagnosticInfo OpenHelperError(
        InspectionContext context,
        string helper,
        string type,
        LocationInfo location)
    {
        var step = context.Type.GetStepIdentity().DisplayName;
        return FoamDiagnosticBuilder
            .Create(Errors.InvalidWrapperSignature, location.ToLocation())
            .Step(step)
            .What(string.Format(DeclarationInspector_OpenHelperError_What, $"{step}.{helper}", type))
            .Guide(DeclarationInspector_OpenHelperError_Guide)
            .Build();
    }

    private static DiagnosticInfo InvalidGenericLeaf(InspectionContext context, string found, string guide)
        => FoamDiagnosticBuilder
            .Create(Errors.InvalidWrapperSignature, context.Site.ToLocation())
            .Step(context.Type.GetStepIdentity().DisplayName)
            .What(string.Format(DeclarationInspector_InvalidGenericLeaf_What, context.Type.Name))
            .Found(found)
            .Guide(guide)
            .Build();

    private static DiagnosticInfo InvalidWrapperSignature(
        InspectionContext context,
        ExecutionMethod execution,
        EquatableArray<StepInputInfo> inputs,
        MediatorMessageInfo? message,
        int childCount)
    {
        var type = context.Type;
        var children = inputs.Where(static input => input.IsChild).ToArray();
        var child = childCount == 1 ? children[0].Name : "child";
        var value =
            type.Arity == 0
                ? execution.ValueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                : CSharpIdentifier.Escape(type.TypeParameters[0].Name);
        var step = CSharpIdentifier.Escape(type.Name);
        var generics =
            type.Arity == 0
                ? ""
                : $"<{string.Join(", ", type.TypeParameters.Take(2)
            .Select(static parameter => CSharpIdentifier.Escape(parameter.Name)))}>";
        var childInput = CSharpIdentifier.Escape(child);
        var kindName = type.IsValueType ? "readonly partial record struct" : "partial record";
        var parameters = new List<string> { $"IStep<{value}> {childInput}" };
        if (type.Arity <= StepIdentityInfo.MaximumArity)
        {
            parameters.AddRange(
                inputs
                    .Where(static input => !input.IsChild)
                    .Select(static input =>
                        $"{input.Type.Replace("global::", "")} {CSharpIdentifier.Escape(input.Name)}"
                        + (input.Default is { } defaultValue ? $" = {defaultValue}" : "")
                    ));
        }
        var declaration =
            $"{kindName} {step}{generics}({string.Join(", ", parameters)}) {{ private IStep<{value}> Execute() => {childInput}; }}";
        var guide = (message is not null, type.Arity > 0) switch
        {
            (true, true) => DeclarationInspector_InvalidWrapperSignature_GuideGenericMessage,
            (true, false) => DeclarationInspector_InvalidWrapperSignature_GuideMessage,
            (false, true) => DeclarationInspector_InvalidWrapperSignature_GuideGeneric,
            _ => DeclarationInspector_InvalidWrapperSignature_Guide
        };
        var signature = Signature(execution.Symbol);
        var childInputs =
            childCount == 0
                ? DeclarationInspector_InvalidWrapperSignature_NoChildren
                : string.Join(
                    ", ",
                    children.Select(static input => $"{input.Type.Replace("global::", "")} {input.Name}"));
        var constrained = type
            .TypeParameters.Where(static parameter =>
                !IsUnconstrained(parameter) && !(parameter.Ordinal == 0 && HasOnlyClassConstraint(parameter))
            )
            .Select(static parameter => parameter.Name)
            .ToArray();
        var found =
            constrained.Length == 0
                ? string.Format(DeclarationInspector_InvalidWrapperSignature_Found, signature, childInputs)
                : string.Format(
                    DeclarationInspector_InvalidWrapperSignature_FoundConstraints,
                    signature,
                    childInputs,
                    string.Join(", ", constrained));
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.InvalidWrapperSignature, context.Site.ToLocation())
            .What(string.Format(DeclarationInspector_InvalidWrapperSignature_What, type.Name))
            .Found(found)
            .Guide(string.Format(guide, declaration))
            .Step(type.GetStepIdentity().DisplayName);
        if (childCount == 1)
        {
            diagnostic.Input(child);
        }
        return diagnostic.Build();
    }

    private static bool IsGenericWrapper(
        ITypeParameterSymbol parameter,
        ITypeSymbol result,
        EquatableArray<StepInputInfo> inputs)
        => SymbolEqualityComparer.Default.Equals(parameter, result)
        && (IsUnconstrained(parameter) || HasOnlyClassConstraint(parameter))
        // An unconstrained T? is a default value for a value type, not null.
        && (parameter.HasReferenceTypeConstraint || result.NullableAnnotation != NullableAnnotation.Annotated)
        && inputs.Any(input => input.ChildValue == parameter.TypeName());

    private static bool HasOnlyClassConstraint(ITypeParameterSymbol parameter)
        => parameter
            is { HasReferenceTypeConstraint: true, HasConstructorConstraint: false, ConstraintTypes.IsEmpty: true };

    private static bool IsUnconstrained(ITypeParameterSymbol parameter)
        => !parameter.HasConstructorConstraint
        && !parameter.HasValueTypeConstraint
        && !parameter.HasReferenceTypeConstraint
        && !parameter.HasNotNullConstraint
        && !parameter.AllowsRefLikeType
        && parameter.ConstraintTypes.IsEmpty;
}
