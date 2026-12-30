using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads positional inputs and the contracts on each factory parameter.
/// </summary>
internal static class StepInputInspector
{
    public static EquatableArray<StepInputInfo>? Inspect(InspectionContext context, RecordDeclarationSyntax record)
    {
        var type = context.Type;
        var model = context.SemanticModel;
        var symbols = context.Symbols;
        var site = context.Site;
        var diagnostics = context.Diagnostics;
        var cancellationToken = context.CancellationToken;
        if (record.ParameterList is null)
        {
            foreach (var part in type.DeclaringSyntaxReferences)
            {
                if (part.GetSyntax(cancellationToken) is RecordDeclarationSyntax { ParameterList: not null } other)
                {
                    record = other;
                    model = model.Compilation.GetSemanticModel(record.SyntaxTree);
                    break;
                }
            }
        }
        if (record.ParameterList is null)
        {
            return default(EquatableArray<StepInputInfo>);
        }

        var count = record.ParameterList.Parameters.Count;
        var result = new List<StepInputInfo>(count);
        var factoryNames = count > 1 ? new Dictionary<string, string>(StringComparer.Ordinal) : null;
        foreach (var parameter in record.ParameterList.Parameters)
        {
            if (model.GetDeclaredSymbol(parameter, cancellationToken) is not IParameterSymbol symbol)
            {
                continue;
            }

            if (!type.GetMembers(symbol.Name)
                    .OfType<IPropertySymbol>()
                    .Any(property =>
                        property.DeclaringSyntaxReferences.Any(reference =>
                            reference.SyntaxTree == parameter.SyntaxTree && reference.Span == parameter.Span
                        )
                    ))
            {
                diagnostics.Add(
                    FoamDiagnosticBuilder
                        .Create(Errors.NonPositionalStorage, site)
                        .Step(type.TypeName())
                        .Input(symbol.Name)
                        .What(string.Format(StepInputInspector_Inspect_What, type.Name))
                        .Found(string.Format(StepInputInspector_Inspect_Found, symbol.Name, record.ParameterList))
                        .Guide(string.Format(StepInputInspector_Inspect_Guide, RecordDeclaration(record)))
                        .Avoid(StepInputInspector_Inspect_Avoid)
                        .Build());
                return null;
            }

            if (symbol.RefKind != RefKind.None || symbol.IsParams)
            {
                var replacement = FoamMessage.SingleLine(parameter.WithModifiers(default).ToString());
                diagnostics.Add(
                    FoamDiagnosticBuilder
                        .Create(Errors.NonValueInput, parameter.GetLocation())
                        .Step(type.TypeName())
                        .Input(symbol.Name)
                        .What(string.Format(StepInputInspector_Inspect_WhatNonValueInput, symbol.Name, type.Name))
                        .Found(string.Format(StepInputInspector_Inspect_FoundNonValueInput, parameter))
                        .FixWithMessage(replacement, string.Format(StepInputInspector_Inspect_Fix, replacement))
                        .Build());
            }
            var factoryName = CSharpIdentifier.GetParameterName(symbol.Name);
            if (factoryNames is not null
                && factoryNames.TryGetValue(factoryName, out var otherInput))
            {
                diagnostics.Add(
                    FoamDiagnosticBuilder
                        .Create(Errors.FactoryNameCollision, parameter.GetLocation())
                        .Step(type.TypeName())
                        .Input(symbol.Name)
                        .What(
                            string.Format(
                                StepInputInspector_Inspect_WhatFactoryNameCollision,
                                symbol.Name,
                                otherInput,
                                type.Name))
                        .Found(string.Format(StepInputInspector_Inspect_FoundFactoryNameCollision, factoryName))
                        .Guide(string.Format(StepInputInspector_Inspect_GuideFactoryNameCollision, symbol.Name))
                        .Build());
            }
            else
            {
                factoryNames?.Add(factoryName, symbol.Name);
            }
            var siteType = parameter.Type ?? (SyntaxNode)parameter;
            if (context.WriteType(symbol.Type, siteType, signature: true) is not { } name)
            {
                return null;
            }

            var input = CreateInput(context, symbol, parameter, name);
            if (context.HasUnnameableType)
            {
                return null;
            }

            if (input.IsChild && symbol.Type is INamedTypeSymbol step)
            {
                input = input with { ChildValue = context.WriteType(step.TypeArguments[0], siteType) };
            }
            result.Add(input);
        }
        return new EquatableArray<StepInputInfo>(result);
    }

