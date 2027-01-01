using System.Globalization;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints the lowered tree and its already-mapped expression helpers.
/// </summary>
internal sealed partial class PlanFileBuilder(PlanFileInfo model, string? privateCaller) : FileBuilderBase
{
    private const string ReturnPrefix = "return ";
    private const string RestoreObsolete = PragmaWarningScope.Restore + " " + ObsoleteWarnings + "\n";
    private const string DisableObsolete = PragmaWarningScope.Disable + " " + ObsoleteWarnings + "\n";

    // CS1998: a composition that only returns a value awaits nothing.
    private const string HeaderWarnings = "CS1591, CS1998, CS8019";
    private const string ObliviousHeaderWarnings = HeaderWarnings + ", CS8669";
    private static readonly string s_returnOffset = ReturnPrefix.Length.ToString(CultureInfo.InvariantCulture);

    private readonly StepFileInfo _step = new(model.Record);
    private readonly string _authoredFile = PlanLowering.LineDirectiveFile(model.Source.Path);

    protected override void WriteFile(CancellationToken cancellationToken)
    {
        // In an annotations-disabled composition, C# reports CS8632 on the authored
        // annotation. Keep the annotation in the copy (including nullable value types),
        // but don't repeat the diagnostic as the generated-only CS8669.
        var headerWarnings = model.Source.AnnotationsEnabled ? HeaderWarnings : ObliviousHeaderWarnings;
        WriteHeader(
            model.Source.AnnotationsEnabled ? "#nullable enable annotations" : "#nullable disable annotations",
            headerWarnings);
        foreach (var alias in model.ExternAliases)
        {
            Writer.Line(alias);
        }
        var disableAll = false;
        string? disabledIds = null;
        string? restoredIds = null;
        foreach (var directive in model.Source.Scope)
        {
            if (directive == PragmaWarningScope.Disable)
            {
                disableAll = true;
            }
            else if (directive.StartsWith(PragmaWarningScope.Disable + " ", StringComparison.Ordinal))
            {
                disabledIds = WithoutHeaderWarnings(
                    directive.Substring(PragmaWarningScope.Disable.Length + 1),
                    headerWarnings);
            }
            else if (directive.StartsWith(PragmaWarningScope.Restore + " ", StringComparison.Ordinal))
            {
                restoredIds = WithoutHeaderWarnings(
                    directive.Substring(PragmaWarningScope.Restore.Length + 1),
                    headerWarnings);
            }
            else
            {
                Writer.Line(directive);
            }
        }
        BeginContainingTypes(model.Record.Shape.Group);
        var outer = model.Record.Shape.PrivateCompositionOwner;
        BeginType($"partial {model.Record.Shape.Declaration} {outer ?? model.Owner}");
        if (outer is not null)
        {
            BeginPrivateComposition(outer);
        }
        new RunMethodWriter(Writer, _step).WriteComposition(model);
        if (!model.CompiledMembers.IsDefaultOrEmpty)
        {
            foreach (var member in model.CompiledMembers)
            {
                Writer.Line(member);
            }
        }
        if (model.Record.CountedAnswers.Count != 0)
        {
            Writer.Line(CountedAnswerInfo.Write(model.Record.CountedAnswers));
        }
        if (model.Record.SelectedSteps.Count != 0)
        {
            Writer.Line(SelectedStepSites.Write(model.Record.SelectedSteps));
        }
        WritePlanHolder();
        var planType = $"global::Foam.PlanNode<{model.Owner}, {model.Record.Contract.Value}>";
        Writer.Line(RunMethodWriter.Browsable);
        Writer.Line($"public static {planType} __FoamSharedPlan => __FoamPlanHolder.Plan.Root;");
        if (model.CompiledSiteFields.IsDefaultOrEmpty)
        {
            Writer.Open($"private static {planType} __FoamBuildNodes()");
            WriteBuildNodes("return ", ";");
            Writer.Close();
        }
        if (outer is not null)
        {
            EndType();
        }
        // Obsolete checks apply to copies, but not to the generated signatures or bodies around them.
        var beforeCopy =
            disableAll
                ? PragmaWarningScope.Disable
                    + "\n"
                    + (restoredIds is null ? null : PragmaWarningScope.Restore + " " + restoredIds + "\n")
            : disabledIds is null ? RestoreObsolete
            : RestoreObsolete + PragmaWarningScope.Disable + " " + disabledIds + "\n";
        // General suppression needs a general reset; reapply the header before any code.
        var reset =
            PragmaWarningScope.Restore
            + "\n"
            + PragmaWarningScope.Disable
            + " "
            + headerWarnings
            + ", "
            + ObsoleteWarnings
            + "\n";
        var afterCopy =
            disableAll ? reset
            : disabledIds is null ? DisableObsolete
            : PragmaWarningScope.Restore + " " + disabledIds + "\n" + DisableObsolete;
        foreach (var helper in model.Helpers)
        {
            // Null facts only inform the compiler, so none of their warnings, authored or not, is wanted.
            var facts = helper.NullFacts is { } stated
                ? "#line hidden\n" + PragmaWarningScope.Disable + "\n" + stated + reset
                : null;
            WriteHelper(helper, facts + beforeCopy, afterCopy);
        }
        if (model.AssumeMethod is { } assume)
        {
            // A call to a method whose condition is never defined is analysed but not emitted.
            Writer.Line("[global::System.Diagnostics.Conditional(\"FOAM_NULL_FACTS\")]");
            Writer.Open(
                $"private static void {assume}([global::System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool condition)");
            Writer.Close();
        }
        if (model.BindMethod is { } bind)
        {
            // Appears only in an argument of the call above, so the assignment it receives is never made.
            Writer.Line($"private static bool {bind}<TFoamValue>(TFoamValue value) => true;");
        }
        EndType();
        EndContainingTypes(model.Record.Shape.Group);
        for (var i = 0; i < model.Source.NamespaceDepth; i++)
        {
            Writer.Line("}");
        }
    }

