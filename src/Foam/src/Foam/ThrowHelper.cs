using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Foam;

[StackTraceHidden]
internal static class ThrowHelper
{
    public static InvalidOperationException OkOutsideComposition()
        => new(FoamResources.ThrowHelper_OkOutsideComposition);

    public static InvalidOperationException Uninitialized()
        => InvalidOperation(
            "FOAM901",
            FoamResources.ThrowHelper_Uninitialized_What,
            FoamResources.ThrowHelper_Uninitialized_Found,
            FoamResources.ThrowHelper_Uninitialized_Fix);

    public static InvalidOperationException Failed()
        => InvalidOperation(
            "FOAM902",
            FoamResources.ThrowHelper_Failed_What,
            FoamResources.ThrowHelper_Failed_Found,
            FoamResources.ThrowHelper_Failed_Fix);

    public static InvalidOperationException Succeeded()
        => InvalidOperation(
            "FOAM903",
            FoamResources.ThrowHelper_Succeeded_What,
            FoamResources.ThrowHelper_Succeeded_Found,
            FoamResources.ThrowHelper_Succeeded_Fix);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static InvalidOperationException MissingService(Type type, Type? step = null, string? location = null)
    {
        var name = DiagnosticTypeName.Format(type);
        return InvalidOperation(
            "FOAM904",
            string.Format(FoamResources.ThrowHelper_MissingService_What, name),
            FoamResources.ThrowHelper_MissingService_Found,
            string.Format(FoamResources.ThrowHelper_MissingService_Fix, name),
            site: CreateSite(step, location));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static InvalidOperationException MissingScope(Type type, Type? step = null, string? location = null)
    {
        var name = DiagnosticTypeName.Format(type);
        return InvalidOperation(
            "FOAM905",
            string.Format(FoamResources.ThrowHelper_MissingScope_What, name),
            FoamResources.ThrowHelper_MissingScope_Found,
            string.Format(FoamResources.ThrowHelper_MissingScope_Fix, name),
            FoamResources.ThrowHelper_MissingScope_Avoid,
            CreateSite(step, location));
    }

    public static InvalidOperationException InvalidCleanup(Failure failure, PlanNode? cleanup, PlanNode? owner)
        => InvalidOperation(
            "FOAM906",
            FoamResources.ThrowHelper_InvalidCleanup_What,
            string.Format(FoamResources.ThrowHelper_InvalidCleanup_Found, DiagnosticTypeName.Format(failure.Type)),
            FoamResources.ThrowHelper_InvalidCleanup_Fix,
            FoamResources.ThrowHelper_InvalidCleanup_Avoid,
            cleanup is null ? default : SiteOf(cleanup, owner?.Location));

    public static ArgumentNullException NullScopeResource(PlanNode? node, Type resource)
        => NullArgument(
            "FOAM907",
            string.Format(FoamResources.ThrowHelper_NullScopeResource_What, DiagnosticTypeName.Format(resource)),
            FoamResources.ThrowHelper_NullScopeResource_Found,
            FoamResources.ThrowHelper_NullScopeResource_Fix,
            node is null ? default : SiteOf(node));

    public static ArgumentNullException MissingExpression(PlanNode node)
        => NullArgument(
            "FOAM909",
            FoamResources.ThrowHelper_MissingExpression_What,
            FoamResources.ThrowHelper_MissingExpression_Found,
            FoamResources.ThrowHelper_MissingExpression_Fix,
            SiteOf(node));

    public static InvalidOperationException MissingPlan(PlanNode node)
        => InvalidOperation(
            "FOAM910",
            FoamResources.ThrowHelper_MissingPlan_What,
            FoamResources.ThrowHelper_MissingPlan_Found,
            FoamResources.ThrowHelper_MissingPlan_Fix,
            site: SiteOf(node));

    public static ArgumentException NonDisposableResource(string parameter)
        => InvalidArgument(
            "FOAM912",
            FoamResources.ThrowHelper_NonDisposableResource_What,
            string.Format(FoamResources.ThrowHelper_NonDisposableResource_Found, parameter),
            FoamResources.ThrowHelper_NonDisposableResource_Fix);

    public static void ValidateItems<TItem>(ImmutableArray<TItem> items, string parameter, PlanNode node)
        where TItem : class
    {
        if (items.IsDefault || items.Contains(null!))
        {
            throw InvalidArgument(
                "FOAM913",
                string.Format(FoamResources.ThrowHelper_ValidateItems_What, parameter),
                FoamResources.ThrowHelper_ValidateItems_Found,
                FoamResources.ThrowHelper_ValidateItems_Fix,
                SiteOf(node));
        }
    }

    public static ArgumentException IncompatibleVisitorResult(PlanNode node, PlanNode? replacement)
        => InvalidArgument(
            "FOAM914",
            string.Format(FoamResources.ThrowHelper_IncompatibleVisitorResult_What, node.NodeType),
            replacement is null
                ? FoamResources.ThrowHelper_IncompatibleVisitorResult_FoundMissing
                : string.Format(
                    FoamResources.ThrowHelper_IncompatibleVisitorResult_FoundWrongType,
                    DiagnosticTypeName.Format(replacement.Type)),
            string.Format(
                FoamResources.ThrowHelper_IncompatibleVisitorResult_Fix,
                DiagnosticTypeName.Format(node.Type)),
            SiteOf(node));

    public static ArgumentException IncompatibleVisitorNode(PlanNode node, Type expected, PlanNode replacement)
        => InvalidArgument(
            "FOAM915",
            string.Format(FoamResources.ThrowHelper_IncompatibleVisitorNode_What, node.NodeType),
            string.Format(
                FoamResources.ThrowHelper_IncompatibleVisitorNode_Found,
                DiagnosticTypeName.Format(replacement.GetType())),
            string.Format(FoamResources.ThrowHelper_IncompatibleVisitorNode_Fix, DiagnosticTypeName.Format(expected)),
            SiteOf(node));

    public static ArgumentException ReplacementTargetNotFound(PlanNode node)
        => InvalidArgument(
            "FOAM916",
            string.Format(FoamResources.ThrowHelper_ReplacementTargetNotFound_What, node.NodeType),
            FoamResources.ThrowHelper_ReplacementTargetNotFound_Found,
            FoamResources.ThrowHelper_ReplacementTargetNotFound_Fix,
            SiteOf(node));

    public static InvalidOperationException InvalidPlanServices(PlanValidationResult result)
    {
        const string code = "FOAM922";
        var what = FoamResources.ThrowHelper_InvalidPlanServices_What;
        if (!result.IsAvailable)
        {
            return InvalidOperation(
                code,
                what,
                FoamResources.ThrowHelper_InvalidPlanServices_FoundProbeMissing,
                FoamResources.ThrowHelper_InvalidPlanServices_FixProbeMissing);
        }

        var findings = new List<string>();
        foreach (var missing in result.MissingServices)
        {
            var sites = string.Join(", ", missing.Steps.Select(FormatServiceSite));
            findings.Add(
                string.Format(
                    FoamResources.ThrowHelper_InvalidPlanServices_FoundMissingService,
                    DiagnosticTypeName.Format(missing.ServiceType),
                    sites));
        }
        findings.AddRange(
            result.UncheckedSteps.Select(static step =>
                string.Format(FoamResources.ThrowHelper_InvalidPlanServices_FoundUncheckedStep, FormatServiceSite(step))
            ));
        return InvalidOperation(
            code,
            what,
            string.Join(" ", findings),
            FoamResources.ThrowHelper_InvalidPlanServices_FixRegistrations);
    }

    public static InvalidOperationException MissingStartupServices(ImmutableArray<MissingPlanService> missing)
        => InvalidOperation(
            "FOAM928",
            FoamResources.ThrowHelper_MissingStartupServices_What,
            string.Join(" ", missing.Select(FormatStartupService)),
            FoamResources.ThrowHelper_MissingStartupServices_Fix);

    private static string FormatStartupService(MissingPlanService missing)
    {
        const int limit = 5;
        var steps = missing
            .Steps.GroupBy(static site => site.StepType)
            .Select(static sites =>
                sites.FirstOrDefault(static site => !site.PrivatePath.IsDefaultOrEmpty) ?? sites.First()
            )
            .ToArray();
        var sites = string.Join(", ", steps.Take(limit).Select(FormatServiceSite));
        var service = DiagnosticTypeName.Format(missing.ServiceType);
        return (steps.Length - limit) switch
        {
            <= 0 => string.Format(FoamResources.ThrowHelper_InvalidPlanServices_FoundMissingService, service, sites),
            1 => string.Format(FoamResources.ThrowHelper_FormatStartupService_OneMore, service, sites),
            var left => string.Format(FoamResources.ThrowHelper_FormatStartupService_ManyMore, service, sites, left)
        };
    }

    private static string FormatServiceSite(PlanServiceSite site)
    {
        var step = DiagnosticTypeName.Format(site.StepType);
        var finding = FormatLocation(site.Location) is { } location
            ? string.Format(FoamResources.ThrowHelper_FormatServiceSite_KnownLocation, step, location)
            : string.Format(FoamResources.ThrowHelper_FormatServiceSite_UnknownLocation, step);
        return site.PrivatePath.IsDefaultOrEmpty
            ? finding
            : string.Format(
                FoamResources.ThrowHelper_FormatServiceSite_PrivatePath,
                finding,
                string.Join(" > ", site.PrivatePath.Select(static type => $"'{DiagnosticTypeName.Format(type)}'")));
    }

    public static CleanupException CleanupAfterBodyFault(
        Exception cleanup,
        Exception? body,
        Failure? failure,
        PlanNode? cleanupNode,
        PlanNode? owner)
    {
        const string code = "FOAM917";
        var site = cleanupNode is null ? default : SiteOf(cleanupNode, owner?.Location);
        var message = FoamMessage.Format(
            Subject(code, FoamResources.ThrowHelper_CleanupAfterBodyFault_What, site),
            string.Format(
                FoamResources.ThrowHelper_CleanupAfterBodyFault_Found,
                DiagnosticTypeName.Format(cleanup.GetType())),
            FoamResources.ThrowHelper_CleanupAfterBodyFault_Fix,
            avoid: null,
            DiagnosticDocs.MessageTail(code));
        return Diagnostic(new CleanupException(message, cleanup, body, failure), code, site);
    }

    public static InvalidOperationException CompositionCallRequired(PlanNode node)
        => InvalidOperation(
            "FOAM918",
            FoamResources.ThrowHelper_CompositionCallRequired_What,
            FoamResources.ThrowHelper_CompositionCallRequired_Found,
            FoamResources.ThrowHelper_CompositionCallRequired_Fix,
            site: SiteOf(node));

    public static InvalidOperationException UnboundVariable(ParameterNode variable)
        => InvalidOperation(
            "FOAM919",
            FoamResources.ThrowHelper_UnboundVariable_What,
            string.Format(FoamResources.ThrowHelper_UnboundVariable_Found, variable.Name),
            FoamResources.ThrowHelper_UnboundVariable_Fix,
            site: SiteOf(variable));

    public static InvalidOperationException UnboundVariables(PlanNode root, ImmutableArray<UnboundRead> reads)
        => UnboundVariables(root, reads, FoamResources.ThrowHelper_UnboundVariables_Fix);

    public static InvalidOperationException UnboundRecursiveVariables(PlanNode root, ImmutableArray<UnboundRead> reads)
        => UnboundVariables(root, reads, FoamResources.ThrowHelper_UnboundRecursiveVariables_Fix);

    private static InvalidOperationException UnboundVariables(
        PlanNode root,
        ImmutableArray<UnboundRead> reads,
        string guide)
    {
        var missing = string.Join("; ", reads.Distinct().Select(FormatUnboundRead));
        return InvalidOperation(
            "FOAM920",
            FoamResources.ThrowHelper_UnboundVariables_What,
            string.Format(FoamResources.ThrowHelper_UnboundVariables_Found, missing),
            guide,
            site: SiteOf(root));
    }

    private static string FormatUnboundRead(UnboundRead read)
    {
        var variable = read.Variable.Name;
        var reader = read.Reader.NodeType;
        return (FormatLocation(read.Variable.Location), FormatLocation(read.Reader.Location)) switch
        {
            ({ } binding, { } site) => string.Format(
                FoamResources.ThrowHelper_FormatUnboundRead_BothLocations,
                variable,
                reader,
                binding,
                site),
            ({ } binding, null) => string.Format(
                FoamResources.ThrowHelper_FormatUnboundRead_BindingLocation,
                variable,
                reader,
                binding),
            (null, { } site) => string.Format(
                FoamResources.ThrowHelper_FormatUnboundRead_ReaderLocation,
                variable,
                reader,
                site),
            _ => string.Format(FoamResources.ThrowHelper_FormatUnboundRead_NoLocation, variable, reader)
        };
    }

    public static ArgumentException CannotReplaceVariable(ParameterNode node)
        => InvalidArgument(
            "FOAM921",
            FoamResources.ThrowHelper_CannotReplaceVariable_What,
            string.Format(FoamResources.ThrowHelper_CannotReplaceVariable_Found, node.Name),
            FoamResources.ThrowHelper_CannotReplaceVariable_Fix,
            SiteOf(node));

    public static CleanupException CleanupCanceled(Exception cleanup, PlanNode? cleanupNode, PlanNode? owner)
    {
        const string code = "FOAM923";
        var site = cleanupNode is null ? default : SiteOf(cleanupNode, owner?.Location);
        var message = Format(
            code,
            FoamResources.ThrowHelper_CleanupCanceled_What,
            string.Format(
                FoamResources.ThrowHelper_CleanupCanceled_Found,
                DiagnosticTypeName.Format(cleanup.GetType())),
            FoamResources.ThrowHelper_CleanupCanceled_Fix,
            FoamResources.ThrowHelper_CleanupCanceled_Avoid,
            site);
        return Diagnostic(new CleanupException(message, cleanup, body: null, failure: null), code, site);
    }

    public static InvalidOperationException InvalidOrElseResult(Type? returned)
        => InvalidOperation(
            "FOAM924",
            returned is null
                ? FoamResources.ThrowHelper_InvalidOrElseResult_WhatNull
                : FoamResources.ThrowHelper_InvalidOrElseResult_WhatWrongType,
            returned is null
                ? ""
                : string.Format(
                    FoamResources.ThrowHelper_InvalidOrElseResult_Found,
                    DiagnosticTypeName.Format(returned)),
            FoamResources.ThrowHelper_InvalidOrElseResult_Fix);

    public static InvalidOperationException InvalidMapErrorResult(Type? returned)
        => returned is null
            ? InvalidOperation(
                "FOAM925",
                FoamResources.ThrowHelper_InvalidMapErrorResult_WhatNull,
                "",
                FoamResources.ThrowHelper_InvalidMapErrorResult_FixNull)
            : InvalidOperation(
                "FOAM925",
                FoamResources.ThrowHelper_InvalidMapErrorResult_WhatStep,
                string.Format(
                    FoamResources.ThrowHelper_InvalidMapErrorResult_FoundStep,
                    DiagnosticTypeName.Format(returned)),
                FoamResources.ThrowHelper_InvalidMapErrorResult_FixStep);

    public static InvalidOperationException RecursionTooDeep(Type stepType, SourceLocation? location)
        => InvalidOperation(
            "FOAM927",
            FoamResources.ThrowHelper_RecursionTooDeep_What,
            FoamResources.ThrowHelper_RecursionTooDeep_Found,
            FoamResources.ThrowHelper_RecursionTooDeep_Fix,
            site: CreateSite(stepType, FormatLocation(location)));

    public static InvalidOperationException StartupProbeUnavailable()
        => CannotCheckStartupSteps(
            FoamResources.ThrowHelper_StartupProbeUnavailable_Found,
            FoamResources.ThrowHelper_StartupProbeUnavailable_Fix);

    public static InvalidOperationException StartupStepsUnavailable()
        => CannotCheckStartupSteps(
            FoamResources.ThrowHelper_StartupStepsUnavailable_Found,
            FoamResources.ThrowHelper_StartupStepsUnavailable_Fix);

    private static InvalidOperationException CannotCheckStartupSteps(string found, string fix)
        => InvalidOperation("FOAM929", FoamResources.ThrowHelper_CannotCheckStartupSteps_What, found, fix);

    public static InvalidOperationException NoReplacementOutcome()
        => new(FoamResources.ThrowHelper_NoReplacementOutcome);

    public static InvalidOperationException MissingStepEntry(Type step)
        => InvalidOperation(
            "FOAM930",
            string.Format(FoamResources.ThrowHelper_MissingStepEntry_What, DiagnosticTypeName.Format(step)),
            FoamResources.ThrowHelper_MissingStepEntry_Found,
            FoamResources.ThrowHelper_MissingStepEntry_Fix);

    public static ArgumentException MissingValidationBranch(string parameter)
        => new(FoamResources.ThrowHelper_MissingValidationBranch, parameter);

    public static ArgumentException WrongValidationBranchCount(int expected, string parameter)
        => new(string.Format(FoamResources.ThrowHelper_WrongValidationBranchCount, expected), parameter);

    public static ArgumentException MissingValidationError(string parameter)
        => new(FoamResources.ThrowHelper_MissingValidationError, parameter);

    public static UnreachableException UncutPlanCycle() => new(FoamResources.ThrowHelper_UncutPlanCycle);

    private static InvalidOperationException InvalidOperation(
        string code,
        string what,
        string found,
        string fix,
        string? avoid = null,
        DiagnosticSite site = default)
        => Diagnostic(new InvalidOperationException(Format(code, what, found, fix, avoid, site)), code, site);

    private static ArgumentException InvalidArgument(
        string code,
        string what,
        string found,
        string fix,
        DiagnosticSite site = default)
        => Diagnostic(new ArgumentException(Format(code, what, found, fix, avoid: null, site)), code, site);

    private static ArgumentNullException NullArgument(
        string code,
        string what,
        string found,
        string fix,
        DiagnosticSite site)
        => Diagnostic(
            new ArgumentNullException(paramName: null, message: Format(code, what, found, fix, avoid: null, site)),
            code,
            site);

    private static string Format(string code, string what, string found, string fix, string? avoid, DiagnosticSite site)
        => FoamMessage.Format(Subject(code, what, site), found, fix, avoid, DiagnosticDocs.MessageTail(code));

    private static string Subject(string code, string what, DiagnosticSite site)
        => (site.Step, site.Location) switch
        {
            ({ } step, { } location) => string.Format(
                FoamResources.ThrowHelper_Subject_StepAtLocation,
                code,
                what,
                step,
                location),
            ({ } step, null) => string.Format(FoamResources.ThrowHelper_Subject_Step, code, what, step),
            (null, { } location) => string.Format(FoamResources.ThrowHelper_Subject_Location, code, what, location),
            _ => $"[{code}] {what}"
        };

    private static TException Diagnostic<TException>(TException error, string code, DiagnosticSite site)
        where TException : Exception
    {
        error.HelpLink = DiagnosticDocs.HelpLink(code);
        error.Data["foam.code"] = code;
        error.Data["foam.docs"] = DiagnosticDocs.PagePath(code);
        if (site.Step is { } step)
        {
            error.Data["foam.step"] = step;
        }
        if (site.Location is { } location)
        {
            error.Data["foam.location"] = location;
        }
        return error;
    }

    private static DiagnosticSite SiteOf(PlanNode node, SourceLocation? fallback = null)
        => CreateSite(node.DiagnosticStepType, FormatLocation(node.Location ?? fallback));

    private static string? FormatLocation(SourceLocation? location)
        => location is { } source ? FormattableString.Invariant($"{source.Path}({source.Line},{source.Column})") : null;

    private readonly record struct DiagnosticSite(string? Step, string? Location);

    private static DiagnosticSite CreateSite(Type? step, string? location)
        => new(step is { IsInterface: false, IsAbstract: false } ? DiagnosticTypeName.Format(step) : null, location);
}
