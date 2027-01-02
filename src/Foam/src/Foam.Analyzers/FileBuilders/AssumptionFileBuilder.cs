using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the methods with which a test names the conditions that it takes for granted.
/// </summary>
internal sealed class AssumptionFileBuilder(AssumptionInfo model) : FileBuilderBase
{
    private const string Generated =
        $"[global::{WellKnownTypes.GeneratedCode}(\"{WellKnownTypes.FactoryGenerator}\", \"{WellKnownTypes.FactoryGeneratorVersion}\")]";

    protected override void WriteFile(CancellationToken cancellationToken)
    {
        // The method of a step can hide the one of a base step.
        WriteHeader("#nullable enable", "CS0108, CS0114");
        foreach (var alias in model.ExternAliases)
        {
            Writer.Line($"extern alias {alias};");
        }
        foreach (var steps in model.Members.GroupBy(static step => step.Namespace, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteMembers(steps);
        }
        if (model.Extensions.Count != 0)
        {
            WriteExtensions(cancellationToken);
        }
    }

    private void WriteMembers(IGrouping<string, GuardedStepInfo> steps)
    {
        if (steps.Key.Length != 0)
        {
            BeginNamespace(steps.Key);
        }
        foreach (var step in steps)
        {
            BeginContainingTypes(step.Group);
            BeginType(step.Declaration);
            Writer.Line(Generated);
            Writer.Line(
                $"internal {step.Type} {AssumptionInspector.MethodName}<{GetConditionName(step.TypeParameters)}>() => this;");
            EndType();
            EndContainingTypes(step.Group);
        }
        if (steps.Key.Length != 0)
        {
            EndNamespace();
        }
    }

    private void WriteExtensions(CancellationToken cancellationToken)
    {
        // One method serves uses that differ in nullable reference types, so it says nothing about them.
        Writer.Line("#nullable disable");
        if (!model.DeclaresEmbeddedAttribute)
        {
            WriteEmbeddedAttribute();
        }
        BeginNamespace("Foam.Testing");
        // Embedded hides the class from assemblies that see the internals of this one and have the same methods.
        Writer.Line("[global::Microsoft.CodeAnalysis.Embedded]");
        BeginType("internal static class __FoamAssumptions");
        foreach (var type in model.Extensions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writer.Line(Generated);
            Writer.Line(
                $"public static {type} {AssumptionInspector.MethodName}<TCondition>(this {type} step) => step;");
        }
        EndType();
        EndNamespace();
    }

    // The type parameter of a method hides one of the step, which the returned type needs.
    private static string GetConditionName(string? typeParameters)
    {
        var name = "TCondition";
        var used = typeParameters?.Trim('<', '>').Split([", "], StringSplitOptions.None) ?? [];
        while (used.Contains(name))
        {
            name += "_";
        }
        return name;
    }
}
