using System.Collections.Immutable;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Selects the members and signatures for a step before the file builder prints them.
/// </summary>
internal sealed class StepFileInfo
{
    public const string FailureCase = "global::Foam.Failure";

    // A step named RunAsync cannot declare a member of that name, so it implements the interface explicitly.
    private readonly string? _explicitEntry;

    public StepFileInfo(RecordGenerationInfo record)
    {
        var shape = record.Shape;
        var contract = record.Contract;
        var flags = shape.Flags;
        Value = contract.Value;
        Type = CSharpIdentifier.Escape(contract.Name) + shape.TypeParameters;
        TypeParameterConstraints = shape.TypeParameterConstraints;
        QualifiedType = CSharpIdentifier.GetQualifiedName(contract.Namespace, contract.Name) + shape.TypeParameters;
        DisplayName = contract.DisplayName;
        Visibility = shape.Visibility;
        Group = shape.Group;
        OmitFactory = shape.OmitFactory;
        Errors = contract.Errors;
        RuntimeTagBounds = new(
            contract.ErrorTypes.Where(static error => error.IsRuntimeTagBound).Select(static error => error.Name));
        HandledChildErrors = new(contract.HandledChildErrors.Select(static error => error.Name));
        RecoversChild = contract.RecoversChild;
        var step = $"global::Foam.IStep<{Value}>";
        var typed = $"global::Foam.IStep<{Value}, {(Errors.Count == 0 ? "global::Foam.Never" : Type + ".Error")}>";
        IsSynchronousLeaf = shape.Kind == ExecutionMethodKind.Sync;
        HasOpenErrorContract = contract.HasOpenErrorContract;
        HasFailureCase = contract.HasFailureCase;
        IsInvalid = contract.IsInvalid;
        // An invalid signature's empty error set does not mean the step cannot fail.
        var hasRejectedErrorSignature =
            IsInvalid
            && record.BindingErrors.Any(static issue =>
                issue.DescriptorId == Foam.Analyzers.Errors.TypeCannotBeNamed.Id
            );
        var hasTypedErrors =
            !hasRejectedErrorSignature
            && !contract.HasChild
            && !HasOpenErrorContract
            && (shape.Message is null || contract.CanProjectMessageResponse);
        var hasValidResultContract = !IsInvalid && (shape.Message is null || contract.CanProjectMessageResponse);
        // A typed step keeps its Error type bound even when an earlier diagnostic rejects the rest of the contract.
        if (hasValidResultContract || hasTypedErrors && Errors.Count != 0)
        {
            ErrorCases = CreateErrorCases(contract);
            if (HasFailureCase && !Errors.Contains(FailureCase))
            {
                var canHoldFailure = contract.ErrorTypes.Any(error =>
                    error.CanContainBoxedFailure && IsReferenceError(contract, error.Name)
                );
                ErrorCases = ErrorCases.Add(new(FailureCase, IsReference: false, OverlapsOtherStorage: canHoldFailure));
            }
        }

        var canFail = !ErrorCases.IsDefaultOrEmpty;
        var isTypeParameter = contract.ResultType is { IsTypeParameter: true };
        var runtimeValue = contract.ResultType?.RuntimeName ?? shape.RuntimeValue;
        // A generic wrapper without an error of its own still fails with the errors of its child.
        var useUntypedResult = isTypeParameter
            ? canFail || contract.HasChild
            : canFail && ErrorCases.Any(item => item.Type == runtimeValue);
        var hasTypedResult = hasValidResultContract && !useUntypedResult;
        // Keep the response type bound when an earlier diagnostic rejects message dispatch.
        if (hasTypedResult || shape.Message is { HasResult: true } && !useUntypedResult)
        {
            var isReference = contract.ResultType?.IsReferenceType ?? Value is "dynamic" or "dynamic?";
            var isNullable = isTypeParameter || Value.EndsWith("?", StringComparison.Ordinal) || Value is "dynamic";
            var valueCase = new UnionStructWriter.Case(
                Value,
                isReference,
                IsSuccess: true,
                CanBeNull: isReference || isNullable,
                IsNullable: isNullable);
            ResultCases = [valueCase, .. (canFail ? ErrorCases : [])];
        }
        var resultInterface = hasTypedResult ? $", global::Foam.ITypedStep<{Value}, {Type}.Result>" : "";
        PartialDeclaration = $"partial {shape.Declaration} {Type}";
        Declaration = $"{PartialDeclaration} : {(hasTypedErrors ? typed : step)}{resultInterface}";
        var result = $"global::Foam.Result<{Value}>";
        ResultConversion =
            hasValidResultContract && !flags.HasFlag(RecordFlags.HasResultConversion)
                ? $"public static implicit operator {result}({Type} step) => global::Foam.Flow.Ok(({step})step);"
                : null;
        _explicitEntry = contract.Name == "RunAsync" && contract.PrivateOwnerArity is null ? step : null;
        var method = _explicitEntry is null ? "RunAsync" : $"{step}.RunAsync";
        var prefix =
            _explicitEntry is not null ? ""
            : flags.HasFlag(RecordFlags.HidesRunAsync) ? "public new " : "public ";
        RunAsyncSignature = $"{prefix}global::System.Threading.Tasks.ValueTask<{result}> {method}";
        AsyncRunSignature = RunAsyncSignature.Insert(prefix.Length, "async ");
        ResultVisibility =
            contract.CanProjectMessageResponse || hasTypedResult && Visibility == "public" ? "public" : "internal";
        Handler =
            shape.Message is { IsVisibleToAssembly: true } message
            && contract.CanProjectMessageResponse
            && (!message.HasResult || !useUntypedResult)
                ? MochaHandlerInfo.Create(message, record, Type)
                : null;
        MayHidePlan = flags.HasFlag(RecordFlags.MayHaveGeneratedBasePlan);
        if (shape.Kind != ExecutionMethodKind.Composition)
        {
            HasLeaf = true;
            var location = shape.PlanLocation is { } source
                ? SymbolDisplay.FormatLiteral(
                    FormattableString.Invariant($"{source.Path}({source.Line},{source.Column})"),
                    quote: true)
                : "null";
            var arguments = string.Join(
                ", ",
                shape.ExecutionParameters.Select(parameter =>
                    parameter.Kind switch
                    {
                        ParameterSource.Context => "context",
                        ParameterSource.Cancellation => "context.CancellationToken",
                        ParameterSource.Scoped => $"context.GetScoped<{parameter.Type}, {QualifiedType}>({location})",
                        ParameterSource.OptionalScope => $"context.FindScoped<{parameter.Type}>()",
                        _ => $"context.Get<{parameter.Type}, {QualifiedType}>({location})"
                    }
                ));
            LeafCall = $"Execute({arguments})";
            LeafOperation = WriteLeafOperation(shape.Kind, contract.Return, "owner." + LeafCall);
            if (!IsSynchronousLeaf && contract.Return is ExecutionReturn.Value or ExecutionReturn.Nothing)
            {
                var task = shape.Kind == ExecutionMethodKind.Task ? "Task" : "ValueTask";
                AwaitedLeafType =
                    "global::System.Threading.Tasks."
                    + task
                    + (contract.Return == ExecutionReturn.Value ? $"<{Value}>" : "");
            }
            Returns = contract.Return;
            LeafDependencies = PlanDependencyInfo.From(contract, contract.HasChild);
            LeafLocation = shape.PlanLocation;
        }
        Ensures = contract.Ensures;
        RequiresResult = contract.RequiresResult;
        OpenEnsures = contract.OpenEnsures;
        Resources = contract.Resources;
        Supplies = contract.Supplies;
        PreservesChildValue = contract.PreservesChildValue ? "true" : "false";
        ReturnsChildValue = contract.ReturnsSuccessfulChildValue && !contract.PreservesChildValue;
        HasDetailedContract =
            Ensures.Count != 0
            || OpenEnsures.Count != 0
            || Resources.Count != 0
            || Supplies.Count != 0
            || contract.PreservesChildValue;
        HasReplace = !flags.HasFlag(RecordFlags.HasReplaceMember);
        HasAsyncResultExecute = flags.HasFlag(RecordFlags.AsyncResultExecute);
        CanReplace = flags.HasFlag(RecordFlags.CanReplace);
        HasChild = contract.HasChild;
        if (Group is null || OmitFactory)
        {
            return;
        }

        var owner = CSharpIdentifier.GetQualifiedName(contract.Namespace, contract.Name);
        var privateConditions =
            contract.PrivateConditions.Count == 0
                ? null
                : contract
                    .PrivateConditions.GroupBy(static condition => condition.Fact, StringComparer.Ordinal)
                    .ToDictionary(
                        static group => group.Key,
                        group =>
                            contract.IsGrouped
                            && group.All(condition => PrivateConditionScopes.Contains(condition.Scope, owner))
                                ? PrivateConditionScopes.Encode(group.Key)
                                : null,
                        StringComparer.Ordinal);
        FactoryParameters = contract
            .Inputs.Select(input => FormatParameter(input, "", privateConditions))
            .ToImmutableArray();
        if (contract.Inputs is { Count: > 0 } && contract.Inputs[0].IsChild)
        {
            // Parameter attributes precede the extension receiver modifier.
            ExtensionParameters = FactoryParameters.SetItem(
                0,
                FormatParameter(contract.Inputs[0], "this ", privateConditions));
        }
        FactoryArguments = contract
            .Inputs.Select(static input =>
            {
                var name = CSharpIdentifier.GetParameterName(input.Name);
                // A dynamic argument would leave constructor selection to runtime.
                return input.Type switch
                {
                    "dynamic" => "(object)" + name,
                    "dynamic?" => "(object?)" + name,
                    _ => name
                };
            })
            .ToImmutableArray();
    }

