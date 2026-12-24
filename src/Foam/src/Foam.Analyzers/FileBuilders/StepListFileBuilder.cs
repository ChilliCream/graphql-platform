using System.Globalization;
using System.Text;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the step list of an assembly and the <c>ValidateOnStart()</c> overload that passes it to the library.
/// </summary>
internal sealed class StepListFileBuilder(StepListInfo list) : FileBuilderBase
{
    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable", "CS1591");
        foreach (var alias in list.References.Select(static reference => reference.ExternAlias).Distinct())
        {
            if (alias is not null)
            {
                Writer.Line($"extern alias {alias};");
            }
        }

        var type = list.Leaves.Count == 0 && list.Plans.Count == 0 ? null : GetClassName(list.AssemblyName);
        if (type is not null)
        {
            Writer.Line($"[assembly: global::Foam.StepListAttribute(typeof(global::Foam.Generated.{type}))]");
        }
        // A declaration that another generator adds as ordinary output is not visible to this one. That is an
        // accepted limit: a declaration there that is not partial clashes with this one (CS0260).
        if (!list.DeclaresEmbeddedAttribute)
        {
            WriteEmbeddedAttribute();
        }
        if (type is not null)
        {
            WriteList(type, cancellationToken);
        }
        var lists = list.References.Select(static reference => reference.Type);
        WriteOverload(type is null ? [.. lists] : [$"global::Foam.Generated.{type}", .. lists]);
    }

    private void WriteEmbeddedAttribute()
    {
        Writer.Line();
        BeginNamespace("Microsoft.CodeAnalysis");
        Writer.Line("internal sealed partial class EmbeddedAttribute : global::System.Attribute { }");
        EndNamespace();
    }

    private void WriteList(string type, CancellationToken cancellationToken)
    {
        Writer.Line();
        BeginNamespace("Foam.Generated");
        Writer.Line(
            "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]");
        BeginType($"public static class {type}");
        Writer.Open("public static void AddTo(global::Foam.ServiceCheck check)");

        // Leaves come first, so that a report shows the declaration of a step.
        foreach (var leaf in list.Leaves)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var location = leaf.Location is { } source ? CallContractWriter.PrintLocation(source) : "null";
            Writer.Line($"check.Add(typeof({leaf.Type}), {leaf.Type}.__FoamServiceContract.Types, {location});");
        }
        foreach (var step in list.Plans)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Writer.Line($"check.Add({step}.Plan.Root);");
        }

        Writer.Close();
        EndType();
        EndNamespace();
    }

    private void WriteOverload(string[] lists)
    {
        Writer.Line();
        BeginNamespace("Microsoft.Extensions.DependencyInjection");
        // Embedded hides the overload from assemblies that see the internals of this one.
        Writer.Line("[global::Microsoft.CodeAnalysis.Embedded]");
        BeginType("internal static class FoamApplicationExtensions");
        Writer.Line("public static global::Foam.IFoamBuilder ValidateOnStart(this global::Foam.IFoamBuilder builder)");
        Writer.IncreaseIndent();
        Writer.Line(
            "=> global::Microsoft.Extensions.DependencyInjection.FoamServiceCheckExtensions.ValidateOnStart(builder, AddSteps);");
        Writer.DecreaseIndent();
        Writer.Line();
        const string addSteps = "private static void AddSteps(global::Foam.ServiceCheck check)";
        if (lists.Length == 1)
        {
            Writer.Line($"{addSteps} => {lists[0]}.AddTo(check);");
        }
        else
        {
            Writer.Open(addSteps);
            foreach (var type in lists)
            {
                Writer.Line($"{type}.AddTo(check);");
            }
            Writer.Close();
        }
        EndType();
        EndNamespace();
    }

    // Distinct assembly names give distinct class names. A dot between two letters or digits is one underscore and an
    // underscore is two, so no name produces the three underscores that start the code of any other character.
    private static string GetClassName(string assemblyName)
    {
        var name = new StringBuilder();
        if (char.IsDigit(assemblyName[0]))
        {
            name.Append('_');
        }

        for (var i = 0; i < assemblyName.Length; i++)
        {
            var character = assemblyName[i];
            if (char.IsLetterOrDigit(character))
            {
                name.Append(character);
            }
            else if (character == '_')
            {
                name.Append("__");
            }
            else if (character == '.'
                && i > 0
                && i < assemblyName.Length - 1
                && char.IsLetterOrDigit(assemblyName[i - 1])
                && char.IsLetterOrDigit(assemblyName[i + 1]))
            {
                name.Append('_');
            }
            else
            {
                name.Append("___").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
            }
        }

        return name.Append("Steps").ToString();
    }
}
