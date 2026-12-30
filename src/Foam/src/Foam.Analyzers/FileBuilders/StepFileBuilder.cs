using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.FileBuilders;

/// <summary>
/// Prints a batch of step declarations and their namespace-level factories.
/// </summary>
internal sealed class StepFileBuilder(SourceFileInfo file) : FileBuilderBase
{
    private const string Hidden = "[global::System.Diagnostics.StackTraceHidden]";

    protected override void WriteFile(CancellationToken cancellationToken)
    {
        WriteHeader("#nullable enable", "CS1591");
        foreach (var alias in file.Aliases)
        {
            Writer.Line($"extern alias {alias};");
        }
        foreach (var group in file.Namespaces)
        {
            WriteNamespace(group, cancellationToken);
        }
    }

    private void WriteNamespace(NamespaceFileInfo group, CancellationToken cancellationToken)
    {
        if (group.Name.Length != 0)
        {
            BeginNamespace(group.Name);
        }
        WriteFactories(group, cancellationToken);
        if (!group.Extensions.IsEmpty)
        {
            WriteExtensionFactories(group);
        }
        foreach (var step in group.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteStep(step);
        }
        if (group.Name.Length != 0)
        {
            EndNamespace();
        }
    }

    private void WriteFactories(NamespaceFileInfo group, CancellationToken cancellationToken)
    {
        BeginType("public static partial class Steps");
        foreach (var step in group.Steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            WriteFactory(step, step.FactoryParameters);
        }
        EndType();
        Writer.Line();
    }

    private void WriteExtensionFactories(NamespaceFileInfo group)
    {
        // A method declared with 'this' cannot be called by its short name via using static.
        BeginType("public static partial class StepExtensions");
        foreach (var step in group.Extensions)
        {
            WriteFactory(step, step.ExtensionParameters);
        }
        EndType();
        Writer.Line();
    }

    private void WriteStep(StepFileInfo model)
    {
        if (!model.IsInvalid)
        {
            WriteContract(model);
        }
        BeginType(model.Declaration);
        if (model.ResultConversion is { } conversion)
        {
            Writer.Line(RunMethodWriter.Browsable);
            Writer.Line("[global::System.Runtime.CompilerServices.CompilerGenerated]");
            Writer.Line(conversion);
        }
        if (!model.ErrorCases.IsDefaultOrEmpty)
        {
            WriteErrorUnion(model);
        }
        if (model.HasLeaf)
        {
            new RunMethodWriter(Writer, model).WriteLeaf();
        }
        if (model.HasReplace)
        {
            WriteReplace(model);
        }
        if (!model.ResultCases.IsDefaultOrEmpty)
        {
            WriteResult(model);
        }
        if (model.Handler is { } handler)
        {
            new MochaHandlerFileBuilder(Writer, handler, model.Type, model.Value).Write();
        }
        WritePlan(model);
        if (model.HasLeaf)
        {
            WriteLeafPlanHolder(model);
            if (!model.IsSynchronousLeaf)
            {
                WriteLeafExecute(model);
            }
            WriteServiceContract(model.LeafDependencies!.Services);
        }
        foreach (var step in model.PrivateSteps)
        {
            WritePrivateStep(step);
        }
        EndType();
    }