    public string Value { get; }
    public string Type { get; }
    public string TypeParameterConstraints { get; }
    public string QualifiedType { get; }
    public string DisplayName { get; }
    public string Visibility { get; }
    public StepGroupInfo? Group { get; }
    public bool OmitFactory { get; }
    public string PartialDeclaration { get; }
    public string? ResultConversion { get; }
    public string Declaration { get; }
    public EquatableArray<string> Errors { get; }
    public EquatableArray<string> RuntimeTagBounds { get; }
    public EquatableArray<string> HandledChildErrors { get; }
    public bool RecoversChild { get; }
    public ImmutableArray<UnionStructWriter.Case> ErrorCases { get; }
    public ImmutableArray<UnionStructWriter.Case> ResultCases { get; }
    public string RunAsyncSignature { get; }
    public string AsyncRunSignature { get; }
    public string ResultVisibility { get; }
    public MochaHandlerInfo? Handler { get; }
    public bool MayHidePlan { get; }
    public bool HasLeaf { get; }

    /// <summary>
    /// Gets whether the author wrote the step as a synchronous leaf.
    /// </summary>
    public bool IsSynchronousLeaf { get; }
    public string? LeafCall { get; }

    /// <summary>
    /// Gets the operation that starts an asynchronous leaf.
    /// </summary>
    public string? LeafOperation { get; }