    private void WritePlanHolder()
    {
        BeginType("private static class __FoamPlanHolder");
        foreach (var variable in model.Variables)
        {
            Writer.Line(variable);
        }
        var type = $"global::Foam.Plan<{model.Owner}, {model.Record.Contract.Value}>";
        if (model.CompiledSiteFields.IsDefaultOrEmpty)
        {
            Writer.Line(
                $"internal static readonly {type} Plan = new(__FoamBuildNodes()) {{ IsRunByStepEntry = true }};");
        }
        else
        {
            foreach (var field in model.CompiledSiteFields)
            {
                Writer.Line($"internal static readonly {field.Type} {field.Name};");
            }
            Writer.Line($"internal static readonly {type} Plan;");
            Writer.Open("static __FoamPlanHolder()");
            WriteBuildNodes("Plan = new(", ") { IsRunByStepEntry = true };");
            Writer.Close();
        }
        EndType();
    }

    private void WriteBuildNodes(string prefix, string suffix)
    {
        if (model.Record.Shape.PrivateCompositionOwner is { } outer)
        {
            // The first caller builds the link to this method, without reading this method's plan.
            var plan = privateCaller is null
                ? $"{outer}.Plan"
                : $"{PrivateCompositionNames.Type(privateCaller)}.__FoamSharedPlan";
            Writer.Line($"var _ = {plan};");
        }
        foreach (var statement in model.Statements)
        {
            Writer.Line(statement);
        }
        if (!model.CompiledSiteFields.IsDefaultOrEmpty)
        {
            foreach (var field in model.CompiledSiteFields)
            {
                Writer.Line($"{field.Name} = {field.Node};");
            }
        }
        var root = model.Root.Name;
        if (model.HasCompiledMethod)
        {
            root +=
                $".WithCompiledAsync([global::System.Diagnostics.StackTraceHidden] static (ref {model.Owner} self, global::Foam.StepContext context) => {_step.InvokeRunAsync("self")})";
        }
        Writer.Line(prefix + root + suffix);
    }

    private static string? WithoutHeaderWarnings(string ids, string headerWarnings)
    {
        string[] separator = [", "];
        var headerIds = headerWarnings.Split(separator, StringSplitOptions.None);
        var result = string.Join(
            ", ",
            ids.Split(separator, StringSplitOptions.None).Except(headerIds, StringComparer.Ordinal));
        return result.Length == 0 ? null : result;
    }

