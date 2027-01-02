using System.Globalization;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

internal sealed class EndpointNativeAotChecks(Compilation compilation, INamedTypeSymbol? asParameters)
{
    private readonly INamedTypeSymbol? _context = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.HttpContext");
    private readonly INamedTypeSymbol? _parameterInfo = compilation.GetTypeByMetadataName(
        "System.Reflection.ParameterInfo");
    private readonly INamedTypeSymbol? _formatProvider = compilation.GetTypeByMetadataName("System.IFormatProvider");
    private readonly INamedTypeSymbol? _valueTask = compilation.GetTypeByMetadataName(
        "System.Threading.Tasks.ValueTask`1");
    private readonly INamedTypeSymbol? _fromForm = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromFormMetadata");
    private readonly INamedTypeSymbol? _fromServices = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromServiceMetadata");
    private readonly INamedTypeSymbol? _fromKeyedServices = compilation.GetTypeByMetadataName(
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute");
    private readonly INamedTypeSymbol? _fromRoute = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromRouteMetadata");
    private readonly INamedTypeSymbol? _fromQuery = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromQueryMetadata");
    private readonly INamedTypeSymbol? _fromHeader = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromHeaderMetadata");
    private readonly INamedTypeSymbol? _fromBody = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IFromBodyMetadata");
    private readonly INamedTypeSymbol? _formFile = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.IFormFile");
    private readonly INamedTypeSymbol? _formFiles = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.IFormFileCollection");
    private readonly INamedTypeSymbol? _formCollection = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.IFormCollection");
    private readonly INamedTypeSymbol? _stringValues = compilation.GetTypeByMetadataName(
        "Microsoft.Extensions.Primitives.StringValues");
    private readonly INamedTypeSymbol? _parsable = compilation.GetTypeByMetadataName("System.IParsable`1");
    private readonly INamedTypeSymbol? _uri = compilation.GetTypeByMetadataName("System.Uri");
    private readonly INamedTypeSymbol? _metadata = compilation.GetTypeByMetadataName(
        "Microsoft.AspNetCore.Http.Metadata.IEndpointParameterMetadataProvider");
    private readonly INamedTypeSymbol? _requiresUnreferencedCode = compilation.GetTypeByMetadataName(
        "System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute");
    private readonly INamedTypeSymbol? _requiresDynamicCode = compilation.GetTypeByMetadataName(
        "System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute");

    private static SymbolEqualityComparer Symbols => SymbolEqualityComparer.Default;

    public void Analyze(OperationAnalysisContext context, string method, IOperation value, IOperation handler)
    {
        var inline = StepEndpointSyntax.GetInlineHandler(value.Syntax as ExpressionSyntax);
        var syntax = inline is null ? default : StepEndpointSyntax.GetParameters(inline);
        if (inline is null
            || handler is not IAnonymousFunctionOperation lambda
            || syntax.Count != lambda.Symbol.Parameters.Length)
        {
            Report(
                value.Syntax.GetLocation(),
                Format(EndpointNativeAotChecks_Analyze_OpaqueHandler, method, value.Syntax),
                EndpointNativeAotChecks_Analyze_WriteInlineLambda);
            return;
        }

        var allowsInferredBody = method is "MapPost" or "MapPut" or "MapPatch";
        foreach (var parameter in lambda.Symbol.Parameters)
        {
            var location = syntax[parameter.Ordinal].GetLocation();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var binding in EndpointParameterTypes.Read(parameter, compilation, asParameters))
            {
                var name = binding.Source is IPropertySymbol property
                    ? $"{parameter.Name}.{property.Name}"
                    : parameter.Name;
                if (binding.IsBound
                    && seen.Add(name)
                    && Advice(binding, allowsInferredBody) is { } advice)
                {
                    Report(location, Format(EndpointNativeAotChecks_Analyze_CannotBindParameter, method, name), advice);
                }
            }
        }

        void Report(Location location, string what, string fix)
            => context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.EndpointFailsUnderNativeAot, location)
                    .What(what)
                    .Guide(fix)
                    .BuildDiagnostic());
    }

    private string? Advice(EndpointParameterTypes.Binding binding, bool allowsInferredBody)
    {
        var type = binding.Type;
        var name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (binding.AuthoredType is INamedTypeSymbol { IsValueType: true } authored
            && Implements(authored, _metadata))
        {
            return Format(EndpointNativeAotChecks_Advice_MetadataStruct, name);
        }
        if (HasSource(_fromServices)
            || HasSource(_fromBody)
            || EndpointParameterTypes.HasAttribute(binding.Source, _fromKeyedServices)
            || EndpointParameterTypes.HasAttribute(binding.ConstructorParameter, _fromKeyedServices))
        {
            return null;
        }

        var form = HasSource(_fromForm);
        var text = form || HasSource(_fromRoute) || HasSource(_fromQuery) || HasSource(_fromHeader);
        var array = binding.AuthoredType is IArrayTypeSymbol;
        if (array && allowsInferredBody && !text)
        {
            return null;
        }
        var named = type as INamedTypeSymbol;
        var parse =
            !binding.IsGroup && named is not null
                ? FindBinder(named, "TryParse", method => TryParseRank(method, named))
                : null;
        var bind =
            !binding.IsGroup && !text && !array && named is not null
                ? FindBinder(named, "BindAsync", method => BindAsyncRank(method, named))
                : null;
        if (!binding.CanName
            && (
                type.TypeKind == TypeKind.TypeParameter
                || binding.IsGroup
                || bind is not null
                || parse is not null
                || named is not null && IsParsable(named)))
        {
            return Format(EndpointNativeAotChecks_Advice_UnusableType, name);
        }
        if (named is null)
        {
            return null;
        }
        if (binding.IsGroup)
        {
            return BinderAdvice(binding.Constructor, Format(EndpointNativeAotChecks_Advice_ConstructorName, name));
        }
        if (form && parse is null && !IsFormValue(named) && !IsParsable(named))
        {
            return Format(EndpointNativeAotChecks_Advice_FormModel, name);
        }
        if (bind is not null)
        {
            return named.IsValueType
                ? Format(EndpointNativeAotChecks_Advice_StructBinder, name)
                : BinderAdvice(bind, $"{name}.BindAsync");
        }
        return BinderAdvice(parse, $"{name}.TryParse");

        bool HasSource(INamedTypeSymbol? contract)
            => HasBindingSource(binding.Source, contract)
            || binding.ConstructorParameter is { } parameter && HasBindingSource(parameter, contract);
    }

    private bool IsParsable(INamedTypeSymbol type)
        => type.AllInterfaces.Any(contract =>
            Symbols.Equals(contract.OriginalDefinition, _parsable) && Symbols.Equals(contract.TypeArguments[0], type)
        );

    private bool IsFormValue(INamedTypeSymbol type)
        => type.SpecialType == SpecialType.System_String
        || type.TypeKind == TypeKind.Enum
        || Symbols.Equals(type, _formFile)
        || Symbols.Equals(type, _formFiles)
        || Symbols.Equals(type, _formCollection)
        || Symbols.Equals(type, _stringValues)
        || Symbols.Equals(type, _uri);

    private static bool HasBindingSource(ISymbol source, INamedTypeSymbol? contract)
        => source.GetAttributes().Any(data => data.AttributeClass is { } attribute && Implements(attribute, contract));

    private static bool Implements(INamedTypeSymbol type, INamedTypeSymbol? contract)
        => contract is not null && type.AllInterfaces.Contains(contract, Symbols);

    private static IMethodSymbol? FindBinder(INamedTypeSymbol type, string name, Func<IMethodSymbol, int> rank)
    {
        IMethodSymbol? best = null;
        var bestRank = 0;
        for (var current = type; current is not null; current = current.BaseType)
        {
            Consider(current);
        }
        if (best is null)
        {
            foreach (var contract in EndpointParameterTypes.BinderInterfaces(type))
            {
                Consider(contract);
            }
        }
        return best;

        void Consider(INamedTypeSymbol owner)
        {
            foreach (var member in owner.GetMembers(name))
            {
                if (member
                        is IMethodSymbol
                    {
                        IsStatic: true,
                        IsAbstract: false,
                        Arity: 0,
                        DeclaredAccessibility: Accessibility.Public
                    } method
                    && rank(method) is var candidate
                    && candidate > bestRank)
                {
                    bestRank = candidate;
                    best = method;
                }
            }
        }
    }

    private int BindAsyncRank(IMethodSymbol method, INamedTypeSymbol type)
    {
        if (method.ReturnType is not INamedTypeSymbol task
            || !Symbols.Equals(task.OriginalDefinition, _valueTask)
            || !Symbols.Equals(EndpointParameterTypes.UnwrapNullable(task.TypeArguments[0]), type)
            || method.Parameters.IsEmpty
            || !IsValueParameter(method.Parameters[0], _context))
        {
            return 0;
        }

        return method.Parameters.Length switch
        {
            1 => 1,
            2 when IsValueParameter(method.Parameters[1], _parameterInfo) => 2,
            _ => 0
        };
    }

    private int TryParseRank(IMethodSymbol method, INamedTypeSymbol type)
    {
        if (method.ReturnType.SpecialType != SpecialType.System_Boolean
            || method.Parameters.Length < 2
            || method.Parameters[0] is not { RefKind: RefKind.None, Type.SpecialType: SpecialType.System_String }
            || method.Parameters[method.Parameters.Length - 1] is not { RefKind: RefKind.Out } result
            || !Symbols.Equals(result.Type, type))
        {
            return 0;
        }

        return method.Parameters.Length switch
        {
            2 => 1,
            3 when IsValueParameter(method.Parameters[1], _formatProvider) => 2,
            _ => 0
        };
    }

    private static bool IsValueParameter(IParameterSymbol parameter, INamedTypeSymbol? type)
        => parameter.RefKind == RefKind.None && Symbols.Equals(parameter.Type, type);

    private string? BinderAdvice(IMethodSymbol? binder, string name)
    {
        if (binder is null)
        {
            return null;
        }
        string? trimmingReason = null;
        string? dynamicCodeReason = null;
        var dynamicCodeFirst = false;
        foreach (var attribute in binder.GetAttributes())
        {
            if (Symbols.Equals(attribute.AttributeClass, _requiresUnreferencedCode))
            {
                trimmingReason = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? "";
            }
            else if (Symbols.Equals(attribute.AttributeClass, _requiresDynamicCode))
            {
                dynamicCodeReason = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? "";
                dynamicCodeFirst = trimmingReason is null;
            }
        }

        return (trimmingReason, dynamicCodeReason) switch
        {
            ({ } trimming, { } dynamicCode) when dynamicCodeFirst => Format(
                EndpointNativeAotChecks_BinderAdvice_DynamicCodeThenUnreferencedCode,
                name,
                dynamicCode,
                trimming),
            ({ } trimming, { } dynamicCode) => Format(
                EndpointNativeAotChecks_BinderAdvice_UnreferencedCodeThenDynamicCode,
                name,
                trimming,
                dynamicCode),
            ({ } trimming, null) => Format(EndpointNativeAotChecks_BinderAdvice_UnreferencedCode, name, trimming),
            (null, { } dynamicCode) => Format(EndpointNativeAotChecks_BinderAdvice_DynamicCode, name, dynamicCode),
            _ => null
        };
    }

    private static string Format(string format, params object[] arguments)
        => string.Format(CultureInfo.InvariantCulture, format, arguments);
}
