using System.Globalization;
using System.Text;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the declaration needed for semantic checks after a plan has been rejected.
/// </summary>
internal sealed class RejectedPlanFileBuilder(RecordGenerationInfo record, string owner) : FileBuilderBase
{
    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable");
        foreach (var issue in record.BindingErrors)
        {
            if (issue.DescriptorId == Errors.ErrorSwitchWithoutCatchAll.Id)
            {
                Writer.Line(ErrorSwitchMarker(issue.Location.Path, issue.Location.Span.Start));
            }
        }
        foreach (var alias in record.Shape.ExternAliases)
        {
            Writer.Line($"extern alias {alias};");
        }
        var identity = record.Contract.Identity;
        var isPrivate = identity.PrivateOwnerArity is not null;
        var scope = record.Shape.Group?.Namespace ?? (isPrivate ? identity.PrivateOwner.Namespace : identity.Namespace);
        if (scope.Length != 0)
        {
            WriteFileScopedNamespace(scope);
        }
        BeginContainingTypes(record.Shape.Group);
        BeginType($"partial {record.Shape.Declaration} {owner}");
        if (isPrivate)
        {
            BeginType($"private readonly struct {PrivateCompositionNames.Type(identity.Name)}");
            EndType();
        }
        else
        {
            new RunMethodWriter(Writer, new StepFileInfo(record)).WriteRuntimeEntry();
            BeginType("private static class __FoamPlanHolder");
            Writer.Line($"internal static global::Foam.Plan<{owner}, {record.Contract.Value}> Plan");
            Writer.IncreaseIndent();
            Writer.Line(
                "=> throw new global::System.InvalidOperationException(\"The composition has no executable plan.\");");
            Writer.DecreaseIndent();
            EndType();
        }
        EndType();
        EndContainingTypes(record.Shape.Group);
    }

    internal static string ErrorSwitchMarker(string path, int position)
        => "// FOAM310 "
        + position.ToString(CultureInfo.InvariantCulture)
        + " "
        + Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
}