    /// <summary>
    /// Gets the task type consumed by the generated adapter, when one is needed.
    /// </summary>
    public string? AwaitedLeafType { get; }

    /// <summary>
    /// Gets the authored return shape.
    /// </summary>
    public ExecutionReturn Returns { get; }
    public PlanDependencyInfo? LeafDependencies { get; }
    public LocationInfo? LeafLocation { get; }
    public EquatableArray<string> Ensures { get; }
    public EquatableArray<string> RequiresResult { get; }
    public EquatableArray<string> OpenEnsures { get; }
    public EquatableArray<string> Resources { get; }
    public EquatableArray<string> Supplies { get; }
    public bool IsInvalid { get; }

    public string PreservesChildValue { get; }
    public bool ReturnsChildValue { get; }
    public bool HasDetailedContract { get; }
    public bool HasOpenErrorContract { get; }
    public bool HasFailureCase { get; }

    /// <summary>
    /// Gets whether the step gets the generated Replace. It does not when the author uses the name.
    /// </summary>
    public bool HasReplace { get; }

    /// <summary>
    /// Gets whether RunAsync hands out the task of Execute: Execute is an async method that returns its Result and
    /// is compiled without runtime async.
    /// </summary>
    public bool HasAsyncResultExecute { get; }

    public bool CanReplace { get; }
    public bool HasChild { get; }
    public ImmutableArray<string> FactoryParameters { get; }
    public ImmutableArray<string> ExtensionParameters { get; }
    public ImmutableArray<string> FactoryArguments { get; }

    /// <summary>
    /// Writes a call of the generated entry on a receiver of the step's own type.
    /// </summary>
    public string InvokeRunAsync(string receiver)
        => (_explicitEntry is null ? receiver : $"(({_explicitEntry}){receiver})") + ".RunAsync(context)";

