using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.FileBuilders;

internal sealed partial class PlanFileBuilder
{
    private void BeginPrivateComposition(string outer)
    {
        var contract = model.Record.Contract;
        var step = $"global::Foam.IStep<{contract.Value}>";
        var parameters = string.Join(
            ", ",
            contract.Inputs.Select(static input =>
                $"{input.Type} {CSharpIdentifier.Escape(input.Name)}"
                + (input.Default is { } value ? $" = {value}" : "")
            ));
        var arguments = string.Concat(
            contract.Inputs.Select(static input => ", " + CSharpIdentifier.Escape(input.Name)));
        var shape = model.Record.Shape;
        var factory = PrivateCompositionNames.Factory(contract.Name) + shape.TypeParameters;
        Writer.Line($"private {model.Owner} {factory}({parameters}){shape.TypeParameterConstraints}");
        Writer.Line($"    => new(this{arguments});");
        BeginType(
            $"private readonly struct {model.Owner} : {step}, global::Foam.IUnobservedStep"
                + shape.TypeParameterConstraints);
        Writer.Line($"internal readonly {outer} __FoamOwner;");
        var inputs = string.Concat(
            contract.Inputs.Select(
                static (input, index) => $", {input.Type} {PrivateCompositionNames.InputField(index)}"));
        for (var i = 0; i < contract.Inputs.Count; i++)
        {
            Writer.Line($"internal readonly {contract.Inputs[i].Type} {PrivateCompositionNames.InputField(i)};");
        }
        Writer.Open($"internal {PrivateCompositionNames.Type(contract.Name)}({outer} owner{inputs})");
        Writer.Line("__FoamOwner = owner;");
        for (var i = 0; i < contract.Inputs.Count; i++)
        {
            var field = PrivateCompositionNames.InputField(i);
            Writer.Line($"this.{field} = {field};");
        }
        Writer.Close();
        Writer.Line(
            $"private static global::Foam.Plan<{model.Owner}, {contract.Value}> Plan => __FoamPlanHolder.Plan;");
        Writer.Line($"global::Foam.IPlan<{contract.Value}> {step}.Plan => Plan;");
        Writer.Line(PlanLowering.Hidden);
        Writer.Line(
            $"internal global::System.Threading.Tasks.ValueTask<global::Foam.Result<{contract.Value}>> "
                + "__FoamRunPrivate(global::Foam.StepContext context)");
        Writer.Line("    => context.Runtime.RunAsync(Plan, this, context);");
    }
}
