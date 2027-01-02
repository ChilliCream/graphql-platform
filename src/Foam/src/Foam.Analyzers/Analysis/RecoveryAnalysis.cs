using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;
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
        var source = analysis.AuthoredText(failures.Source) ?? RecoveryAnalysis_Source;
        analysis.Diagnostics.Add(
            FoamDiagnosticBuilder
                .Create(Errors.ErrorSwitchWithoutCatchAll, site)
                .What(string.Format(RecoveryAnalysis_ReportNonExhaustiveSwitch_What, failures.Handler))
                .Found(string.Format(RecoveryAnalysis_ReportNonExhaustiveSwitch_Found, source))
                .Guide(RecoveryAnalysis_ReportNonExhaustiveSwitch_Guide)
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
                && error?.CanShareInstanceWith(replacement) == false)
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

    public FlowResult AnalyzePrivateBody(PlanOperationInfo body, FlowState state, Region region)
    {
        var previous = _bindings;
        _bindings = null;
        try
        {
            return walker.Analyze(body, state, region);
        }
        finally
        {
            _bindings = previous;
        }
    }

    public FlowResult AnalyzeHandler(
        PlanOperationInfo handler,
        FlowState state,
        Region region,
        string binding,
        FailureSet failures)
    {
        var bindings = _bindings ??= [with(StringComparer.Ordinal)];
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
                source.HasOpenChildErrors,
                source.MessageErrorSource,
                source.UnknownErrorCall,
                operation.Handler.Name,
                operation.Children[0].Location)
            : null;
        var messageSource = source.MessageErrorSource;
        var isMessage = analysis.ContainingStep.Shape.Message is not null;
        var handlesChild = source is { HasOpenChildErrors: true, HasOpenErrors: true };
        var handled = handlesChild ? ReadHandledChildErrors(operation) : null;
        var failsOnlyAfterChild = handled is not null && !CanFailWith(source, handled);
        var handlesListedErrors = handled is not null || !source.HasOpenErrors;
        var recovery = RemoveHandledErrors(operation, source, isMessage, handlesChild, handled is not null);
        if (recovery.OpenErrorsDiagnostic is { } openErrors)
        {
            analysis.Diagnostics.Add(openErrors);
        }
        if (recovery.HandlerDiagnostic is { } handlerDiagnostic)
        {
            analysis.Diagnostics.Add(handlerDiagnostic);
        }
        // A handler inherits the checks due at entry, not the effects of the failed computation.
        var secondary = state.Fork();
        secondary.PathStart = operation.Children[1].Location;
        if (failsOnlyAfterChild)
        {
            secondary.ContinueAfterChild(primary);
        }

        if (recovery.CanRecover)
        {
            var handler = failures is null
                ? walker.Analyze(operation.Children[1], secondary, region)
                : AnalyzeHandler(operation.Children[1], secondary, region, operation.Binding!, failures);
            if (primary.ChildCalls != state.ChildCalls
                && secondary.ChildCalls == ChildCallCount.Once
                && !failsOnlyAfterChild)
            {
                // The child can already have run when the handler runs it.
                secondary.InvalidateChildCalls();
            }
            // Ask whether the child ran, not whether its errors are open: a Validate group closes them. This holds for
            // every recovery, also one that FOAM507 rejects, so that its callers do not count a denied check as passed.
            analysis.RecoversChild |= handler.CanSucceed && primary.ChildCalls != state.ChildCalls;
            analysis.RecoversMoreThanChild |=
                handlesListedErrors && handler.CanSucceed && MissesChild(secondary, primary);
            var combined = PlanAnalysis.Join(
                operation.Kind,
                name: null,
                state,
                [(primary, source), (secondary, handler)]);
            if (handled is not null)
            {
                combined.AddHandledChildErrors(handled);
            }
            else if (combined.HasOpenErrors)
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
        if (operation is ResultCallOperationInfo { HasRejectedOutcome: true })
        {
            return true;
        }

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
        var source = analysis.AuthoredText(operation.Children[0].Location) ?? RecoveryAnalysis_Source;
        return FoamDiagnosticBuilder
            .Create(Errors.HandlerOnStepWithoutErrors, operation.Location)
            .What(string.Format(RecoveryAnalysis_HandlerOnStepWithoutErrors_What, handler))
            .Found(string.Format(RecoveryAnalysis_HandlerOnStepWithoutErrors_Found, source))
            .Guide(string.Format(RecoveryAnalysis_HandlerOnStepWithoutErrors_Guide, handler))
            .Step(analysis.Plan.Owner.Contract.DisplayName)
            .Build();
    }

    public void ReportValidateWithoutErrors(ValidateOperationInfo operation, FlowResult group, int diagnosticStart)
    {
        // Kept for parity with the condition FOAM309 shares.
        var isMessage = analysis.ContainingStep.Shape.Message is not null;
        if (!CanFail(group, isMessage) && CanReportErrorsOf(operation, diagnosticStart, analysis.Diagnostics.Count))
        {
            analysis.Diagnostics.Add(ValidateWithoutErrors(operation));
        }
    }

    // Retry passes on the failures of its child, so the flow after the call holds them.
    public void ReportRetryThatNeverRetries(CallOperationInfo operation, FlowResult retry, int diagnosticStart)
    {
        var isMessage = analysis.ContainingStep.Shape.Message is not null;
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
        => retry.ErrorTypes is not { } types
        || !types.TryGetValue(name, out var listed)
        || listed.HasSameType(error)
        || listed.IsRuntimeTagBound && !error.IsBaseOf(listed) && listed.CanShareInstanceWith(error);

    private DiagnosticInfo RetryThatNeverRetries(CallOperationInfo operation, FlowResult retry, ErrorTypeInfo error)
    {
        var step = analysis.Plan.Owner.Contract.DisplayName;
        var source = analysis.AuthoredText(operation.Arguments[0].Location) ?? RecoveryAnalysis_Source;
        var names = retry.Errors.OrderBy(static name => name, StringComparer.Ordinal).ToArray();
        var derived = names
            .Where(name => retry.ErrorTypes?.TryGetValue(name, out var listed) == true && error.IsBaseOf(listed))
            .ToArray();
        string found;
        string guide;
        if (names.Length == 0)
        {
            found = string.Format(RecoveryAnalysis_RetryThatNeverRetries_FoundInfallible, source);
            guide = RecoveryAnalysis_RetryThatNeverRetries_GuideRemove;
        }
        else if (derived.Length == 0)
        {
            found = string.Format(RecoveryAnalysis_RetryThatNeverRetries_FoundDeclaredErrors, source, List(names));
            guide = string.Format(RecoveryAnalysis_RetryThatNeverRetries_GuideMove, Quote(error.Name));
        }
        else
        {
            found = string.Format(
                RecoveryAnalysis_RetryThatNeverRetries_FoundExactMatch,
                source,
                List(names),
                Quote(error.Name),
                List(derived));
            guide =
                derived.Any(name => retry.ErrorTypes![name].IsRuntimeTagBound)
                    ? RecoveryAnalysis_RetryThatNeverRetries_GuideRuntimeType
                : derived.Length == 1
                    ? string.Format(RecoveryAnalysis_RetryThatNeverRetries_GuideDerivedType, List(derived))
                : string.Format(RecoveryAnalysis_RetryThatNeverRetries_GuideDerivedTypes, List(derived));
        }
        return FoamDiagnosticBuilder
            .Create(Errors.RetryNeverRetries, operation.Arguments[1].Location)
            .What(string.Format(RecoveryAnalysis_RetryThatNeverRetries_What, step, Quote(error.Name)))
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
            .What(string.Format(RecoveryAnalysis_ValidateWithoutErrors_What, step))
            .Found(string.Format(RecoveryAnalysis_ValidateWithoutErrors_Found, operation.Children.Count))
            .Guide(RecoveryAnalysis_ValidateWithoutErrors_Guide)
            .Step(step)
            .Build();
    }

    // The errors of the branches of a Validate group leave it only inside the group's own error.
    public static void CollectErrors(FlowResult group, ErrorTypeInfo error, bool runsChild)
    {
        // The group reports FOAM507 itself for errors of the child that are still open.
        group.HasOpenChildErrors &= !group.HasOpenErrors;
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
            string.Format(RecoveryAnalysis_CollectedChildErrors_What, contract.Name, child),
            string.Format(RecoveryAnalysis_CollectedChildErrors_Guide, contract.Name));
    }

    private static void ClearErrors(FlowResult flow)
    {
        flow.Errors.Clear();
        flow.ErrorTypes?.Clear();
        flow.HasUnknownCalleeErrors = false;
        flow.HasOpenErrors = false;
        flow.HasOpenErrorContract = false;
        flow.MessageErrorSource = MessageErrorSource.None;
        flow.UnknownErrorCall = null;
    }

    // The types that a wrapper handles on its child. A handler that never passes the error on handles all of them. In
    // any other handler every arm names error types without a condition and keeps their errors, and the last arm passes
    // on all others. The rest depends on errors that only the caller knows.
    private static ErrorTypeInfo[]? ReadHandledChildErrors(RecoveryOperationInfo operation)
    {
        if (operation.Binding is not { } binding
            || !PassesOnFailure(operation.Children[1], binding))
        {
            return [ErrorTypeInfo.Object];
        }

        if (operation.Children[1] is not ChoiceOperationInfo { ErrorPatterns: { Count: > 1 } patterns } arms
            || arms.FailureBinding != binding)
        {
            return null;
        }

        var last = patterns.Count - 1;
        if (patterns[last] is not { CoversAll: true, HasGuard: false }
            || arms.Children[last] is not FailureReadOperationInfo passedOn
            || passedOn.Binding != binding)
        {
            return null;
        }

        var types = new List<ErrorTypeInfo>();
        for (var i = 0; i < last; i++)
        {
            if (patterns[i]
                    is not
                    {
                        CoversAll: false,
                        HasGuard: false,
                        HasUnclassifiedAlternative: false,
                        PartialTypes.Count: 0
                    }
                || patterns[i].Types.Any(static type => type.AccessScopes.Count != 0)
                || PassesOnFailure(arms.Children[i], binding))
            {
                return null;
            }
            types.AddRange(patterns[i].Types);
        }
        return types.ToArray();
    }

    private static bool PassesOnFailure(PlanOperationInfo operation, string binding)
        => operation switch
        {
            FailureReadOperationInfo read when read.Binding == binding => true,
            // A mapped error can be the same object as the original one.
            FailOperationInfo { MappedSourceBinding: not null } => true,
            ChoiceOperationInfo { NonExhaustiveErrorSwitch: not null } choice when choice.FailureBinding == binding =>
                true,
            CallOperationInfo call
                when call.Arguments.Any(argument =>
                    argument.Computation is { } child && PassesOnFailure(child, binding)
                ) => true,
            _ => operation.Children.Any(child => PassesOnFailure(child, binding))
        };

    // Errors of steps next to the child, which can fail before the child runs.
    private static bool CanFailWith(FlowResult flow, IEnumerable<ErrorTypeInfo> handled)
        => flow.HasUnknownCalleeErrors
        || flow.HasOpenErrorContract
        || flow.MessageErrorSource != MessageErrorSource.None
        || flow.Errors.Any(name =>
            flow.ErrorTypes is not { } types
            || !types.TryGetValue(name, out var type)
            || handled.Any(type.CanShareInstanceWith)
        );

    private static bool MissesChild(FlowState recovered, FlowState source)
        => recovered.ChildCalls == ChildCallCount.None && source.ChildCalls == ChildCallCount.Once;

    /// <summary>
    /// Removes the errors of the child that the called wrapper handles, and joins the path on which it does.
    /// </summary>
    public void RecoverChild(
        CallOperationInfo operation,
        StepContract wrapper,
        FlowResult child,
        FlowState after,
        FlowState state,
        int diagnosticStart)
    {
        var handled = wrapper.HandledChildErrors;
        var canFail = CanFailWith(child, handled);
        if (handled.Count != 0
            && !canFail
            && !child.HasOpenErrors
            && CanReportErrorsOf(operation, diagnosticStart, analysis.Diagnostics.Count))
        {
            analysis.Diagnostics.Add(WrapperWithoutHandledErrors(operation, wrapper));
        }

        if (wrapper.HandlesAllChildErrors)
        {
            ClearErrors(child);
        }
        else if (child.ErrorTypes is { } types)
        {
            child.Errors.RemoveWhere(name =>
            {
                if (types.TryGetValue(name, out var type) && handled.Any(error => error.Covers(type)))
                {
                    types.Remove(name);
                    return true;
                }

                return false;
            });
        }
        if (child.HasOpenChildErrors)
        {
            child.AddHandledChildErrors(handled);
        }

        var before = state.Fork();
        analysis.RecoversChild |= wrapper.RecoversChild && after.ChildCalls != before.ChildCalls;
        state.Adopt(after);
        if (!wrapper.RecoversChild)
        {
            return;
        }

        // The child can fail before any of its checks, so only what held before the call holds after it.
        before.PathStart = operation.Location;
        if (canFail)
        {
            analysis.RecoversMoreThanChild |= MissesChild(before, after);
        }
        else
        {
            before.ContinueAfterChild(after);
        }
        state.Intersect(before);
        if (!child.CanSucceed)
        {
            state.ClearResultChecks();
        }
        // A declared recovery can return before the child finishes, even if the child declares no errors.
        state.IncludeResultChecks(before, operation.Location);
        var recovered = FlowResult.Leaf(Call);
        recovered.SuccessEnd = operation.Location;
        state.RecordPaths([(after, child), (before, recovered)], recovered.Value);
    }

    private DiagnosticInfo WrapperWithoutHandledErrors(CallOperationInfo operation, StepContract wrapper)
    {
        var types = PlanAnalysisState.DisplayTypes(wrapper.HandledChildErrors.Select(static error => error.Name));
        return FoamDiagnosticBuilder
            .Create(Errors.HandlerOnStepWithoutErrors, operation.Location)
            .What(string.Format(RecoveryAnalysis_WrapperWithoutHandledErrors_What, operation.Source ?? wrapper.Name))
            .Found(
                wrapper.HandlesAllChildErrors
                    ? RecoveryAnalysis_WrapperWithoutHandledErrors_Found
                    : string.Format(RecoveryAnalysis_WrapperWithoutHandledErrors_FoundUnmatchedErrorTypes, types))
            .Guide(RecoveryAnalysis_WrapperWithoutHandledErrors_Guide)
            .Step(analysis.Plan.Owner.Contract.DisplayName)
            .Build();
    }

    private HandlerResult RemoveHandledErrors(
        RecoveryOperationInfo operation,
        FlowResult source,
        bool isMessage,
        bool handlesChild,
        bool isAllowed)
    {
        var openErrors = handlesChild && !isAllowed ? OpenErrors(operation) : null;
        var canRecover = CanFail(source, isMessage);
        // Inside a wrapper nobody can pick one of the child's errors, because they are not known there.
        var diagnostic =
            operation.Binding is null && canRecover && !handlesChild ? UntypedFallback(operation, source) : null;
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
                string.Format(RecoveryAnalysis_OpenErrors_What, operation.Handler.Name, contract.Name, child.Name),
                string.Format(RecoveryAnalysis_OpenErrors_Guide, contract.Name));
        }

        var expression = analysis.AuthoredText(operation.Children[0].Location) ?? RecoveryAnalysis_Source;
        return FoamDiagnosticBuilder
            .Create(Errors.RecoveryInsideWrapper, operation.Location.ToLocation())
            .Step(contract.DisplayName)
            .What(
                string.Format(
                    RecoveryAnalysis_OpenErrors_WhatChildExpression,
                    operation.Handler.Name,
                    contract.Name,
                    expression))
            .Found(RecoveryAnalysis_OpenErrors_Found)
            .Guide(string.Format(RecoveryAnalysis_OpenErrors_GuideChildExpression, expression))
            .Build();
    }

    private DiagnosticInfo OpenChildErrors(LocationInfo location, string child, string what, string guide)
    {
        var contract = analysis.Plan.Owner.Contract;
        return FoamDiagnosticBuilder
            .Create(Errors.RecoveryInsideWrapper, location.ToLocation())
            .Step(contract.DisplayName)
            .What(what)
            .Found(RecoveryAnalysis_OpenChildErrors_Found)
            .Guide(guide)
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
                RecoveryAnalysis_UntypedFallback_Fix);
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
        analysis.Resources = [with(StringComparer.Ordinal)];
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