    internal static string RecordDeclaration(RecordDeclarationSyntax record)
        => FoamMessage.SingleLine(
            (
                record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                    ? "readonly partial record struct "
                    : "partial record ")
                + record.Identifier.Text
                + record.TypeParameterList
                + record.ParameterList);

    internal static StepInputInfo CreateInput(
        InspectionContext context,
        IParameterSymbol symbol,
        ParameterSyntax parameter,
        string typeName)
    {
        var attributes = symbol.GetAttributes();
        var symbols = context.Symbols;
        var compilation = context.SemanticModel.Compilation;
        return CreateInput(
            symbol,
            compilation,
            symbols,
            typeName,
            context.ReadConditions(attributes, symbols.RequiresAttribute, parameter),
            context.ReadConditions(attributes, symbols.EnsuringAttributes, parameter),
            AnswerProofInspector.Read(
                symbol,
                symbols,
                compilation,
                attribute => context.WriteCondition(attribute, parameter)));
    }

    internal static StepInputInfo CreateInput(
        IParameterSymbol symbol,
        Compilation compilation,
        KnownTypeSymbols symbols,
        string? typeName = null,
        EquatableArray<string>? requires = null,
        EquatableArray<string>? ensures = null,
        EquatableArray<AnswerProofInfo>? answerProofs = null)
    {
        var child =
            symbol.OriginalDefinition.Type.IsDefinition(symbols.Step) && symbol.Type is INamedTypeSymbol step
                ? step.TypeArguments[0]
                : null;
        var attributes = symbol.GetAttributes();
        var owner = symbol.ContainingSymbol;
        var (required, openRequires) = OpenConditions.Read(
            owner,
            attributes,
            symbols.RequiresNameAttribute,
            compilation);
        var (ensured, openEnsures) = OpenConditions.Read(
            owner,
            attributes,
            symbols.ProvesNameAttribute,
            compilation,
            skipErrorTypes: true);
        return new(
            symbol.Name,
            typeName ?? GeneratedTypeNames.For(compilation).Format(symbol.Type),
            SymbolExtensions.DefaultFor(symbol, typeName),
            child is null ? null : GeneratedTypeNames.For(compilation).Format(child),
            Append(requires ?? ReadConditions(symbol, symbols.RequiresAttribute, compilation), required))
        {
            Ensures = Append(ensures ?? ReadConditions(symbol, symbols.EnsuringAttributes, compilation), ensured),
            OpenRequires = openRequires,
            OpenEnsures = openEnsures,
            AnswerProofs =
                answerProofs
                ?? AnswerProofInspector.Read(
                    symbol,
                    symbols,
                    compilation,
                    attribute =>
                        GeneratedTypeNames.For(compilation).Format(attribute.AttributeClass!.TypeArguments[0])),
            IsScalar = symbol.Type.IsScalar(),
            StaticType = FlowTypeInspector.Read(compilation, symbol.Type),
            ChildResultType = FlowTypeInspector.Read(compilation, child)
        };
    }

    private static EquatableArray<string> Append(EquatableArray<string> facts, EquatableArray<string> named)
        => named.Count == 0 ? facts : new(facts.Concat(named));

    internal static EquatableArray<string> ReadConditions(
        ISymbol symbol,
        System.Collections.Immutable.ImmutableArray<INamedTypeSymbol> definitions,
        Compilation compilation,
        bool runtime = false)
    {
        List<string>? conditions = null;
        foreach (var attribute in symbol.GetAttributes())
        {
            if (attribute.AttributeClass is { } type
                && type.IsDefinition(definitions)
                && !AnswerProofInspector.DependsOnAnswer(attribute))
            {
                (conditions ??= []).Add(GeneratedTypeNames.For(compilation).Format(type.TypeArguments[0], runtime));
            }
        }
        return conditions is null ? default : new(conditions);
    }
}
