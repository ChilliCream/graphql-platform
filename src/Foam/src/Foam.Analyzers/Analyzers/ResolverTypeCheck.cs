using Foam.Analyzers.Binding;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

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

        if (step.GetAttributes().FirstOrDefault(item => item.AttributeClass.IsDefinition(symbols.StepContractAttribute))
            is { } contract)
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
            .What(
                $"Foam cannot run the step '{step.Name}' of '{Name(method)}', "
                    + "so the GraphQL field fails at run time.");
        if (!ImportedStepContracts.For(context.Compilation).CanNameType(value))
        {
            ExplainName(builder, "value", value, context.Compilation);
        }
        else if (value.FindUseError() is { } part)
        {
            ExplainMark(builder, Describe("value", value, part), "obsolete", "Return a value of another type.");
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
        const string guide = "Use another error, or suppress this warning if the text is enough.";
        var compilation = context.Compilation;
        var builder = CreateBuilder(step, location);
        var answer = $"only gets its code and the text '{HotChocolateFileBuilder.FixedFailureMessage}'";
        if (!ImportedStepContracts.For(compilation).CanNameErrorType(error))
        {
            ExplainName(builder, "error", error, compilation);
        }
        else if (error.FindReportedPart(compilation) is { } part)
        {
            var mark = ReportedUse.FindTypeMark(part, compilation)!;
            ExplainMark(builder, Describe("error", error, part), mark, guide);
        }
        else if (ErrorTypeInfo.FindMessage(error, compilation)?.FindReportedUse(compilation) is { } mark)
        {
            var text = HotChocolateFileBuilder.GetDefaultMessage(ErrorTypeInfo.From(error, compilation));
            answer = $"gets the text '{text}' and not its message.";
            ExplainMark(builder, $"The property '{Name(error)}.Message'", mark, guide);
        }
        else
        {
            return;
        }

        builder.What(
            $"When the step '{step.Name}' of '{Name(method)}' fails with '{Name(error)}', the client {answer}");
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
                    .Found($"{subject} is not in the referenced version of the assembly '{assembly}'.")
                    .Guide("Reference the version that the step uses.");
            }
            else
            {
                builder
                    .Found($"{subject} is in the assembly '{assembly}', which this project does not reference.")
                    .Guide("Reference that assembly.");
            }
        }
        else if (type.FindPart(item => !IsAccessible(item, compilation)) is { } hidden)
        {
            builder
                .Found($"{Describe(role, type, hidden)} is not accessible from this project.")
                .Guide("Make it accessible, for example public.");
        }
        else
        {
            builder
                .Found($"{Describe(role, type, type)} has the same full name as another type or namespace.")
                .Guide("Rename one of them.");
        }
    }

    private static void ExplainMark(FoamDiagnosticBuilder builder, string subject, string mark, string guide)
        => builder.Found($"{subject} is marked as {mark}, and each use of it is reported.").Guide(guide);

    // Roslyn does not report a type of a referenced assembly as file-local. Its metadata name is '<File>F0__Name'.
    private static bool IsAccessible(INamedTypeSymbol type, Compilation compilation)
        => compilation.IsSymbolAccessibleWithin(type.OriginalDefinition, compilation.Assembly)
        && !type.IsFileLocal
        && !type.MetadataName.StartsWith("<", StringComparison.Ordinal);

    private static string Describe(string role, ITypeSymbol type, ITypeSymbol part)
        => SymbolEqualityComparer.Default.Equals(type, part)
            ? $"The {role} type '{Name(type)}'"
            : $"'{Name(part)}' in the {role} type '{Name(type)}'";

    private static string Name(IMethodSymbol method) => $"{method.ContainingType.Name}.{method.Name}";

    private static string Name(ITypeSymbol type)
        => type
            .WithNullableAnnotation(NullableAnnotation.None)
            .ToDisplayString(SymbolExtensions.s_nestedTypeFormat);

    private static FoamDiagnosticBuilder CreateBuilder(INamedTypeSymbol step, Location location)
        => FoamDiagnosticBuilder.Create(Errors.ResolverTypeNotUsable, location).Step(step.TypeName());
}
