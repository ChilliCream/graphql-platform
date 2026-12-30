using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Reports condition attributes that do not fit the kind of the step, its type parameters or its value.
/// </summary>
internal sealed class ConditionAttributeInspector(
    InspectionContext context,
    bool isComposition,
    ITypeSymbol value,
    string? privateMethod = null)
{
    private string Name => privateMethod is null ? context.Type.Name : context.Type.Name + "." + privateMethod;

    private bool HasAnswer => !isComposition && value.SpecialType == SpecialType.System_Boolean;

    /// <summary>
    /// Checks the attributes of the inputs, and drops the conditions that no caller can use.
    /// </summary>
    public EquatableArray<StepInputInfo> InspectInputs(
        ImmutableArray<IParameterSymbol> parameters,
        EquatableArray<StepInputInfo> inputs)
    {
        foreach (var parameter in parameters)
        {
            Inspect(parameter.GetAttributes(), parameter.Name);
            InspectAnswers(parameter.GetAttributes(), parameter.Name);
        }
        return inputs.All(static input => !input.HasOpenConditions && input.AnswerProofs.Count == 0)
            ? inputs
            : new(
                inputs.Select(input =>
                    input with
                    {
                        OpenRequires = KeepTypeParameters(input.OpenRequires),
                        OpenEnsures = isComposition ? default : KeepTypeParameters(input.OpenEnsures),
                        AnswerProofs = HasAnswer
                            ? new(input.AnswerProofs.Where(proof => !proof.IsOpen || IsTypeParameter(proof.Fact)))
                            : default
                    }
                ));
    }

    /// <summary>
    /// Checks the attributes of the returned value, and reads the type parameters that they name.
    /// </summary>
    public EquatableArray<string> InspectResult(IMethodSymbol execute)
    {
        var attributes = execute.GetReturnTypeAttributes();
        Inspect(attributes, target: null);
        InspectAnswers(attributes, input: null);
        return isComposition
            ? default
            : KeepTypeParameters(
                OpenConditions
                    .Read(execute, attributes, context.Symbols.ProvesNameAttribute, context.SemanticModel.Compilation)
                    .Open);
    }

    private void Inspect(ImmutableArray<AttributeData> attributes, string? target)
    {
        var symbols = context.Symbols;
        foreach (var attribute in attributes)
        {
            var type = attribute.AttributeClass;
            if (!isComposition && type.IsDefinition(symbols.EnsuresAttribute))
            {
                var fact = ReadFact(type!);
                Report(
                    WrongKind(attribute, $"Ensures<{fact}>", target)
                        .FixWithMessage(
                            $"Proves<{fact}>",
                            string.Format(ConditionAttributeInspector_Inspect_Fix, fact, Name)));
            }
            else if (isComposition && type.IsDefinition(symbols.ProvesAttribute))
            {
                var fact = ReadFact(type!);
                Report(
                    WrongKind(attribute, $"Proves<{fact}>", target)
                        .FixWithMessage(
                            $"Ensures<{fact}>",
                            string.Format(ConditionAttributeInspector_Inspect_FixCompositionProof, fact)));
            }
            else if ((
                    type.IsDefinition(symbols.ProvesNameAttribute) || type.IsDefinition(symbols.RequiresNameAttribute))
                && OpenConditions.ReadName(attribute) is { } name)
            {
                if (isComposition && type.IsDefinition(symbols.ProvesNameAttribute))
                {
                    Report(
                        WrongKind(attribute, $"Proves(nameof({name}))", target)
                            .Guide(ConditionAttributeInspector_Inspect_Guide));
                }
                else if (!IsTypeParameter(name))
                {
                    Report(UnknownName(attribute, name));
                }
            }
        }
    }

    /// <summary>
    /// Checks that a leaf uses <c>When</c> exactly where its answer decides.
    /// </summary>
    private void InspectAnswers(ImmutableArray<AttributeData> attributes, string? input)
    {
        if (isComposition)
        {
            return;
        }

        foreach (var attribute in attributes)
        {
            if (ReadProof(attribute) is not { } fact)
            {
                continue;
            }

            var dependsOnAnswer = AnswerProofInspector.DependsOnAnswer(attribute);
            if (dependsOnAnswer && (input is null || !HasAnswer))
            {
                Report(
                    Create(Errors.ProofWithoutAnswer, attribute)
                        .What(
                            input is null
                                ? string.Format(ConditionAttributeInspector_InspectAnswers_What, Name)
                                : string.Format(
                                    ConditionAttributeInspector_InspectAnswers_WhatInputWithoutAnswer,
                                    Name,
                                    input,
                                    value.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)))
                        .Guide(
                            input is null
                                ? ConditionAttributeInspector_InspectAnswers_GuideReturn
                                : ConditionAttributeInspector_InspectAnswers_GuideInput));
            }
            else if (!dependsOnAnswer && input is not null && HasAnswer)
            {
                Report(
                    Create(Errors.ProofIgnoresAnswer, attribute)
                        .What(
                            string.Format(
                                ConditionAttributeInspector_InspectAnswers_WhatProofIgnoresAnswer,
                                Name,
                                fact,
                                input))
                        .Guide(ConditionAttributeInspector_InspectAnswers_Guide));
            }
        }
    }

    private string? ReadProof(AttributeData attribute)
        => attribute.AttributeClass.IsDefinition(context.Symbols.ProvesAttribute) ? ReadFact(attribute.AttributeClass!)
        : attribute.AttributeClass.IsDefinition(context.Symbols.ProvesNameAttribute)
        && OpenConditions.ReadName(attribute) is { } name
        && IsTypeParameter(name)
            ? name : null;

    private FoamDiagnosticBuilder WrongKind(AttributeData attribute, string declared, string? target)
        => Create(Errors.WrongConditionAttribute, attribute)
            .What(
                string.Format(
                    isComposition
                        ? ConditionAttributeInspector_WrongKind_Composition
                        : ConditionAttributeInspector_WrongKind_Leaf,
                    Name,
                    declared,
                    target ?? ConditionAttributeInspector_WrongKind_Result));

    private FoamDiagnosticBuilder UnknownName(AttributeData attribute, string name)
    {
        var parameters = context.Type.TypeParameters;
        return Create(Errors.UnknownConditionName, attribute)
            .What(string.Format(ConditionAttributeInspector_UnknownName_What, Name, name))
            .Guide(
                parameters.IsEmpty
                    ? ConditionAttributeInspector_UnknownName_Guide
                    : string.Format(
                        ConditionAttributeInspector_UnknownName_GuideTypeParameters,
                        string.Join(" or ", parameters.Select(static item => $"'nameof({item.Name})'"))));
    }

    private FoamDiagnosticBuilder Create(DiagnosticDescriptor descriptor, AttributeData attribute)
        => FoamDiagnosticBuilder
            .Create(
                descriptor,
                attribute.ApplicationSyntaxReference is { } syntax
                    ? LocationInfo.At(Location.Create(syntax.SyntaxTree, syntax.Span))
                    : context.Site)
            .Step(context.Type.GetStepIdentity().DisplayName + (privateMethod is null ? "" : "." + privateMethod));

    private void Report(FoamDiagnosticBuilder diagnostic) => context.Diagnostics.Add(diagnostic.Build());

    private string ReadFact(INamedTypeSymbol attribute)
        => PlanAnalysisState.DisplayType(
            GeneratedTypeNames.For(context.SemanticModel.Compilation).Format(attribute.TypeArguments[0]));

    private EquatableArray<string> KeepTypeParameters(EquatableArray<string> names)
        => names.All(IsTypeParameter) ? names : new(names.Where(IsTypeParameter));

    private bool IsTypeParameter(string name) => context.Type.TypeParameters.Any(parameter => parameter.Name == name);
}