    private void WritePrivateStep(PrivateStepInfo model)
    {
        var contract = model.Contract;
        var name = PrivateStepInfo.GeneratedName(contract.Name);
        var type = $"global::Foam.IStep<{contract.Value}>";
        var types = $"{name}, {contract.Value}";
        var holder = $"global::Foam.StepBody<{contract.Value}>";
        var result = $"global::System.Threading.Tasks.ValueTask<global::Foam.Result<{contract.Value}>>";
        BeginType($"private readonly struct {name}({type} body) : {type}");
        Writer.Line($"private readonly {holder} _body = ({holder})body;");
        Writer.Line($"internal static global::Foam.Plan<{types}> Plan {{ get; }} = new(");
        Writer.IncreaseIndent();
        Writer.Line($"global::Foam.PlanNode.LeafAsync<{types}>(");
        Writer.IncreaseIndent();
        Writer.Line(
            $"{Hidden} static (ref {name} owner, global::Foam.StepContext context) => owner.RunAsync(context),");
        Writer.StartLine();
        Writer.Write("contract: ");
        new CallContractWriter(Writer).Write(
            PlanDependencyInfo.From(contract),
            contract.Services.Count == 0 ? null : "__FoamServiceContract.Types",
            stepType: null);
        Writer.Write(", declaredErrors: [");
        WriteTypes(contract.Errors);
        var location = model.Location is { } source ? CallContractWriter.PrintLocation(source) : "null";
        Writer.Write($"], location: {location})) {{ IsRunByStepEntry = true }};");
        Writer.EndLine();
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
        Writer.Line($"global::Foam.IPlan<{contract.Value}> {type}.Plan => Plan;");
        Writer.Line(Hidden);
        Writer.Open($"public {result} RunAsync(global::Foam.StepContext context)");
        Writer.Line("context.CancellationToken.ThrowIfCancellationRequested();");
        var arguments = StepFileInfo.FormatLeafArguments(model.ExecutionParameters, name, model.Location);
        Writer.Line($"return _body.InvokeAsync({arguments});");
        Writer.Close();
        WriteServiceContract(contract.Services);
        EndType();
    }

    private void WriteServiceContract(EquatableArray<string> services)
    {
        if (services.Count == 0)
        {
            return;
        }

        Writer.Line(RunMethodWriter.Browsable);
        Writer.Open("internal static class __FoamServiceContract");
        Writer.StartLine();
        Writer.Write(
            "internal static readonly global::System.Collections.Immutable.ImmutableArray<global::System.Type> Types = [");
        Writer.WriteSeparated(services.Select(static service => $"typeof({service})"));
        Writer.Write("];");
        Writer.EndLine();
        Writer.Close();
    }

    private void WriteFactory(StepFileInfo model, IEnumerable<string> parameters)
    {
        Writer.Line("[global::Foam.StepFactoryAttribute]");
        if (model.HasChild)
        {
            Writer.Line(
                $"[global::{WellKnownTypes.GeneratedCode}(\"{WellKnownTypes.FactoryGenerator}\", \"{WellKnownTypes.FactoryGeneratorVersion}\")]");
        }
        Writer.Line(model.FactorySignature(parameters));
        Writer.IncreaseIndent();
        Writer.StartLine();
        Writer.Write($"=> new {model.Type}(");
        Writer.WriteSeparated(model.FactoryArguments);
        Writer.Write(");");
        Writer.EndLine();
        Writer.DecreaseIndent();
    }

    private void WriteContract(StepFileInfo model)
    {
        if (!model.HasDetailedContract)
        {
            Writer.StartLine();
            Writer.Write("[global::Foam.StepContractAttribute");
            if (model.Errors.Count != 0
                || model.RuntimeTagBounds.Count != 0
                || model.HasOpenErrorContract
                || model.HandledChildErrors.Count != 0
                || model.RecoversChild
                || model.IsSynchronousLeaf
                || model.CanReplace)
            {
                Writer.Write("(");
                Writer.WriteSeparated(CompactContractArguments(model));
                Writer.Write(")");
            }
            Writer.Write("]");
            Writer.EndLine();
            return;
        }

        Writer.Line("[global::Foam.StepContractAttribute(");
        Writer.IncreaseIndent();
        WriteContractArrays(model.Errors, model.Ensures);
        WriteContractArrays(model.Resources, model.Supplies);
        Writer.Line(
            model.PreservesChildValue
                + (
                    model.RuntimeTagBounds.Count == 0
                        ? ""
                        : ", " + TypesArgument("RuntimeTagBounds", model.RuntimeTagBounds))
                + (model.HasOpenErrorContract ? ", HasOpenErrors = true" : "")
                + (
                    model.HandledChildErrors.Count == 0
                        ? ""
                        : ", " + TypesArgument("HandledChildErrors", model.HandledChildErrors))
                + (
                    model.OpenEnsures.Count == 0
                        ? ""
                        : ", EnsuresTypeParameters = new string[] { "
                            + string.Join(", ", model.OpenEnsures.Select(static name => $"\"{name}\""))
                            + " }")
                + (model.RecoversChild ? ", RecoversChild = true" : "")
                + (model.IsSynchronousLeaf ? ", IsSynchronous = true" : "")
                + ")]");
        Writer.DecreaseIndent();
    }

