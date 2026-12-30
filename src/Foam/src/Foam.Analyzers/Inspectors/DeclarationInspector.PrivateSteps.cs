using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

internal sealed partial class DeclarationInspector
{
    private Dictionary<ISymbol, PrivateStepInfo>? ReadPrivateSteps(
        InspectionContext context,
        MethodDeclarationSyntax execute,
        out DiagnosticInfo? rejection)
    {
        rejection = null;
        Dictionary<ISymbol, PrivateStepInfo>? result = null;
        var owner = context.Type;
        var symbols = context.Symbols;
        var cancellationToken = context.CancellationToken;
        foreach (var member in owner.GetMembers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((
                    member is IMethodSymbol step && step.ReturnType.IsDefinition(symbols.Step)
                    || member is IPropertySymbol property && property.Type.IsDefinition(symbols.Step))
                && PrivateStepDeclaration.ReadInvalidCall(
                    member,
                    context.SemanticModel,
                    symbols,
                    cancellationToken,
                    overloads)
                    is { } misuse)
            {
                rejection = misuse;
                break;
            }
            if (member is not IMethodSymbol method
                || PrivateStepSyntax.ReadLambda(method, owner, context.SemanticModel, symbols, cancellationToken)
                    is not { Lambda: var lambda, FailingPattern: var failing, ReturnsResult: var returnsResult })
            {
                continue;
            }

            var syntax = lambda.FirstAncestorOrSelf<MethodDeclarationSyntax>()!;
            context.UseModelFor(syntax);
            if (syntax.SyntaxTree != execute.SyntaxTree)
            {
                context.AddDependency(syntax.SyntaxTree);
            }
            if (failing is not null)
            {
                rejection = PlanInspector.ReadFailure(failing, owner.GetStepIdentity().DisplayName);
                break;
            }

            var type = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
            if (ReadPrivateStep(context, method, syntax, type, lambda, returnsResult, out rejection) is { } entry)
            {
                (result ??= [with(SymbolEqualityComparer.Default)]).Add(method.OriginalDefinition, entry);
            }
            if (rejection is not null)
            {
                break;
            }
        }
        context.UseModelFor(execute);
        return result;
    }

    internal static FoamDiagnosticBuilder? ReadPrivateReturn(
        IMethodSymbol method,
        MethodDeclarationSyntax syntax,
        ParenthesizedLambdaExpressionSyntax lambda,
        SemanticModel model,
        KnownTypeSymbols symbols,
        CancellationToken token)
    {
        var name = method.ContainingType.GetStepIdentity().DisplayName + "." + method.Name;
        var written = lambda.ReturnType is RefTypeSyntax reference ? reference.Type : lambda.ReturnType;
        // An unbound lambda can appear to return void while a companion generator supplies missing symbols.
        var callback =
            written is null && model.GetSymbolInfo(PrivateStepSyntax.ReadBody(syntax)!, token).Symbol is IMethodSymbol
                ? model.GetSymbolInfo(lambda, token).Symbol as IMethodSymbol
                : null;
        var returned = written is null ? callback?.ReturnType : model.GetTypeInfo(written, token).Type;
        if (returned is { TypeKind: not TypeKind.Error })
        {
            var refKind = lambda.ReturnType is RefTypeSyntax ? RefKind.Ref : callback?.RefKind ?? RefKind.None;
            var async = callback?.IsAsync == true || lambda.AsyncKeyword.RawKind != 0;
            var shape = ClassifyReturn(
                returned,
                refKind,
                async,
                canCompose: false,
                symbols,
                out var kind,
                out var result);
            if (shape is null)
            {
                var guide =
                    async && returned.SpecialType == SpecialType.System_Void ? PrivateStepReturn_AsyncVoid
                    : kind != ExecutionMethodKind.Sync && ExecutionMethod.TaskKind(result) != ExecutionMethodKind.Sync
                        ? PrivateStepReturn_NestedTask
                    : result.IsDefinition(symbols.Step) || IsConcreteStepReturn(result, symbols)
                        ? PrivateStepReturn_Step : PrivateStepReturn_Unsupported;
                return Build(lambda.ReturnType?.GetLocation() ?? lambda.GetLocation(), returned, guide);
            }
            var value = shape == ExecutionReturn.Result ? ((INamedTypeSymbol)result).TypeArguments[0] : result;
            if (shape != ExecutionReturn.Nothing
                && CheckValue(value, lambda.ReturnType ?? (SyntaxNode)lambda) is { } issue)
            {
                return issue;
            }
        }
        var declared = ((INamedTypeSymbol)method.ReturnType).TypeArguments[0];
        return CheckValue(declared, syntax.ReturnType);

        FoamDiagnosticBuilder? CheckValue(ITypeSymbol value, SyntaxNode site)
            => SymbolExtensions.ContainsDynamic(value) ? Build(site.GetLocation(), value, PrivateStepReturn_Dynamic)
            : value.TypeKind != TypeKind.Error && IsUnsupportedReturnType(value)
                ? Build(site.GetLocation(), value, PrivateStepReturn_Unsupported) : null;

        FoamDiagnosticBuilder Build(Location site, ITypeSymbol type, string guide)
            => FoamDiagnosticBuilder
                .Create(Errors.InvalidExecuteResult, site)
                .Step(name)
                .What(string.Format(PrivateStepReturn_What, name, type))
                .Guide(guide);
    }

