using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Reports condition attributes that do not fit the kind of the step or its type parameters.
/// </summary>
internal sealed class ConditionAttributeInspector(InspectionContext context, bool isComposition)
{
    /// <summary>
    /// Checks the attributes of the inputs, and drops the named conditions that no caller can use.
    /// </summary>
    public EquatableArray<StepInputInfo> InspectInputs(EquatableArray<StepInputInfo> inputs)
    {
        if (StepConstructorInspector.FindSourceConstructor(context.Type, context.CancellationToken)
            is not { } constructor)
        {
            return inputs;
        }

        foreach (var parameter in constructor.Parameters)
        {
            Inspect(parameter.GetAttributes(), parameter.Name);
        }
        return inputs.All(static input => !input.HasOpenConditions)
            ? inputs
            : new(
                inputs.Select(input =>
                    input with
                    {
                        OpenRequires = KeepTypeParameters(input.OpenRequires),
                        OpenEnsures = isComposition ? default : KeepTypeParameters(input.OpenEnsures)
                    }
                ));
    }

    /// <summary>
    /// Checks the attributes of the returned value, and reads the type parameters that they name.
    /// </summary>
    public EquatableArray<string> InspectResult(IMethodSymbol execute)
    {
        var attributes = execute.GetReturnTypeAttributes();
        Inspect(attributes, "the result");
        return isComposition
            ? default
            : KeepTypeParameters(
                OpenConditions.Read(
                        execute,
                        attributes,
                        context.Symbols.ProvesNameAttribute,
                        context.SemanticModel.Compilation)
                    .Open);
    }

    private void Inspect(ImmutableArray<AttributeData> attributes, string target)
    {
        var symbols = context.Symbols;
        foreach (var attribute in attributes)
        {
            var type = attribute.AttributeClass;
            if (!isComposition && type.IsDefinition(symbols.PostAttribute))
            {
                var fact = ReadFact(type!);
                Report(
                    WrongKind(attribute, $"Post<{fact}>", target)
                        .FixWithMessage(
                            $"Proves<{fact}>",
                            $"Foam verifies 'Post' only on a composition. Write 'Proves<{fact}>' "
                                + $"if the code of '{context.Type.Name}' checks this."));
            }
            else if (isComposition && type.IsDefinition(symbols.ProvesAttribute))
            {
                var fact = ReadFact(type!);
                Report(
                    WrongKind(attribute, $"Proves<{fact}>", target)
                        .FixWithMessage(
                            $"Post<{fact}>",
                            $"Foam verifies what a composition guarantees. Write 'Post<{fact}>'."));
            }
            else if ((type.IsDefinition(symbols.ProvesNameAttribute) || type.IsDefinition(symbols.PreNameAttribute))
                && OpenConditions.ReadName(attribute) is { } name)
            {
                if (isComposition && type.IsDefinition(symbols.ProvesNameAttribute))
                {
                    Report(
                        WrongKind(attribute, $"Proves(nameof({name}))", target)
                            .Guide("Foam verifies what a composition guarantees. Remove the attribute."));
                }
                else if (!IsTypeParameter(name))
                {
                    Report(UnknownName(attribute, name));
                }
            }
        }
    }

    private FoamDiagnosticBuilder WrongKind(AttributeData attribute, string declared, string target)
        => Create(Errors.WrongConditionAttribute, attribute)
            .What(
                $"'{context.Type.Name}' declares '{declared}' on '{target}', "
                    + $"but it is a {(isComposition ? "composition" : "leaf")}.");

    private FoamDiagnosticBuilder UnknownName(AttributeData attribute, string name)
    {
        var parameters = context.Type.TypeParameters;
        return Create(Errors.UnknownConditionName, attribute)
            .What(
                $"'{context.Type.Name}' names the condition '{name}', but it has no type parameter with this name.")
            .Guide(
                parameters.IsEmpty
                    ? "Write the condition as a type argument."
                    : $"Write {string.Join(" or ", parameters.Select(static item => $"'nameof({item.Name})'"))}.");
    }

    private FoamDiagnosticBuilder Create(DiagnosticDescriptor descriptor, AttributeData attribute)
        => FoamDiagnosticBuilder
            .Create(
                descriptor,
                attribute.ApplicationSyntaxReference is { } syntax
                    ? LocationInfo.At(Location.Create(syntax.SyntaxTree, syntax.Span))
                    : context.Site)
            .Step(context.Type.GetStepIdentity().DisplayName);

    private void Report(FoamDiagnosticBuilder diagnostic) => context.Diagnostics.Add(diagnostic.Build());

    private string ReadFact(INamedTypeSymbol attribute)
        => PlanAnalysisState.DisplayType(
            GeneratedTypeNames.For(context.SemanticModel.Compilation).Format(attribute.TypeArguments[0]));

    private EquatableArray<string> KeepTypeParameters(EquatableArray<string> names)
        => names.All(IsTypeParameter) ? names : new(names.Where(IsTypeParameter));

    private bool IsTypeParameter(string name)
        => context.Type.TypeParameters.Any(parameter => parameter.Name == name);
}