    private static IEnumerable<string> CompactContractArguments(StepFileInfo model)
    {
        foreach (var error in model.Errors)
        {
            yield return $"typeof({error})";
        }
        if (model.RuntimeTagBounds.Count != 0)
        {
            yield return TypesArgument("RuntimeTagBounds", model.RuntimeTagBounds);
        }
        if (model.HasOpenErrorContract)
        {
            yield return "HasOpenErrors = true";
        }
        if (model.HandledChildErrors.Count != 0)
        {
            yield return TypesArgument("HandledChildErrors", model.HandledChildErrors);
        }
        if (model.RecoversChild)
        {
            yield return "RecoversChild = true";
        }
        if (model.IsSynchronousLeaf)
        {
            yield return "IsSynchronous = true";
        }
        if (model.CanReplace)
        {
            yield return "CanReplace = true";
        }
    }

    private static string TypesArgument(string name, IEnumerable<string> types)
        => $"{name} = new global::System.Type[] {{ "
        + string.Join(", ", types.Select(static type => $"typeof({type})"))
        + " }";

    private void WriteContractArrays(IEnumerable<string> first, IEnumerable<string> second)
    {
        Writer.StartLine();
        Writer.Write("new global::System.Type[] { ");
        WriteTypes(first);
        Writer.Write(" }, new global::System.Type[] { ");
        WriteTypes(second);
        Writer.Write(" },");
        Writer.EndLine();
    }

    private void WriteErrorUnion(StepFileInfo model)
    {
        BeginPossiblyHiddenMember(model);
        new UnionStructWriter(Writer).Write("Error", "public", model.ErrorCases);
        EndPossiblyHiddenMember(model);
    }

    private void WriteReplace(StepFileInfo model)
    {
        // A typed result keeps the replacement to the errors of the step.
        var isTyped = !model.ResultCases.IsDefaultOrEmpty;
        var result = isTyped ? "Result" : $"global::Foam.Result<{model.Value}>";
        var visibility = isTyped ? model.ResultVisibility : model.Visibility;
        BeginPossiblyHiddenMember(model);
        Writer.Open(
            $"{visibility} static global::Foam.StepReplacement Replace("
                + $"global::System.Func<{model.Type}, global::Foam.StepContext, global::System.Threading.Tasks.ValueTask<{result}>> replacement)");
        EndPossiblyHiddenMember(model);
        Writer.Line("global::System.ArgumentNullException.ThrowIfNull(replacement);");
        Writer.Line();
        var create = $"return new global::Foam.StepReplacement.For<{model.Type}, {model.Value}>(";
        if (isTyped)
        {
            Writer.Line(create);
            Writer.IncreaseIndent();
            Writer.Line(
                $"{Hidden} async (step, context) => (await replacement(step, context).ConfigureAwait(false)).ToResult());");
            Writer.DecreaseIndent();
        }
        else
        {
            Writer.Line(create + "replacement);");
        }
        Writer.Close();
    }

    private void WriteResult(StepFileInfo model)
    {
        BeginPossiblyHiddenMember(model);
        new UnionStructWriter(Writer).Write(
            "Result",
            model.ResultVisibility,
            model.ResultCases,
            $", global::Foam.IStepResult<Result, {model.Value}>",
            () => WriteResultMembers(model));
        EndPossiblyHiddenMember(model);
    }