    private void WriteHelper(PlanHelperInfo helper, string? beforeCopy, string? afterCopy)
    {
        if (helper.SourceUnion is { } union)
        {
            Writer.Line("#nullable enable annotations");
            Writer.Line(union);
            Writer.Line(
                model.Source.AnnotationsEnabled ? "#nullable enable annotations" : "#nullable disable annotations");
        }
        Writer.Line(helper.Declaration);
        if (helper is PlanHelperInfo.Block)
        {
            // Null facts are statements, so the authored block nests inside another one.
            if (helper.NullFacts is not null)
            {
                Writer.Write("{\n");
            }
            if (beforeCopy is not null)
            {
                Writer.Write(beforeCopy);
            }
            WriteHelperDirective(helper.Span, null);
            Writer.Write(helper.Expression);
            EndHelperMapping();
            if (afterCopy is not null)
            {
                Writer.Write(afterCopy);
            }
            if (helper.NullFacts is not null)
            {
                Writer.Write("}\n");
            }
            return;
        }

        // Only the declaration had indentation before the mapped authored text.
        Writer.Write("{\n");
        if (helper.Prologue is { } prologue)
        {
            Writer.Write(prologue);
        }
        if (helper.RethrowSites is { } sites)
        {
            Writer.Write($"int {sites.Local} = -1;\n");
        }
        if (helper.ErrorSelectorType is not null)
        {
            Writer.Write("try\n{\n");
        }
        if (beforeCopy is not null)
        {
            Writer.Write(beforeCopy);
        }
        WriteHelperDirective(
            helper.Span,
            helper.ExpressionOffset == 0
                ? s_returnOffset
                : (ReturnPrefix.Length + helper.ExpressionOffset).ToString(CultureInfo.InvariantCulture));
        Writer.Write(helper.Expression.StartsWith("\n", StringComparison.Ordinal) ? "return" : ReturnPrefix);
        Writer.Write(helper.Expression);
        Writer.Write(";");
        EndHelperMapping();
        if (afterCopy is not null)
        {
            Writer.Write(afterCopy);
        }
        if (helper.ErrorSelectorType is { } selectorType)
        {
            // Preserve the original payload in the exception, not the private matching wrapper.
            Writer.Write("}\n");
            if (helper.RethrowSites is { } rethrows)
            {
                for (var i = 0; i < rethrows.Spans.Length; i++)
                {
                    WriteSwitchCatch(
                        selectorType,
                        rethrows.Spans[i],
                        FormattableString.Invariant($"{rethrows.Local} == {i} && "));
                }

                // A switch inside a copied arm expression may use the selector without setting the index.
                WriteSwitchCatch(selectorType, rethrows.Spans[0]);
            }
            else
            {
                WriteSwitchCatch(selectorType, helper.RethrowSpan);
            }
        }
        Writer.Write("}\n");
    }

    private void WriteSwitchCatch(string selectorType, string? span, string? guard = null)
    {
        Writer.Write("catch (global::System.Runtime.CompilerServices.SwitchExpressionException exception)\n");
        Writer.Write($"    when ({guard}exception.UnmatchedValue is {selectorType} unmatched)\n");
        Writer.Write("{\n");
        if (span is not null)
        {
            // A sequence point starting before the offset maps to the entire authored span.
            WriteLineSpan(span, "5");
        }
        Writer.Write(
            "    throw new global::System.Runtime.CompilerServices.SwitchExpressionException(unmatched.Value);\n");
        if (span is not null)
        {
            Writer.Write("#line default\n");
        }
        Writer.Write("}\n");
    }

    private void WriteHelperDirective(string span, string? offset)
    {
        if (model.Source.WarningsEnabled)
        {
            // Placing this between the offset #line and the copy shifts the mapping by one line.
            Writer.Write("#nullable enable warnings\n");
        }
        WriteLineSpan(span, offset);
    }

    private void WriteLineSpan(string span, string? offset)
    {
        Writer.Write("#line ");
        Writer.Write(span);
        if (offset is not null)
        {
            Writer.Write(" ");
            Writer.Write(offset);
        }
        Writer.Write(" \"");
        Writer.Write(_authoredFile);
        Writer.Write("\"\n");
    }

    private void EndHelperMapping()
    {
        Writer.Write("\n#line default\n");
        if (model.Source.WarningsEnabled)
        {
            Writer.Write("#nullable disable warnings\n");
        }
    }
}
