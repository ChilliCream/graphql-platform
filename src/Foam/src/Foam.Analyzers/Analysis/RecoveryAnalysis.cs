using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.Analysis.PlanAnalysisState;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Checks recovery handlers and joins the reachable success paths.
/// </summary>
internal sealed class RecoveryAnalysis(PlanAnalysisState analysis, PlanAnalysis walker)
{
    private Dictionary<string, FailureSet>? _bindings;

    public FailureSet? GetFailure(string? binding)
        => binding is not null && _bindings?.TryGetValue(binding, out var set) == true ? set : null;

    public bool HasNonExhaustiveErrorSwitch { get; private set; }

    public void ReportNonExhaustiveSwitch(LocationInfo site, FailureSet failures)
    {
        if (failures.ReportsOpenChildErrors
            || failures.MessageErrorSource == MessageErrorSource.InvalidCallee
            || !failures.HasOpenErrors
                && !failures.HasUnknownErrors
                && !failures.HasOpenErrorContract
                && !failures.Errors.Any(static error => error.Type is null))
        {
            return;
        }

        HasNonExhaustiveErrorSwitch = true;
        var source = analysis.AuthoredText(failures.Source) ?? "the source";
        analysis.Diagnostics.Add(
            FoamDiagnosticBuilder
                .Create(Errors.ErrorSwitchWithoutCatchAll, site)
                .What($"The switch in '{failures.Handler}' has no arm for unknown errors.")
                .Found($"'{source}' can fail with errors that Foam does not know.")
                .Guide("Add a last arm: '_ => error'.")
                .Step(analysis.Plan.Owner.Contract.DisplayName)
                .Build());
    }

    public static void OpenMappedContract(FlowResult flow)
    {
        flow.HasUnknownCalleeErrors = true;
        flow.HasOpenErrorContract = true;
        flow.MessageErrorSource |= MessageErrorSource.ObjectArm;
    }

    public FlowResult ReadFailure(string binding, string? mappedSource)
    {
        var flow = FlowResult.Leaf(FailureRead, binding);
        flow.CanSucceed = false;
        if (mappedSource is null || mappedSource == binding)
        {
            IncludeAliasedFailures(flow, binding, replacement: null);
        }
        else if (GetFailure(binding) is { } captured)
        {
            if (captured.HasOpenErrors
                || captured.HasUnknownErrors
                || captured.HasOpenErrorContract)
            {
                OpenMappedContract(flow);
                IncludeAliasedFailures(flow, mappedSource, replacement: null);
            }
            foreach (var (_, type) in captured.Errors)
            {
                if (type is not null)
                {
                    // A capture supplies a payload, not its old declared tag.
                    flow.Errors.Add(type.Name);
                    flow.AddErrorType(type.AsRuntimeTag());
                }
                var canUnwrapFailure = type is null || type.CanContainBoxedFailure;
                if (canUnwrapFailure)
                {
                    OpenMappedContract(flow);
                }
                IncludeAliasedFailures(flow, mappedSource, canUnwrapFailure ? null : type);
            }
        }
        return flow;
    }

    public void IncludeAliasedFailures(FlowResult flow, string? binding, ErrorTypeInfo? replacement)
    {
        if (GetFailure(binding) is not { } set)
        {
            return;
        }

        flow.HasOpenErrors |= set.HasOpenErrors;
        flow.HasUnknownCalleeErrors |= set.HasUnknownErrors;
        flow.HasOpenErrorContract |= set.HasOpenErrorContract;
        flow.MessageErrorSource |= set.MessageErrorSource;
        flow.UnknownErrorCall ??= set.UnknownErrorCall;
        var canExclude = !set.HasOpenErrors && !set.HasUnknownErrors && !set.HasOpenErrorContract;
        foreach (var (name, error) in set.Errors)
        {
            if (canExclude
                && replacement is not null
                && error is not null
                && !error.CanShareInstanceWith(replacement))
            {
                continue;
            }

            flow.Errors.Add(name);
            if (error is not null)
            {
                flow.AddErrorType(error);
            }
        }
    }