    public string FactorySignature(IEnumerable<string> parameters, bool isStaticExtension)
    {
        var type = Type;
        var constraints = TypeParameterConstraints;
        if (isStaticExtension && Type.IndexOf('<') is >= 0 and var open)
        {
            // The lowered static extension method loses the nullable annotations on generic declarations.
            // Use an oblivious declaration without changing the annotations on input and result types.
            type =
                Type.Substring(0, open + 1)
                + WithoutNullableAnnotations(Type.Substring(open + 1, Type.Length - open - 2))
                + ">";
            constraints = constraints.Replace(" : class?", " :" + WithoutNullableAnnotations("class"));
        }

        return $"{Visibility} static {QualifiedType} {type}({string.Join(", ", parameters)}){constraints}";

        static string WithoutNullableAnnotations(string declaration)
            => $"\n#nullable disable annotations\n{declaration}\n#nullable enable annotations\n";
    }

    private static bool IsReferenceError(StepContract contract, string name)
        => contract.ErrorTypes.Any(type =>
            type.Name == name
            // IsClass excludes arrays and interfaces; only value cases have ValueType as a base.
            && (type.IsClass || !type.Bases.Contains("global::System.ValueType"))
        );

    private static string WriteLeafOperation(ExecutionMethodKind kind, ExecutionReturn returns, string operation)
        => (kind, returns) switch
        {
            (_, ExecutionReturn.Value or ExecutionReturn.Nothing) => $"WrapLeaf({operation})",
            (ExecutionMethodKind.Task, _) => $"new({operation})",
            _ => operation
        };

    private static string FormatParameter(
        StepInputInfo input,
        string modifier,
        Dictionary<string, string?>? privateConditions)
    {
        var annotations =
            string.Concat(input.Requires.Where(CanName).Select(static t => $"[global::Foam.RequiresAttribute<{t}>] "))
            + string.Concat(input.OpenRequires.Select(static name => $"[global::Foam.RequiresAttribute(\"{name}\")] "))
            + string.Concat(input.Ensures.Select(FormatGuarantee))
            + string.Concat(input.OpenEnsures.Select(static name => $"[global::Foam.ProvesAttribute(\"{name}\")] "))
            + string.Concat(input.AnswerProofs.Select(proof => FormatAnswerProof(proof, privateConditions)));
        if (input.DecimalDefault is { } value)
        {
            // C# does not copy a decimal default from an extension block to its implementation method.
            var scale = (value.Flags >> 16) & 0xff;
            var sign = value.Flags < 0 ? 128 : 0;
            annotations +=
                "[global::System.Runtime.CompilerServices.DecimalConstantAttribute"
                + FormattableString.Invariant($"({scale}, {sign}, {value.High}u, {value.Middle}u, {value.Low}u)] ");
        }
        var suffix = input.Default is null ? "" : " = " + input.Default;
        return annotations + modifier + input.Type + " " + CSharpIdentifier.GetParameterName(input.Name) + suffix;

        bool CanName(string fact) => privateConditions?.ContainsKey(fact) != true;

        string FormatGuarantee(string fact)
            => privateConditions?.TryGetValue(fact, out var encoded) != true
                ? $"[global::Foam.EnsuresAttribute<{fact}>] "
            : encoded is null ? "" : $"[global::Foam.ProvesAttribute(\"{encoded}\")] ";
    }

    private static string FormatAnswerProof(AnswerProofInfo proof, Dictionary<string, string?>? privateConditions)
    {
        var when = proof.When ? "true" : "false";
        if (proof.IsOpen)
        {
            return $"[global::Foam.ProvesAttribute(\"{proof.Fact}\", When = {when})] ";
        }
        return privateConditions?.TryGetValue(proof.Fact, out var encoded) != true
                ? $"[global::Foam.ProvesAttribute<{proof.Fact}>(When = {when})] "
            : encoded is null ? "" : $"[global::Foam.ProvesAttribute(\"{encoded}\", When = {when})] ";
    }

    private static ImmutableArray<UnionStructWriter.Case> CreateErrorCases(StepContract contract)
    {
        var errors = contract
            .Errors.Select(name =>
                (
                    Name: name,
                    IsReference: IsReferenceError(contract, name),
                    Type: contract.ErrorTypes.FirstOrDefault(type => type.Name == name))
            )
            .ToArray();
        // Reference cases share one field, so an object that is both types can sit in either storage.
        return errors
            .Select(error => new UnionStructWriter.Case(
                error.Name,
                error.IsReference,
                errors.Any(other =>
                    other.IsReference != error.IsReference
                    && (error.Type is null || other.Type is null || error.Type.CanShareInstanceWith(other.Type))
                )))
            .ToImmutableArray();
    }
}
