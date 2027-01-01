using System.Globalization;
using System.Text;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the declaration needed for semantic checks after a plan has been rejected.
/// </summary>
internal sealed class RejectedPlanFileBuilder(
    RecordGenerationInfo record,
    string owner,
    PlanNodeRejectionInfo? rejection) : FileBuilderBase
{
    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable");
        if (rejection is { Reason: "statements before return" or TypeNameDiagnostic.Anonymous, Location: { } site })
        {
            WriteRejectedExpression(site);
        }
        foreach (var issue in record.BindingErrors)
        {
            if (issue.DescriptorId == Errors.UnrecognizedPlanConstruct.Id
                || issue.DescriptorId == Errors.TypeCannotBeNamed.Id)
            {
                WriteRejectedExpression(issue.Location);
            }
            if (issue.DescriptorId == Errors.ErrorSwitchWithoutCatchAll.Id)
            {
                Writer.Line(ErrorSwitchMarker(issue.Location.Path, issue.Location.Span.Start));
            }
            else if (issue.DescriptorId == Errors.StepReturningHelper.Id)
            {
                Writer.Line(BindingErrorMarker(issue.Location.Path, issue.Location.Span.Start));
            }
            else if (PrivateMethodDiagnostics.RejectsPlan(issue))
            {
                if (issue.Properties.Rejects(PrivateMethodDiagnostics.DeclarationRejection))
                {
                    Writer.Line(PrivateDeclarationMarker(issue.Location.Path, issue.Location.Span.Start));
                }
                foreach (var call in issue.AdditionalLocations)
                {
                    Writer.Line(BindingErrorMarker(call.Path, call.Span.Start));
                }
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
            BeginType(
                $"private readonly struct {PrivateCompositionNames.Type(identity.Name)}{record.Shape.TypeParameters}");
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

    private void WriteRejectedExpression(LocationInfo site)
    {
        var prefix = RejectedExpressionPrefix(site.Path);
        Writer.Line(FormattableString.Invariant($"{prefix}{site.Span.Start} {site.Span.Length}"));
    }

    internal static string RejectedExpressionPrefix(string path)
        => "// Rejected expression " + Convert.ToBase64String(Encoding.UTF8.GetBytes(path)) + " ";

    internal const string BindingErrorPrefix = "// Rejected call ";

    internal static string BindingErrorMarker(string path, int position) => Marker(BindingErrorPrefix, path, position);

    internal static string PrivateDeclarationMarker(string path, int position)
        => Marker("// Rejected private declaration ", path, position);

    internal static string ErrorSwitchMarker(string path, int position) => Marker("// FOAM310 ", path, position);

    private static string Marker(string prefix, string path, int position)
        => prefix
        + position.ToString(CultureInfo.InvariantCulture)
        + " "
        + Convert.ToBase64String(Encoding.UTF8.GetBytes(path));
}
