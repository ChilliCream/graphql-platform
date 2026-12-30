using System.Globalization;
using System.Text;
using Foam.Analyzers.Generators;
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
            if (issue.DescriptorId == Errors.ErrorSwitchWithoutCatchAll.Id
                || issue.DescriptorId == Errors.PrivateStepUsage.Id
                || issue.DescriptorId == Errors.InvalidExecuteResult.Id)
            {
                Writer.Line(DiagnosticMarker(issue.DescriptorId, issue.Location.Path, issue.Location.Span.Start));
            }
        }
        foreach (var alias in record.Shape.ExternAliases)
        {
            Writer.Line($"extern alias {alias};");
        }
        if (record.Contract.Namespace.Length != 0)
        {
            WriteFileScopedNamespace(record.Contract.Namespace);
        }
        BeginType($"partial {record.Shape.Declaration} {owner}");
        new RunMethodWriter(Writer, new StepFileInfo(record)).WriteRuntimeEntry();
        BeginType("private static class __FoamPlanHolder");
        Writer.Line($"internal static global::Foam.Plan<{owner}, {record.Contract.Value}> Plan");
        Writer.IncreaseIndent();
        Writer.Line(
            "=> throw new global::System.InvalidOperationException(\"The composition has no executable plan.\");");
        Writer.DecreaseIndent();
        EndType();
        EndType();
    }

    internal static string ErrorSwitchMarker(string path, int position)
        => DiagnosticMarker(Errors.ErrorSwitchWithoutCatchAll.Id, path, position);

    internal static string DiagnosticMarker(string id, string path, int position)
        => "// "
        + id
        + " "
        + position.ToString(CultureInfo.InvariantCulture)
        + " "
        + Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
}