    private static PrivateStepInfo? ReadPrivateStep(
        InspectionContext context,
        IMethodSymbol method,
        MethodDeclarationSyntax syntax,
        ITypeSymbol resultType,
        ParenthesizedLambdaExpressionSyntax lambda,
        bool? returnsResult,
        out DiagnosticInfo? rejection)
    {
        var model = context.SemanticModel;
        rejection = ReadPrivateReturn(method, syntax, lambda, model, context.Symbols, context.CancellationToken)
            ?.Build();
        if (rejection is not null)
        {
            return null;
        }
        var symbols = context.Symbols;
        var cancellationToken = context.CancellationToken;
        var parameters = lambda.ParameterList.Parameters;
        if (context.WriteType(resultType, syntax.ReturnType, insideDeclaringType: true) is not { } value)
        {
            return null;
        }
        var inputs = new List<StepInputInfo>(method.Parameters.Length);
        foreach (var input in method.Parameters)
        {
            var source = syntax.ParameterList.Parameters[input.Ordinal];
            if (context.WriteType(input.Type, source, insideDeclaringType: true) is not { } name)
            {
                return null;
            }
            inputs.Add(StepInputInspector.CreateInput(context, input, source, name));
        }
        var types = new List<ITypeSymbol>(parameters.Count);
        var classified = new List<ExecutionParameterInfo>(parameters.Count);
        foreach (var parameter in parameters)
        {
            var authored = parameter.Type!;
            if (model.GetTypeInfo(authored, cancellationToken).Type is not { } type
                || context.WriteType(type, authored, insideDeclaringType: true) is not { } name)
            {
                return null;
            }
            types.Add(type);
            var symbol = model.GetDeclaredSymbol(parameter, cancellationToken) as IParameterSymbol;
            classified.Add(
                ClassifyExecutionParameter(
                    symbol,
                    symbol?.NullableAnnotation ?? type.NullableAnnotation,
                    symbols,
                    name));
        }
        var execution = new EquatableArray<ExecutionParameterInfo>(classified);
        var reader = new LeafOutcomes(model, symbols, cancellationToken);
        var outcomes = reader.ReadProvisional(lambda);
        var leaf =
            returnsResult == false
                ? null
                : LeafInspector.Read(symbols, outcomes, model, cancellationToken, context, requireConcreteError: true);
        var canFail = returnsResult ?? leaf?.CanFail == true;
        var conditions = new ConditionAttributeInspector(context, isComposition: false, resultType, method.Name);
        var contract = new StepContract(
            context.Type.GetStepIdentity().DisplayName,
            method.Name,
            0,
            value,
            conditions.InspectInputs(method.Parameters, new(inputs)))
        {
            IsPrivateStep = true,
            ResultType = FlowTypeInspector.Read(model.Compilation, resultType),
            Return = canFail ? ExecutionReturn.Result : ExecutionReturn.Value,
            HasUnreliableErrors =
                returnsResult is null
                || leaf?.HasRejectedOutcome == true
                || returnsResult == false && outcomes.Any(reader.MayChangeBinding),
            Errors = leaf?.Errors ?? default,
            ErrorTypes = leaf?.ErrorTypes ?? default,
            Requires = context.ReadConditions(method.GetAttributes(), symbols.RequiresAttribute, syntax, runtime: true),
            Ensures = context.ReadConditions(method.GetReturnTypeAttributes(), symbols.EnsuringAttributes, syntax),
            OpenEnsures = conditions.InspectResult(method),
            Resources = ReadDependencies(
                context,
                types,
                execution,
                lambda,
                ParameterSource.Scoped,
                insideDeclaringType: true),
            OptionalResources = ReadDependencies(
                context,
                types,
                execution,
                lambda,
                ParameterSource.OptionalScope,
                insideDeclaringType: true),
            Services = ReadDependencies(
                context,
                types,
                execution,
                lambda,
                ParameterSource.Required,
                insideDeclaringType: true),
            HasUnknownServices = execution.Any(static parameter => parameter.Kind == ParameterSource.Context)
        };
        if (leaf?.UnresolvedErrorLocation is { } error)
        {
            rejection = leaf.OpenErrorType is { } openType
                ? OpenGenericLeafResult(context, method, openType, isError: true, error, contract.DisplayName)
                : FoamDiagnosticBuilder
                    .Create(Errors.InvalidWrapperSignature, error)
                    .Step(contract.DisplayName)
                    .What(PrivateStepUsage_UnknownError)
                    .Build();
            return null;
        }
        var valueWithoutNullable = context.WriteType(
            resultType is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
                ? nullable.TypeArguments[0]
                : resultType,
            syntax.ReturnType,
            runtime: true,
            insideDeclaringType: true)!;
        var priorIssues = context.Diagnostics.Count;
        ValueErrorCollision.Validate(
            contract,
            valueWithoutNullable,
            LocationInfo.At(syntax.ReturnType.GetLocation()),
            context.Diagnostics);
        if (context.Diagnostics.Count != priorIssues)
        {
            rejection = context.Diagnostics[priorIssues];
            context.Diagnostics.RemoveAt(priorIssues);
            return null;
        }
        return new(contract, execution, LocationInfo.ReadMapped(syntax.Identifier.GetLocation()));
    }
}