    private void BeginPossiblyHiddenMember(StepFileInfo model)
    {
        if (model.MayHidePlan)
        {
            Writer.Line("#pragma warning disable CS0108");
        }
    }

    private void EndPossiblyHiddenMember(StepFileInfo model)
    {
        if (model.MayHidePlan)
        {
            Writer.Line("#pragma warning restore CS0108");
        }
    }

    private void WriteResultMembers(StepFileInfo model)
    {
        var cases = model.ResultCases;
        var value = UnionStructWriter.ReadCase(cases, 0);
        Writer.Line($"public bool IsOk => {UnionStructWriter.Matches(0)};");
        Writer.Line(
            $"public {model.Value} Value => IsOk ? {value} : throw new global::System.InvalidOperationException(\"The step failed. Read Error, or check IsOk first.\");");
        Writer.Line();
        Writer.Open(
            $"public bool TryGetValue({(cases[0].IsReference || cases[0].CanBeNull ? "[global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] " : "")}out {model.Value} value)");
        Writer.Line($"value = IsOk ? {value} : default!;");
        Writer.Line("return IsOk;");
        Writer.Close();
        Writer.Line();
        if (cases.Length > 1)
        {
            var errorType = model.QualifiedType + ".Error";
            Writer.Open($"public {errorType} Error");
            Writer.Open("get");
            for (var i = 1; i < cases.Length; i++)
            {
                Writer.Line($"if ({UnionStructWriter.Matches(i)}) return {UnionStructWriter.ReadCase(cases, i)};");
            }
            Writer.Line("return default;");
            Writer.Close();
            Writer.Close();
            Writer.Line();
            Writer.Open($"public bool TryGetError(out {errorType} error)");
            Writer.Line("error = Error;");
            Writer.Line("return _tag > 1;");
            Writer.Close();
            Writer.Line();
        }
        WriteToResult(model);
        Writer.Line();
        WriteResultFactory(model);
        Writer.Line();
    }

    private void WriteToResult(StepFileInfo model)
    {
        var cases = model.ResultCases;
        Writer.Open($"public global::Foam.Result<{model.Value}> ToResult() => _tag switch");
        for (var i = 0; i < cases.Length; i++)
        {
            var value = UnionStructWriter.ReadCase(cases, i);
            // The case of an open contract already holds the failure.
            var outcome =
                cases[i].IsSuccess ? $"global::Foam.Flow.Ok<{model.Value}>({value})"
                : cases[i].Type == StepFileInfo.FailureCase ? value : $"global::Foam.Flow.Error({value})";
            Writer.Line(FormattableString.Invariant($"{i + 1} => {outcome},"));
        }
        Writer.Line(
            "_ => throw new global::System.InvalidOperationException(\"The replacement returned no outcome.\"),");
        Writer.Close(";");
    }

    private void WriteResultFactory(StepFileInfo model)
    {
        var cases = model.ResultCases;
        Writer.Open($"public static Result From(global::Foam.Result<{model.Value}> result)");
        Writer.Line(
            $"if (result.IsOk) return new Result({UnionStructWriter.CaseArguments(cases, 0, "result.Value")});");
        if (cases.Length > 1)
        {
            Writer.Line("var failure = result.Error;");
            for (var i = 0; i < model.Errors.Count; i++)
            {
                var type = cases[i + 1].Type;
                var arguments = UnionStructWriter.CaseArguments(cases, i + 1, $"({type})failure.Value");
                Writer.Line($"if (failure.Type == typeof({type})) return new Result({arguments});");
            }
            foreach (var bound in model.RuntimeTagBounds)
            {
                var index = 0;
                while (model.Errors[index] != bound)
                {
                    index++;
                }
                var arguments = UnionStructWriter.CaseArguments(cases, index + 1, $"({bound})failure.Value");
                Writer.Line(
                    $"if (failure.Type == failure.Value.GetType() && typeof({bound}).IsAssignableFrom(failure.Type)) return new Result({arguments});");
            }
            if (model.HasFailureCase)
            {
                Writer.Line("return new Result(failure);");
                Writer.Close();
                return;
            }
        }
        Writer.Line(
            "throw new global::System.InvalidOperationException("
                + "$\"Unexpected failure '{result.Error.Type}' in "
                + model.DisplayName
                + ".\");");
        Writer.Close();
    }

