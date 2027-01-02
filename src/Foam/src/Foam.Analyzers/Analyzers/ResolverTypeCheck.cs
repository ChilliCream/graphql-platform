using Foam.Analyzers.Binding;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Reports the value and the errors of a step that the generated code of a Hot Chocolate resolver leaves out.
/// </summary>
internal static class ResolverTypeCheck
{
    public static void Analyze(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol method,
        INamedTypeSymbol step,
        Location location,
        KnownTypeSymbols symbols)
    {
        // The errors of a step that never runs do not matter.
        if (!HotChocolateResolverInspector.CanNameValue(step, symbols, context.Compilation))
        {
            AnalyzeValue(context, method, step, location, symbols);
            return;
        }

        if (step.GetAttributes()
                .FirstOrDefault(item => item.AttributeClass.IsDefinition(symbols.StepContractAttribute)) is
            { } contract)
        {
            foreach (var error in ImportedStepContracts.ReadDeclaredErrors(contract))
            {
                AnalyzeError(context, method, step, error, location);
            }
        }
    }

    private static void AnalyzeValue(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol method,
        INamedTypeSymbol step,
        Location location,
        KnownTypeSymbols symbols)
    {
        // A step whose declaration Foam rejects has no such interface, and an error of its own.
        if (step.AllInterfaces.FirstOrDefault(item => item.IsDefinition(symbols.Step))?.TypeArguments[0]
            is not { } value)
        {
            return;
        }

        var builder = CreateBuilder(step, location)
            .What(string.Format(ResolverTypeCheck_AnalyzeValue_What, step.Name, Name(method)));
        if (!ImportedStepContracts.For(context.Compilation).CanNameType(value))
        {
            ExplainName(builder, "value", value, context.Compilation);
        }
        else if (value.FindUseError() is { } part)
        {
            ExplainMark(
                builder,
                Describe("value", value, part),
                ReportedUse.Obsolete,
                ResolverTypeCheck_AnalyzeValue_GuideOtherValue);
        }
        context.ReportDiagnostic(builder.BuildDiagnostic());
    }

    private static void AnalyzeError(
        SyntaxNodeAnalysisContext context,
        IMethodSymbol method,
        INamedTypeSymbol step,
        ITypeSymbol error,
        Location location)
    {
        var compilation = context.Compilation;
        var builder = CreateBuilder(step, location);
        var usesDefaultMessage = false;
        var text = HotChocolateFileBuilder.FixedFailureMessage;
        if (!ImportedStepContracts.For(compilation).CanNameErrorType(error))
        {
            ExplainName(builder, "error", error, compilation);
        }
        else if (error.FindReportedPart(compilation) is { } part)
        {
            var mark = ReportedUse.FindTypeMark(part, compilation)!;
            ExplainMark(builder, Describe("error", error, part), mark, ResolverTypeCheck_AnalyzeError_GuideReportedUse);
        }
        else if (ErrorTypeInfo.FindMessage(error, compilation)?.FindReportedUse(compilation) is { } mark)
        {
            text = HotChocolateFileBuilder.GetDefaultMessage(ErrorTypeInfo.From(error, compilation));
            usesDefaultMessage = true;
            ExplainMark(
                builder,
                string.Format(ResolverTypeCheck_Describe_MessageProperty, Name(error)),
                mark,
                ResolverTypeCheck_AnalyzeError_GuideReportedUse);
        }
        else
        {
            return;
        }

        builder.What(
            string.Format(
                usesDefaultMessage
                    ? ResolverTypeCheck_AnalyzeError_WhatMessageUnavailable
                    : ResolverTypeCheck_AnalyzeError_WhatFallback,
                step.Name,
                Name(method),
                Name(error),
                text));
        context.ReportDiagnostic(builder.BuildDiagnostic());
    }

    private static void ExplainName(
        FoamDiagnosticBuilder builder,
        string role,
        ITypeSymbol type,
        Compilation compilation)
    {
        if (type.FindPart(static item => item.TypeKind == TypeKind.Error) is { } missing)
        {
            var subject = Describe(role, type, missing);
            var assembly = missing.ContainingAssembly.Name;
            if (compilation.SourceModule.ReferencedAssemblySymbols.Any(item => item.Name == assembly))
            {
                builder
                    .Found(string.Format(ResolverTypeCheck_ExplainName_Found, subject, assembly))
                    .Guide(ResolverTypeCheck_ExplainName_Guide);
            }
            else
            {
                builder
                    .Found(string.Format(ResolverTypeCheck_ExplainName_FoundMissingReference, subject, assembly))
                    .Guide(ResolverTypeCheck_ExplainName_GuideMissingReference);
            }
        }
        else if (type.FindPart(item => !IsAccessible(item, compilation)) is { } hidden)
        {
            builder
                .Found(string.Format(ResolverTypeCheck_ExplainName_FoundInaccessibleType, Describe(role, type, hidden)))
                .Guide(ResolverTypeCheck_ExplainName_GuideInaccessibleType);
        }
        else
        {
            builder
                .Found(string.Format(ResolverTypeCheck_ExplainName_FoundTypeNameCollision, Describe(role, type, type)))
                .Guide(ResolverTypeCheck_ExplainName_GuideTypeNameCollision);
        }
    }

    private static void ExplainMark(FoamDiagnosticBuilder builder, string subject, string mark, string guide)
    {
        var found = mark switch
        {
            ReportedUse.Obsolete => ResolverTypeCheck_ExplainMark_FoundObsolete,
            ReportedUse.Experimental => ResolverTypeCheck_ExplainMark_FoundExperimental,
            _ => ResolverTypeCheck_ExplainMark_FoundPreview
        };
        builder.Found(string.Format(found, subject)).Guide(guide);
    }

    // Roslyn does not report a type of a referenced assembly as file-local. Its metadata name is '<File>F0__Name'.
    private static bool IsAccessible(INamedTypeSymbol type, Compilation compilation)
        => compilation.IsSymbolAccessibleWithin(type.OriginalDefinition, compilation.Assembly)
        && !type.IsFileLocal
        && !type.MetadataName.StartsWith("<", StringComparison.Ordinal);

    private static string Describe(string role, ITypeSymbol type, ITypeSymbol part)
        => SymbolEqualityComparer.Default.Equals(type, part)
            ? string.Format(ResolverTypeCheck_Describe_Type, role, Name(type))
            : string.Format(ResolverTypeCheck_Describe_TypePart, Name(part), role, Name(type));

    private static string Name(IMethodSymbol method) => $"{method.ContainingType.Name}.{method.Name}";

    private static string Name(ITypeSymbol type)
        => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(SymbolExtensions.s_nestedTypeFormat);

    private static FoamDiagnosticBuilder CreateBuilder(INamedTypeSymbol step, Location location)
        => FoamDiagnosticBuilder.Create(Errors.ResolverTypeNotUsable, location).Step(step.TypeName());
}
