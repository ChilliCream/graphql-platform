using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

internal sealed class RunMethodWriter(CodeWriter writer, StepFileInfo step)
{
    private const string Hidden = "[global::System.Diagnostics.StackTraceHidden]";
    internal const string Browsable =
        "[global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]";
    private const string Visible =
        "[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]";
    private const string Context = "(global::Foam.StepContext context)";

    public void WriteComposition(PlanFileInfo plan)
    {
        if (!plan.HasCompiledMethod)
        {
            WriteRuntimeEntry();
            return;
        }

        writer.Line(Browsable);
        writer.Line(Visible);
        writer.Open(step.AsyncRunSignature + Context);
        writer.Line("#line hidden");
        foreach (var statement in plan.CompiledStatements)
        {
            writer.Line(statement);
        }
        writer.Line("#line default");
        writer.Close();
    }

    public void WriteRuntimeEntry()
    {
        writer.Line(Hidden);
        writer.Line(Browsable);
        writer.Line(step.RunAsyncSignature + Context);
        writer.IncreaseIndent();
        writer.Line("=> context.Runtime.RunAsync(Plan, this, context);");
        writer.DecreaseIndent();
    }

    public void WriteLeaf()
    {
        if (step.HasAsyncResultExecute)
        {
            // Without runtime async, awaiting an async Execute here would only add a second box. The plan entry checks
            // cancellation and reports binding failures through the task, then returns Execute's own task.
            WriteRuntimeEntry();
            return;
        }

        writer.Line(Hidden);
        writer.Line(Browsable);
        writer.Open((step.IsSynchronousLeaf ? step.RunAsyncSignature : step.AsyncRunSignature) + Context);
        writer.Line("context.CancellationToken.ThrowIfCancellationRequested();");
        if (step.IsSynchronousLeaf)
        {
            WriteSynchronousLeaf();
        }
        else
        {
            writer.Line("var owner = this;");
            if (step.AwaitedLeafType is not null)
            {
                WriteAwaitedLeafResult(writer, step, "owner." + step.LeafCall);
            }
            else
            {
                writer.Line("return await __FoamExecute(ref owner, context).ConfigureAwait(false);");
            }
        }
        writer.Close();
    }

    internal static void WriteAwaitedLeafResult(CodeWriter writer, StepFileInfo step, string task)
    {
        var awaitTask = $"await {task}.ConfigureAwait(false)";
        if (step.Returns == ExecutionReturn.Nothing)
        {
            writer.Line(awaitTask + ";");
            writer.Line("return global::Foam.Flow.Ok();");
        }
        else
        {
            writer.Line($"{step.Value} value = {awaitTask};");
            writer.Line("return global::Foam.Flow.Ok(value);");
        }
    }

    private void WriteSynchronousLeaf()
    {
        switch (step.Returns)
        {
            case ExecutionReturn.Nothing:
                writer.Line(step.LeafCall + ";");
                writer.Line("return new(global::Foam.Flow.Ok());");
                break;
            case ExecutionReturn.Value:
                writer.Line($"return new(global::Foam.Flow.Ok({step.LeafCall}));");
                break;
            default:
                writer.Line($"return new({step.LeafCall});");
                break;
        }
    }
}