    private void WritePlan(StepFileInfo model)
    {
        BeginPossiblyHiddenMember(model);
        Writer.Line(
            $"public static global::Foam.Plan<{model.QualifiedType}, {model.Value}> Plan => __FoamPlanHolder.Plan;");
        EndPossiblyHiddenMember(model);
        Writer.Line($"global::Foam.IPlan<{model.Value}> global::Foam.IStep<{model.Value}>.Plan => Plan;");
    }

    private void WriteLeafPlanHolder(StepFileInfo model)
    {
        var types = $"{model.QualifiedType}, {model.Value}";
        BeginType("private static class __FoamPlanHolder");
        Writer.Line($"internal static readonly global::Foam.Plan<{types}> Plan = new(");
        Writer.IncreaseIndent();
        Writer.Line($"global::Foam.PlanNode.LeafAsync<{types}>(");
        Writer.IncreaseIndent();
        var invoke = $"{Hidden} static (ref {model.QualifiedType} owner, global::Foam.StepContext context) =>";
        if (model.IsSynchronousLeaf)
        {
            Writer.Line($"{invoke} {model.InvokeRunAsync("owner")},");
        }
        else
        {
            Writer.Line(invoke);
            Writer.OpenBlock();
            // A walk admits its child without the runtime's check, and a leaf still refuses to start on a canceled token.
            Writer.Line("context.CancellationToken.ThrowIfCancellationRequested();");
            Writer.Line("return __FoamExecute(ref owner, context);");
            Writer.Close(",");
        }
        Writer.StartLine();
        Writer.Write("contract: ");
        var dependencies = model.LeafDependencies!;
        new CallContractWriter(Writer).Write(
            dependencies,
            dependencies.Services.Count == 0 ? null : "__FoamServiceContract.Types",
            stepType: null);
        Writer.Write(", declaredErrors: [");
        WriteTypes(model.Errors);
        var location = model.LeafLocation is { } source ? CallContractWriter.PrintLocation(source) : "null";
        // An entry that hands out Execute's task runs this plan, so a walk goes to the plan without that detour.
        var mark =
            model.HasAsyncResultExecute ? ""
            : model.IsSynchronousLeaf ? " { IsRunByStepEntry = true, HasSynchronousEntry = true }"
            : " { IsRunByStepEntry = true }";
        var synchronous = model.IsSynchronousLeaf ? ", isSynchronous: true" : "";
        Writer.Write($"], location: {location}{synchronous})){mark};");
        Writer.EndLine();
        Writer.DecreaseIndent();
        Writer.DecreaseIndent();
        EndType();
    }

    private void WriteLeafExecute(StepFileInfo model)
    {
        Writer.Line(Hidden);
        Writer.Line(
            $"private static global::System.Threading.Tasks.ValueTask<global::Foam.Result<{model.Value}>> __FoamExecute("
                + $"ref {model.QualifiedType} owner, global::Foam.StepContext context) => {model.LeafOperation};");
        if (model.AwaitedLeafType is { } task)
        {
            WriteLeafAdapter(model, task);
        }
    }

    private void WriteLeafAdapter(StepFileInfo model, string task)
    {
        Writer.Line(Hidden);
        Writer.Open(
            $"private static async global::System.Threading.Tasks.ValueTask<global::Foam.Result<{model.Value}>> WrapLeaf({task} pending)");
        RunMethodWriter.WriteAwaitedLeafResult(Writer, model, "pending");
        Writer.Close();
    }

    private void WriteTypes(IEnumerable<string> types)
        => Writer.WriteSeparated(types.Select(static type => $"typeof({type})"));
}
