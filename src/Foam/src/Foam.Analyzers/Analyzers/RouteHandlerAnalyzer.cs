using System.Collections.Immutable;
using System.Globalization;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks the overload selected for a route handler that returns a Foam step.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class RouteHandlerAnalyzer : DiagnosticAnalyzer
{
    private const int MaxParameters = 8;

    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [Errors.StepNotRunByEndpoint, Errors.EndpointFailsUnderNativeAot];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.EndpointExtensions is { ContainingAssembly.Name: "Microsoft.AspNetCore.Routing" } endpoints
                && !symbols.Step.IsEmpty)
            {
                var options = start.Options.AnalyzerConfigOptionsProvider.GlobalOptions;
                var foamEndpoints = IsTrue(options, "build_property.EnableAotAnalyzer")
                    ? symbols.StepEndpointExtensions
                    : null;
                var aot = foamEndpoints is not null
                    ? new EndpointNativeAotChecks(start.Compilation, symbols.AsParametersAttribute)
                    : null;
                start.RegisterOperationAction(
                    context => Analyze(context, symbols, endpoints, foamEndpoints, aot),
                    OperationKind.Invocation);
            }
        });
    }

    private static bool IsTrue(AnalyzerConfigOptions options, string property)
        => options.TryGetValue(property, out var value)
        && string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static void Analyze(
        OperationAnalysisContext context,
        KnownTypeSymbols symbols,
        INamedTypeSymbol endpoints,
        INamedTypeSymbol? foamEndpoints,
        EndpointNativeAotChecks? aot)
    {
        var call = (IInvocationOperation)context.Operation;
        var owner = call.TargetMethod.ContainingType;
        var comparer = SymbolEqualityComparer.Default;
        var ordinary = comparer.Equals(owner, endpoints);
        var foam =
            aot is not null
            && comparer.Equals(owner, foamEndpoints)
            && StepEndpointSyntax.IsMapping(call.TargetMethod.Name);
        if ((!ordinary && !foam)
            || call.Arguments.FirstOrDefault(static argument => argument.Parameter?.Name == "handler")
                is not { } argument
            || ordinary && argument.Parameter!.Type.SpecialType != SpecialType.System_Delegate)
        {
            return;
        }

        var handler = UnwrapHandler(argument.Value);
        var method = call.TargetMethod.Name;
        if (foam)
        {
            aot!.Analyze(context, method, argument.Value, handler);
            return;
        }

        var signature = GetSignature(handler);
        if (handler is IConditionalOperation { WhenFalse: { } alternate } conditional)
        {
            if (FindReturnedStep(GetSignature(UnwrapHandler(alternate)), symbols) is null)
            {
                return;
            }
            signature = GetSignature(UnwrapHandler(conditional.WhenTrue));
        }
        if (signature is null || FindReturnedStep(signature, symbols) is not { } step)
        {
            return;
        }

        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.StepNotRunByEndpoint, argument.Value.Syntax.GetLocation())
            .What(Format(RouteHandlerAnalyzer_Analyze_StepNotRun, method));
        context.ReportDiagnostic(
            Advise(context, diagnostic, symbols, call, handler, signature, step).BuildDiagnostic());
    }

    private static IOperation UnwrapHandler(IOperation handler)
    {
        while (
            handler is IConversionOperation { OperatorMethod: null } conversion
            && (conversion.Conversion.IsReference || conversion is { IsImplicit: true, Operand: IConditionalOperation })
        )
        {
            handler = conversion.Operand;
        }
        return handler is IDelegateCreationOperation creation ? creation.Target : handler;
    }

    private static IMethodSymbol? GetSignature(IOperation handler)
        => handler switch
        {
            IAnonymousFunctionOperation lambda => lambda.Symbol,
            IMethodReferenceOperation reference => reference.Method,
            { Type: INamedTypeSymbol delegateType } => delegateType.DelegateInvokeMethod,
            _ => null
        };

    private static ITypeSymbol? FindReturnedStep(IMethodSymbol? signature, KnownTypeSymbols symbols)
    {
        if (signature is null)
        {
            return null;
        }
        var returned = signature.ReturnType;
        var step = EndpointParameterTypes.UnwrapNullable(
            returned.IsTask() ? ((INamedTypeSymbol)returned).TypeArguments[0] : returned);
        // Result<T> is already an executed outcome. Returning it does not hide unexecuted work.
        if (step.IsDefinition(symbols.Result))
        {
            return null;
        }
        return
            CompositionOperations.IsComputation(step, symbols)
            || step is ITypeParameterSymbol parameter
                && parameter.ConstraintTypes.Any(constraint => CompositionOperations.IsComputation(constraint, symbols))
            ? step
            : null;
    }

    private static FoamDiagnosticBuilder Advise(
        OperationAnalysisContext context,
        FoamDiagnosticBuilder diagnostic,
        KnownTypeSymbols symbols,
        IInvocationOperation call,
        IOperation handler,
        IMethodSymbol signature,
        ITypeSymbol step)
    {
        var method = call.TargetMethod.Name;
        if (symbols.StepEndpointExtensions is null)
        {
            return diagnostic.Guide(RouteHandlerAnalyzer_Advise_MissingPackage);
        }
        if (!StepEndpointSyntax.IsMapping(method))
        {
            return diagnostic.Guide(RouteHandlerAnalyzer_Advise_UnsupportedMapping);
        }
        if (signature.ReturnType.IsTask())
        {
            var returned = signature.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return diagnostic.Guide(Format(RouteHandlerAnalyzer_Advise_TaskResult, returned));
        }
        if (!HasClosedErrors(step, symbols))
        {
            var type = step.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            return diagnostic.Guide(Format(RouteHandlerAnalyzer_Advise_OpenErrorContract, type));
        }
        if (signature.ReturnType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return diagnostic.Guide(RouteHandlerAnalyzer_Advise_NullableStep);
        }
        if (handler is IMethodReferenceOperation
            && signature.Parameters.Length <= MaxParameters
            && signature.Parameters.All(static parameter => parameter.RefKind == RefKind.None))
        {
            var target = handler.Syntax.ToString();
            var lambda = MethodGroupLambda(context, handler.Syntax, signature);
            if (NeedsMetadata(signature, symbols))
            {
                return diagnostic.Guide(Format(RouteHandlerAnalyzer_Advise_MethodGroupWithMetadata, target, lambda));
            }
            return diagnostic.FixWithMessage(lambda, Format(RouteHandlerAnalyzer_Advise_MethodGroup, target, lambda));
        }
        if (signature.Parameters.Length > MaxParameters)
        {
            return diagnostic.Guide(
                Format(RouteHandlerAnalyzer_Advise_TooManyParameters, signature.Parameters.Length, MaxParameters));
        }
        if (handler.Syntax is ParenthesizedLambdaExpressionSyntax { ReturnType: not null })
        {
            return diagnostic.Guide(RouteHandlerAnalyzer_Advise_ExplicitReturnType);
        }
        var receiver =
            call.Instance ?? call.Arguments.FirstOrDefault(static argument => argument.Parameter?.Ordinal == 0)?.Value;
        if (handler is IAnonymousFunctionOperation && receiver is not null)
        {
            return diagnostic.Guide(Format(RouteHandlerAnalyzer_Advise_InlineLambda, receiver.Syntax, method));
        }
        return diagnostic.Guide(RouteHandlerAnalyzer_Advise_UseLambda);
    }

    private static string Format(string format, params object[] arguments)
        => string.Format(CultureInfo.InvariantCulture, format, arguments);

    private static bool NeedsMetadata(IMethodSymbol method, KnownTypeSymbols symbols)
    {
        return method.GetAttributes().Any(IsHandlerAttribute)
            || method.Parameters.Any(parameter =>
                parameter.HasExplicitDefaultValue || parameter.GetAttributes().Any(IsHandlerAttribute)
            );

        bool IsHandlerAttribute(AttributeData data)
            => data.AttributeClass is { } attribute
            && !attribute.IsDefinition(symbols.StepFactoryAttribute)
            && !SymbolEqualityComparer.Default.Equals(attribute, symbols.GeneratedCodeAttribute)
            && !IsCompilerAttribute(attribute);
    }

    private static bool IsCompilerAttribute(INamedTypeSymbol attribute)
        => attribute.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices"
            && attribute.Name
                is "CompilerGeneratedAttribute"
                    or "ExtensionAttribute"
                    or "NullableAttribute"
                    or "NullableContextAttribute"
        || attribute.ContainingNamespace.ToDisplayString() == "System" && attribute.Name == "ParamArrayAttribute";

    private static bool HasClosedErrors(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (symbols.FindVisibleType(WellKnownTypes.StepWithError) is not { } definition)
        {
            return false;
        }
        var comparer = SymbolEqualityComparer.Default;
        return comparer.Equals(type.OriginalDefinition, definition)
            || type.AllInterfaces.Any(contract => comparer.Equals(contract.OriginalDefinition, definition));
    }

    private static string MethodGroupLambda(
        OperationAnalysisContext context,
        SyntaxNode handler,
        IMethodSymbol signature)
    {
        var semanticModel = context.Operation.SemanticModel!;
        var position = handler.SpanStart;
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in handler.DescendantTokens())
        {
            names.Add(token.ValueText);
        }
        var parameters = new List<string>(signature.Parameters.Length);
        var arguments = new List<string>(signature.Parameters.Length);
        foreach (var parameter in signature.Parameters)
        {
            var name = parameter.Name;
            for (
                var suffix = 1;
                names.Contains(name) || !semanticModel.LookupSymbols(position, name: name).IsEmpty;
                suffix++)
            {
                name = FormattableString.Invariant($"{parameter.Name}{suffix}");
            }
            names.Add(name);
            name = CSharpIdentifier.Escape(name);
            var type = parameter.Type.ToMinimalDisplayString(semanticModel, position);
            parameters.Add($"{type} {name}");
            arguments.Add(name);
        }
        return $"({string.Join(", ", parameters)}) => {handler}({string.Join(", ", arguments)})";
    }
}
