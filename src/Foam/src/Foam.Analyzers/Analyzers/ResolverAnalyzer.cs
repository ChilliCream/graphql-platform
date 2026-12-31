using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Checks where guarded steps become runnable and that steps returned by Hot Chocolate resolvers can be GraphQL fields.
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ResolverAnalyzer : DiagnosticAnalyzer
{
    /// <inheritdoc />
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
    [
        Errors.ResolverWithoutValue,
        Errors.ResolverHidesStep,
        Errors.ResolverTypeNotUsable,
        Errors.GuardedStepOutsideComposition
    ];

    /// <inheritdoc />
    public override void Initialize(AnalysisContext context)
    {
        context.EnableConcurrentExecution();
        context.ConfigureGeneratedCodeAnalysis(
            GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.RegisterCompilationStartAction(static start =>
        {
            var symbols = KnownTypeSymbols.GetOrCreate(start.Compilation);
            if (symbols.StepMarker is not null)
            {
                GuardedStepUse.Register(start, symbols);
            }
            if (symbols.HotChocolate is { } types)
            {
                start.RegisterSyntaxNodeAction(
                    context => Analyze(context, symbols, types),
                    SyntaxKind.MethodDeclaration,
                    SyntaxKind.PropertyDeclaration);
            }
        });
    }

    private static void Analyze(
        SyntaxNodeAnalysisContext context,
        KnownTypeSymbols symbols,
        HotChocolateTypeSymbols types)
    {
        // The implementation part of a partial member is the same resolver.
        if (context.ContainingSymbol is not { } member
            || member
                is IMethodSymbol { PartialDefinitionPart: not null }
                    or IPropertySymbol { PartialDefinitionPart: not null })
        {
            return;
        }

        var type = HotChocolateResolverInspector.GetReturnType(member);
        var step = FindStep(type, symbols);
        if (step is null && !IsListOfSteps(type, symbols)
            || !HotChocolateResolverInspector.IsResolver(member, types))
        {
            return;
        }

        var (returned, expression) = context.Node is PropertyDeclarationSyntax property
            ? (property.Type, property.ExpressionBody?.Expression ?? property.Initializer?.Value)
            : ReadMethod((MethodDeclarationSyntax)context.Node);
        if (step is not null && HasNoValue(step, symbols))
        {
            context.ReportDiagnostic(
                FoamDiagnosticBuilder
                    .Create(Errors.ResolverWithoutValue, returned.GetLocation())
                    .Step(step.TypeName())
                    .What(
                        string.Format(
                            ResolverAnalyzer_Analyze_What,
                            member.ContainingType.Name,
                            member.Name,
                            Name(step)))
                    .Found(ResolverAnalyzer_Analyze_Found)
                    .Guide(ResolverAnalyzer_Analyze_Guide)
                    .BuildDiagnostic());
            return;
        }

        if (member is IMethodSymbol method
            && step is { TypeKind: TypeKind.Class or TypeKind.Struct }
            && step.HasAttribute(symbols.StepContractAttribute)
            && !HotChocolateResolverInspector.IsReplacedNodeResolver(method, types)
            && GuardedStepUse.ReportResolverReturn(context, method, step, returned, symbols))
        {
            return;
        }

        var builder = FoamDiagnosticBuilder.Create(Errors.ResolverHidesStep, returned.GetLocation());
        if (!HotChocolateResolverInspector.HasConfiguredField(member, types)
            && Explain(builder, context, type, step, expression, symbols))
        {
            context.ReportDiagnostic(
                builder
                    .What(
                        string.Format(
                            ResolverAnalyzer_Analyze_WhatUnsupportedResolverReturn,
                            member.ContainingType.Name,
                            member.Name))
                    .BuildDiagnostic());
            return;
        }

        if (member is IMethodSymbol resolver
            && HotChocolateResolverInspector.FindStep(resolver, symbols) is { Arity: 0 } runnable)
        {
            ResolverTypeCheck.Analyze(context, resolver, runnable, returned.GetLocation(), symbols);
        }

        static (TypeSyntax, ExpressionSyntax?) ReadMethod(MethodDeclarationSyntax method)
            => (method.ReturnType, SelfCallingMethod.FindReturnedExpression(method));
    }

    // Adds the cause and the edit, or returns false when Foam can generate the field.
    private static bool Explain(
        FoamDiagnosticBuilder builder,
        SyntaxNodeAnalysisContext context,
        ITypeSymbol type,
        INamedTypeSymbol? step,
        ExpressionSyntax? expression,
        KnownTypeSymbols symbols)
    {
        if (step is null)
        {
            builder.Found(ResolverAnalyzer_Explain_Found).Guide(ResolverAnalyzer_Explain_Guide);
            return true;
        }

        if (step.TypeKind == TypeKind.Interface)
        {
            var guide =
                expression is not null
                && context.SemanticModel.GetTypeInfo(expression, context.CancellationToken).Type
                    is INamedTypeSymbol { Arity: 0 } record
                && record.HasAttribute(symbols.StepAttribute)
                    ? string.Format(ResolverAnalyzer_Explain_GuideStepExample, record.Name)
                    : ResolverAnalyzer_Explain_GuideStepRecord;
            builder.Found(string.Format(ResolverAnalyzer_Explain_FoundStepInterface, Name(step))).Guide(guide);
            return true;
        }

        builder.Step(step.TypeName());
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            builder.Found(ResolverAnalyzer_Explain_FoundNullableStep).Guide(ResolverAnalyzer_Explain_GuideNullableStep);
            return true;
        }

        if (step.Arity > 0)
        {
            var isWrapper = step.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Any(parameter => parameter.Type.IsDefinition(symbols.Step))
            );
            builder
                .Found(
                    isWrapper
                        ? string.Format(ResolverAnalyzer_Explain_FoundGenericWrapper, Name(step))
                        : string.Format(ResolverAnalyzer_Explain_FoundGenericStep, Name(step)))
                .Guide(isWrapper ? ResolverAnalyzer_Explain_GuideWrapper : ResolverAnalyzer_Explain_GuideGeneric);
            return true;
        }

        if (context.Node is PropertyDeclarationSyntax property)
        {
            builder.Found(ResolverAnalyzer_Explain_FoundResolverProperty);
            if (WriteMethod(property, expression, context.ContainingSymbol!.ContainingType, step) is { } method)
            {
                builder.FixWithMessage(method, string.Format(ResolverAnalyzer_Explain_Fix, method));
            }
            else
            {
                builder.Guide(ResolverAnalyzer_Explain_GuideResolverProperty);
            }
            return true;
        }
        return false;
    }

    // Hot Chocolate leaves out the 'Get' of a method, so the field keeps its name.
    private static string? WriteMethod(
        PropertyDeclarationSyntax property,
        ExpressionSyntax? expression,
        INamedTypeSymbol type,
        INamedTypeSymbol step)
    {
        var name = "Get" + property.Identifier.ValueText;
        if (expression is null || !type.GetMembers(name).IsEmpty)
        {
            return null;
        }

        // The method can have the name of the factory, which it would hide.
        var ns = step.NamespaceName();
        var factory = SyntaxFactory.ParseExpression(
            step.ContainingType is { } group
                ? $"{group.TypeName()}.{name}"
                : $"{(ns.Length == 0 ? "" : ns + ".")}Steps.{name}");
        var returned = expression.ReplaceNodes(
            expression
                .DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Where(item =>
                    item.Identifier.ValueText == name
                    && item.Parent is InvocationExpressionSyntax call
                    && call.Expression == item
                ),
            (item, _) => factory.WithTriviaFrom(item));
        return $"{property.Modifiers} {property.Type} {name}() => {returned};";
    }

    // Finds a step record, a nullable step struct, or an interface that only steps implement.
    private static INamedTypeSymbol? FindStep(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        var step = type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0] as INamedTypeSymbol
            : type as INamedTypeSymbol;
        return
            step is not null
            && (
                step.HasAttribute(symbols.StepAttribute)
                || step.TypeKind == TypeKind.Interface && IsStepInterface(step, symbols))
            ? step
            : null;
    }

    private static bool IsStepInterface(INamedTypeSymbol type, KnownTypeSymbols symbols)
        => type.IsDefinition(symbols.Step)
        || type.AllInterfaces.Any(item => item.IsDefinition(symbols.Step))
        || symbols.Step.Any(step => step.AllInterfaces.Contains(type, SymbolEqualityComparer.Default));

    // Follows ExtendedType.Helper.GetInnerListType of Hot Chocolate. A class that only implements IEnumerable<T> is an
    // object there and not a list.
    private static bool IsListOfSteps(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (type is IArrayTypeSymbol array)
        {
            return IsListOfSteps(array.ElementType, symbols) || FindStep(array.ElementType, symbols) is not null;
        }

        return type is INamedTypeSymbol list
            && (
                list.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T
                || IsListInterface(list)
                    ? HoldsStep(list)
                    : list.AllInterfaces.Any(item => IsListInterface(item) && HoldsStep(item)));

        // The item of a dictionary is a pair, whose value is a field.
        bool HoldsStep(INamedTypeSymbol item)
            => FindStep(
                item.TypeArguments[0] is INamedTypeSymbol { Name: "KeyValuePair", Arity: 2 } pair
                    ? pair.TypeArguments[1]
                    : item.TypeArguments[0],
                symbols)
                is not null;
    }

    private static bool IsListInterface(INamedTypeSymbol type)
        => type.OriginalDefinition.SpecialType
            is SpecialType.System_Collections_Generic_ICollection_T
                or SpecialType.System_Collections_Generic_IReadOnlyCollection_T
        || type is { Name: "IAsyncEnumerable" or "IQueryable", Arity: 1 };

    // A step whose declaration Foam rejects does not implement the interface, so its value is unknown.
    private static bool HasNoValue(INamedTypeSymbol step, KnownTypeSymbols symbols)
        => step
            .AllInterfaces.Insert(0, step)
            .Any(item => item.IsDefinition(symbols.Step) && item.TypeArguments[0].IsDefinition(symbols.Unit));

    private static string Name(INamedTypeSymbol type)
        => type.WithNullableAnnotation(NullableAnnotation.None)
            .ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
}