    public FlowResult AnalyzeHandler(
        PlanOperationInfo handler,
        FlowState state,
        Region region,
        string binding,
        FailureSet failures)
    {
        var bindings = _bindings ??= new(StringComparer.Ordinal);
        bindings.TryGetValue(binding, out var previous);
        bindings[binding] = failures;
        try
        {
            return walker.Analyze(handler, state, region);
        }
        finally
        {
            if (previous is null)
            {
                bindings.Remove(binding);
            }
            else
            {
                bindings[binding] = previous;
            }
        }
    }

    public FlowResult Analyze(RecoveryOperationInfo operation, FlowState state, Region region)
    {
        var primary = state.Fork();
        primary.PathStart = operation.Children[0].Location;
        var sourceDiagnosticStart = analysis.Diagnostics.Count;
        var source = walker.Analyze(operation.Children[0], primary, region);
        var sourceDiagnosticEnd = analysis.Diagnostics.Count;
        var failures = operation.Binding is not null
            ? new FailureSet(
                source
                    .Errors.Select(name => new FailureCase(
                        name,
                        source.ErrorTypes is { } types && types.TryGetValue(name, out var type) ? type : null))
                    .ToArray(),
                source.HasOpenErrors,
                source.HasUnknownCalleeErrors,
                source.HasOpenErrorContract,
                source.HasOpenChildErrors && !operation.IsWrapperDiagnosticSuppressed,
                source.MessageErrorSource,
                source.UnknownErrorCall,
                operation.Handler.Name,
                operation.Children[0].Location)
            : null;
        var messageSource = source.MessageErrorSource;
        var isMessage = analysis.Plan.Owner.Shape.Message is not null;
        var recovery = RemoveHandledErrors(operation, source, isMessage);
        if (recovery.OpenErrorsDiagnostic is { } openErrors)
        {
            analysis.Diagnostics.Add(openErrors);
        }
        if (recovery.HandlerDiagnostic is { } handlerDiagnostic)
        {
            analysis.Diagnostics.Add(handlerDiagnostic);
        }
        var secondary = state.Fork();
        secondary.PathStart = operation.Children[1].Location;

        if (recovery.CanRecover)
        {
            var handler = failures is null
                ? walker.Analyze(operation.Children[1], secondary, region)
                : AnalyzeHandler(operation.Children[1], secondary, region, operation.Binding!, failures);
            var combined = PlanAnalysis.Join(
                operation.Kind,
                name: null,
                state,
                [(primary, source), (secondary, handler)]);
            if (combined.HasOpenErrors)
            {
                // A handwritten step does not have a generated error contract to propagate.
                combined.HasOpenErrorContract = true;
                combined.HasUnknownCalleeErrors = true;
            }
            if (failures is { HasOpenErrors: false, HasUnknownErrors: false, HasOpenErrorContract: false }
                && (!isMessage || messageSource == MessageErrorSource.None)
                && failures.Errors.Length != 0
                && failures.Errors.All(error =>
                    error.Type is { } type
                    && (type.AccessScopes.Count == 0 || CallAnalysis.CanAccessError(analysis.Plan.Owner, type))
                ))
            {
                combined.Node = combined.Node with
                {
                    SourceErrors = new(
                        failures
                            .Errors.Select(static error => error.Type!.Name)
                            .Distinct(StringComparer.Ordinal)
                            .OrderBy(static name => name, StringComparer.Ordinal))
                };
            }
            return combined;
        }

        if (recovery.HandlerDiagnostic is null
            && CanReportErrorsOf(operation.Children[0], sourceDiagnosticStart, sourceDiagnosticEnd))
        {
            analysis.Diagnostics.Add(HandlerOnStepWithoutErrors(operation));
        }

        var messageOnlyRecovery = messageSource != MessageErrorSource.None;
        var unreachable = AnalyzeUnreachableRecovery(
            operation.Children[1],
            secondary,
            region,
            operation.Binding,
            messageOnlyRecovery ? failures : null);
        // Keep the non-message contract intact. If its normally unreachable handler can fail,
        // it still cannot supply a closed error contract to a message that calls it.
        if (messageOnlyRecovery
            && (
                unreachable.Errors.Count != 0
                || unreachable.HasOpenErrors
                || unreachable.HasOpenErrorContract
                || unreachable.HasUnknownCalleeErrors
                || unreachable.MessageErrorSource != MessageErrorSource.None))
        {
            source.MessageErrorSource = MessageErrorSource.UnknownCall;
        }
        if (source.CanSucceed)
        {
            state.Adopt(primary);
        }
        source.Node = FlowOperationInfo.Create(operation.Kind, null, new([source.Node, unreachable.Node]));
        return source;
    }

    private static bool HasUnknownFailures(FlowResult flow, bool isMessage)
        => flow.HasOpenErrors
        || flow.HasUnknownCalleeErrors
        || flow.HasOpenErrorContract
        || isMessage && flow.MessageErrorSource != MessageErrorSource.None;

    private static bool CanFail(FlowResult flow, bool isMessage)
        => HasUnknownFailures(flow, isMessage) || flow.Errors.Count != 0;

    // A warning about the errors of steps must not follow from an unreachable handler or another finding.
    private bool CanReportErrorsOf(PlanOperationInfo steps, int diagnosticStart, int diagnosticEnd)
        => !analysis.IsUnreachableRecovery
        && !HasErrorDiagnostic(diagnosticStart, diagnosticEnd)
        && !DependsOnUnreliableErrors(steps);

    private bool HasErrorDiagnostic(int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (Errors.GetDescriptor(analysis.Diagnostics[i].DescriptorId).DefaultSeverity == DiagnosticSeverity.Error)
            {
                return true;
            }
        }
        return false;
    }

    private bool DependsOnUnreliableErrors(PlanOperationInfo operation)
    {
        if (operation is CallOperationInfo call
            && analysis.Plan.GetBinding(call).Contract is { } contract)
        {
            if (contract.HasUnreliableErrors)
            {
                return true;
            }
            for (var i = 0; i < call.Arguments.Count; i++)
            {
                var argument = call.Arguments[i];
                if (contract.FindInput(argument, i) is { IsChild: true }
                    && argument.Computation is { } child
                    && DependsOnUnreliableErrors(child))
                {
                    return true;
                }
            }
        }
        foreach (var child in operation.Children)
        {
            if (DependsOnUnreliableErrors(child))
            {
                return true;
            }
        }
        return false;
    }

    private DiagnosticInfo HandlerOnStepWithoutErrors(RecoveryOperationInfo operation)
    {
        var handler = operation.Handler.Name;
        var source = analysis.AuthoredText(operation.Children[0].Location) ?? "the source";
        return FoamDiagnosticBuilder
            .Create(Errors.HandlerOnStepWithoutErrors, operation.Location)
            .What($"'{handler}' handles the errors of a step that has none.")
            .Found($"'{source}' cannot fail.")
            .Guide($"Remove the '{handler}' call.")
            .Step(analysis.Plan.Owner.Contract.DisplayName)
            .Build();
    }

    public void ReportValidateWithoutErrors(ValidateOperationInfo operation, FlowResult group, int diagnosticStart)
    {
        // Kept for parity with the condition FOAM309 shares.
        var isMessage = analysis.Plan.Owner.Shape.Message is not null;
        if (!CanFail(group, isMessage) && CanReportErrorsOf(operation, diagnosticStart, analysis.Diagnostics.Count))
        {
            analysis.Diagnostics.Add(ValidateWithoutErrors(operation));
        }
    }

    // Retry passes on the failures of its child, so the flow after the call holds them.
    public void ReportRetryThatNeverRetries(CallOperationInfo operation, FlowResult retry, int diagnosticStart)
    {
        var isMessage = analysis.Plan.Owner.Shape.Message is not null;
        if (operation is { Extension.RetriedError: { } error, Arguments.Count: 2 }
            && !HasUnknownFailures(retry, isMessage)
            && !retry.Errors.Any(name => CanRetry(retry, name, error))
            && CanReportErrorsOf(operation, diagnosticStart, analysis.Diagnostics.Count))
        {
            analysis.Diagnostics.Add(RetryThatNeverRetries(operation, retry, error));
        }
    }

    // Retry compares the tag of a failure exactly. A tag that is only bounded is the runtime type of the
    // value: the listed type or a type below it, never a base of the listed type.
    private static bool CanRetry(FlowResult retry, string name, ErrorTypeInfo error)
        => name == error.Name
        || retry.ErrorTypes is not { } types
        || !types.TryGetValue(name, out var listed)
        || listed.IsRuntimeTagBound && !error.IsBaseOf(listed) && listed.CanShareInstanceWith(error);

    private DiagnosticInfo RetryThatNeverRetries(CallOperationInfo operation, FlowResult retry, ErrorTypeInfo error)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        var source = analysis.AuthoredText(operation.Arguments[0].Location) ?? "the source";
        var names = retry.Errors.OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        var derived = names
            .Where(name => retry.ErrorTypes?.TryGetValue(name, out var listed) == true && error.IsBaseOf(listed))
            .ToArray();
        var found = names.Length == 0 ? $"'{source}' cannot fail." : $"'{source}' can fail only with {List(names)}.";
        string guide;
        if (names.Length == 0)
        {
            guide = "Remove the 'Retry' call.";
        }
        else if (derived.Length == 0)
        {
            guide =
                $"Retry an error from that list, or move the 'Retry' to the step that fails with {Quote(error.Name)}.";
        }
        else
        {
            found += $" 'Retry' matches the error type exactly, so {Quote(error.Name)} does not match {List(derived)}.";
            guide =
                derived.Any(name => retry.ErrorTypes![name].IsRuntimeTagBound)
                    ? "Retry the type that the failure has at run time."
                : derived.Length == 1 ? $"Retry {List(derived)} instead." : $"Retry one of {List(derived)} instead.";
        }
        return FoamDiagnosticBuilder
            .Create(Errors.RetryNeverRetries, operation.Arguments[1].Location)
            .What($"'Retry' in '{step}' never retries {Quote(error.Name)}.")
            .Found(found)
            .Guide(guide)
            .Step(step)
            .Build();

        static string List(string[] names) => string.Join(", ", names.Select(static name => Quote(name)));

        static string Quote(string name) => $"'{name.Replace("global::", "")}'";
    }

    private DiagnosticInfo ValidateWithoutErrors(ValidateOperationInfo operation)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        return FoamDiagnosticBuilder
            .Create(Errors.ValidateWithoutErrors, operation.Location)
            .What($"'Validate' in '{step}' collects the errors of steps that have none.")
            .Found($"None of the {operation.Children.Count} steps can fail.")
            .Guide("Run the steps with 'from' clauses, or use 'WhenAll' to run them at the same time.")
            .Step(step)
            .Build();
    }

    // The errors of the branches of a Validate group leave it only inside the group's own error.
    public static void CollectErrors(FlowResult group, ErrorTypeInfo error, bool runsChild)
    {
        // The group reports FOAM507 for the child's errors itself.
        group.HasOpenChildErrors = false;
        if (!CanFail(group, isMessage: false))
        {
            return;
        }

        // A wrapper passes its child's failures on, so the group that runs the child stays open.
        var staysOpen = runsChild && group.HasOpenErrors;
        ClearErrors(group);
        group.Errors.Add(error.Name);
        group.AddErrorType(error);
        group.HasOpenErrors = staysOpen;
    }

    public DiagnosticInfo CollectedChildErrors(ValidateOperationInfo operation)
    {
        var contract = analysis.Plan.Owner.Contract;
        var child = contract.Inputs.First(static input => input.IsChild).Name;
        return OpenChildErrors(
            operation.Location,
            child,
            $"'Validate' in '{contract.Name}' collects errors from child '{child}'.");
    }

    private static void ClearErrors(FlowResult flow)
    {
        flow.Errors.Clear();
        flow.HasUnknownCalleeErrors = false;
        flow.HasOpenErrors = false;
        flow.HasOpenErrorContract = false;
        flow.MessageErrorSource = MessageErrorSource.None;
        flow.UnknownErrorCall = null;
    }

    private HandlerResult RemoveHandledErrors(RecoveryOperationInfo operation, FlowResult source, bool isMessage)
    {
        var openErrors = source.HasOpenChildErrors ? OpenErrors(operation) : null;
        var canRecover = CanFail(source, isMessage);
        var diagnostic = operation.Binding is null && canRecover ? UntypedFallback(operation, source) : null;
        // The handler gets the original set via its failure binding. Only the
        // handler can let those errors escape now.
        ClearErrors(source);
        return new(canRecover, openErrors, diagnostic);
    }

    private DiagnosticInfo OpenErrors(RecoveryOperationInfo operation)
    {
        var contract = analysis.Plan.Owner.Contract;
        if (contract.Inputs.FirstOrDefault(static input => input.IsChild) is { } child)
        {
            return OpenChildErrors(
                operation.Location,
                child.Name,
                $"Recovery '{operation.Handler.Name}' in '{contract.Name}' handles errors from child '{child.Name}'.");
        }

        var expression = analysis.AuthoredText(operation.Children[0].Location) ?? "the source";
        return FoamDiagnosticBuilder
            .Create(Errors.RecoveryInsideWrapper, operation.Location.ToLocation())
            .Step(contract.DisplayName)
            .What($"Recovery '{operation.Handler.Name}' in '{contract.Name}' handles errors from '{expression}'.")
            .Found("The source's error set is open here.")
            .Guide($"Handle the error where the errors from '{expression}' are known.")
            .Build();
    }

    private DiagnosticInfo OpenChildErrors(LocationInfo location, string child, string what)
    {
        var contract = analysis.Plan.Owner.Contract;
        return FoamDiagnosticBuilder
            .Create(Errors.RecoveryInsideWrapper, location.ToLocation())
            .Step(contract.DisplayName)
            .What(what)
            .Found("The child's error set is open inside the wrapper.")
            .Guide($"Handle the error after calling '{contract.Name}', where the child's errors are known.")
            .Input(child)
            .Build();
    }

    private DiagnosticInfo UntypedFallback(RecoveryOperationInfo operation, FlowResult source)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        var errors = source.Errors.OrderBy(static error => error, StringComparer.Ordinal).ToArray();
        var found =
            source.HasOpenErrors || errors.Length == 0
                ? "unknown"
                : string.Join(", ", errors.Select(static error => error.Replace("global::", "")));
        var diagnostic = FoamDiagnosticBuilder
            .Create(Errors.FallbackHandlesEveryError, operation.Location.ToLocation())
            .Step(step);
        if (!source.HasOpenErrors
            && operation.SourceCode is { } primary
            && operation.FallbackCode is { } fallback)
        {
            diagnostic.FixChoicesWithMessage(
                errors.Select(error => new FixSuggestion.RetypeHandler(
                    primary,
                    error,
                    operation.ErrorParameter,
                    fallback)),
                CompositionStyle.Fluent,
                "Select one intended error with a switch arm: {0}.");
        }
        var info = diagnostic.BuildWithOptionalFixArgument(operation.FallbackExpression, step, operation.Source, found);
        return info with { Location = operation.Location };
    }

    private FlowResult AnalyzeUnreachableRecovery(
        PlanOperationInfo operation,
        FlowState state,
        Region region,
        string? binding,
        FailureSet? failures)
    {
        var resources = analysis.Resources;
        var supplied = analysis.Supplied;
        var isUnreachableRecovery = analysis.IsUnreachableRecovery;
        analysis.Resources = new(StringComparer.Ordinal);
        analysis.Supplied = null;
        analysis.IsUnreachableRecovery = true;
        try
        {
            return failures is null
                ? walker.Analyze(operation, state, region)
                : AnalyzeHandler(operation, state, region, binding!, failures);
        }
        finally
        {
            analysis.Resources = resources;
            analysis.Supplied = supplied;
            analysis.IsUnreachableRecovery = isUnreachableRecovery;
        }
    }

    internal sealed record FailureSet(
        FailureCase[] Errors,
        bool HasOpenErrors,
        bool HasUnknownErrors,
        bool HasOpenErrorContract,
        bool ReportsOpenChildErrors,
        MessageErrorSource MessageErrorSource,
        string? UnknownErrorCall,
        string Handler,
        LocationInfo Source);

    internal readonly record struct FailureCase(string Name, ErrorTypeInfo? Type);

    private readonly record struct HandlerResult(
        bool CanRecover,
        DiagnosticInfo? OpenErrorsDiagnostic,
        DiagnosticInfo? HandlerDiagnostic);
}
