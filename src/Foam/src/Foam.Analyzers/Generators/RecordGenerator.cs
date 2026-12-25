using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Collects independent record pipelines during initialization. Only emission groups records by file.
/// </summary>
internal sealed class RecordGenerator(
    IncrementalGeneratorInitializationContext context,
    IncrementalValueProvider<DeclarationInspectionCache> cache)
{
    private static readonly StepSourceGenerator s_sourceGenerator = new();
    private readonly List<IncrementalValueProvider<ImmutableArray<RecordOutput>>> _sources = [];
    private readonly List<IncrementalValuesProvider<PlanNodeEmissionDraftInfo>> _drafts = [];

    private readonly List<IncrementalValueProvider<ImmutableArray<StepIdentityInfo>>> _failedPlans = [];
    private readonly List<IncrementalValueProvider<EquatableArray<StepIdentityInfo>>> _planErrors = [];

    public IncrementalValueProvider<ImmutableArray<StepContract>> GetInvalidContracts(
        IncrementalValuesProvider<InspectionInfo> inspections)
        => inspections
            .Where(static item => item.InvalidContract is not null)
            .Combine(context.CompilationProvider)
            .Where(static pair => HasReportedError(pair.Left.Diagnostics, pair.Right))
            .Select(static (pair, _) => pair.Left.InvalidContract!)
            .Collect();

    public static IncrementalValuesProvider<PlanAnalysisInfo> AnalyzeRoots(IncrementalValuesProvider<BoundPlan> plans)
        => plans
            .WithTrackingName("Foam.Bind.Root")
            .Select(static (plan, token) => plan.Analyze(token))
            .WithTrackingName("Foam.Analyze.Root");

    public void AddAnalyzedDiagnostics(
        IncrementalValuesProvider<PlanAnalysisInfo> linked,
        IncrementalValuesProvider<PlanAnalysisInfo> roots,
        IncrementalValueProvider<StepContractIndex> index,
        IncrementalValueProvider<EquatableArray<StepContract>> declarations,
        IncrementalValueProvider<(EquatableArray<BoundPlan> Dependencies, ImmutableArray<BoundPlan> Roots)> callers)
    {
        // One declaration can be reached from several plans. Collect only diagnostics, not plans.
        var diagnostics = CollectDiagnostics(linked)
            .Combine(CollectDiagnostics(roots))
            .SelectMany(
                static (pair, _) =>
                    pair.Left.IsEmpty && pair.Right.IsEmpty
                        ? []
                        : ImmutableArray.Create(pair.Left.AddRange(pair.Right)));
        var analyzed = diagnostics
            .Combine(index)
            .Combine(declarations)
            .Combine(callers)
            .Combine(context.CompilationProvider)
            .Select(
                static (input, token) =>
                {
                    var ((((issues, contracts), declared), plans), compilation) = input;
                    var repairs = contracts.SuggestRepairs(
                        issues,
                        declared,
                        new StepCallers(plans.Dependencies, plans.Roots),
                        compilation,
                        token);
                    return (Diagnostics: repairs, Locations: ResolveLocations(repairs, compilation));
                });
        context.RegisterSourceOutput(
            analyzed.Where(static item => item.Diagnostics.Count != 0),
            static (production, item) => ReportDiagnostics(production, item.Diagnostics, item.Locations));
    }

    private static IncrementalValueProvider<ImmutableArray<EquatableArray<DiagnosticInfo>>> CollectDiagnostics(
        IncrementalValuesProvider<PlanAnalysisInfo> plans)
        => plans
            .Where(static plan => plan.Diagnostics.Count != 0)
            .Select(static (plan, _) => plan.Diagnostics)
            .Collect();

    public void AddAnalyzed(IncrementalValuesProvider<PlanAnalysisInfo> plans, string stage)
    {
        _planErrors.Add(
            plans
                .Where(static plan => plan.Diagnostics.Count != 0)
                .Select(static (plan, _) => (plan.Output.Contract.Identity, plan.Diagnostics))
                .Collect()
                .Combine(context.CompilationProvider)
                .Select(static (pair, _) => ReadPlanErrors(pair.Left, pair.Right)));
        Add(
            plans
                .Select(
                    static (plan, _) =>
                        plan.Output with
                        {
                            BindingErrors = plan.Output.Contract.IsInvalid
                                ? plan.Diagnostics
                                : new(
                                    plan.Diagnostics.Where(static issue =>
                                        Errors.IsPlanBindingError(issue.DescriptorId)
                                        || issue.DescriptorId == Errors.CyclicDependency.Id
                                        || issue.DescriptorId == Errors.UnknownErrorType.Id
                                        // It can be a FOAM204, which otherwise leaves the plan to be generated.
                                        || issue.Properties.Rejects(ConditionAnalysis.HiddenOperationRejection)
                                    ))
                        })
                .WithTrackingName(stage),
            stage);
    }

    public void Add(IncrementalValuesProvider<RecordGenerationInfo> records, string stage)
    {
        var planContext = context.CompilationProvider.Combine(cache);
        var drafts = records
            .Where(static record => record.Authored is not null && record.Plan is not null)
            .Combine(planContext)
            .Select(static (input, _) => input.Right.Right.GetPlanInput(input.Right.Left, input.Left))
            .Select(static (input, token) => input.Read(token))
            .WithTrackingName(stage + ".PlanNodeSemantics")
            .Select(static (item, _) => PlanLowering.Draft(item.Left, item.Left.Authored!, item.Semantics))
            .WithTrackingName(stage + ".PlanNodeDraft");
        _drafts.Add(drafts);
        var rejectedDeclarations = records.Where(static record =>
            record.Shape.Kind == ExecutionMethodKind.Composition && (record.Authored is null || record.Plan is null)
        );
        var rejected = rejectedDeclarations.Combine(context.CompilationProvider);
        _failedPlans.Add(
            rejected
                .Where(static pair =>
                {
                    var (record, compilation) = pair;
                    if (HasReportedError(record.BindingErrors, compilation))
                    {
                        return true;
                    }
                    if (record is RoundLimitedRecordGenerationInfo limited)
                    {
                        var diagnostic = limited.GroupDiagnostic;
                        var site = ResolveLocation(diagnostic.Location, compilation);
                        return IsEffectiveError(ToDiagnostic(diagnostic, site), compilation);
                    }
                    var (issue, location) = ReadMissingPlanDiagnostic(record, compilation);
                    return IsEffectiveError(ToDiagnostic(issue, location), compilation);
                })
                .Select(static (pair, _) => pair.Left.Contract.Identity)
                .Collect());
        context.RegisterSourceOutput(
            rejected,
            static (production, pair) =>
            {
                var (record, compilation) = pair;
                var step = record.Contract.Identity;
                if (record is not RoundLimitedRecordGenerationInfo
                    && !HasReportedError(record.BindingErrors, compilation))
                {
                    var (issue, location) = ReadMissingPlanDiagnostic(record, compilation);
                    ReportDiagnostic(production, issue, location);
                }
                PlanLowering.Publish(production, new(step, null) { RejectedText = PlanLowering.Reject(record) });
            });
        _sources.Add(
            records
                .Select((record, _) => new RecordOutput(stage, record))
                .WithTrackingName(stage + ".Sources")
                .Collect());
    }

    public void RegisterOutput(string prefix, IncrementalValueProvider<ImmutableArray<StepContract>> invalidContracts)
    {
        var links = _drafts.Select(static drafts =>
            drafts
                .Where(static draft => draft.Output.Text is not null)
                .Select(
                    static (draft, _) =>
                        (
                            draft.Output.Step,
                            Edges: new EquatableArray<StepIdentityInfo>(
                                draft.Links.Select(static link => link.Callee))))
                .Collect()
        );
        var rejectedDrafts = _drafts.Select(static drafts =>
            drafts.Where(static draft => draft.Output.Rejection is not null).Select(static (draft, _) => draft.Output)
        );
        var failures = _failedPlans.Concat(
            rejectedDrafts.Select(rejected =>
                CheckRejections(rejected)
                    .Select(
                        static (checks, _) =>
                            new EquatableArray<StepIdentityInfo>(
                                checks.Where(static check => check.HasError).Select(static check => check.Step)))
                    .Select(static (steps, _) => steps.ToImmutableArray())
            ));
        var rejected = failures.Aggregate(
            static (left, right) => left.Combine(right).Select(static (pair, _) => pair.Left.AddRange(pair.Right)));
        var reported = rejected
            .Combine(invalidContracts)
            .Select(
                static (pair, _) =>
                    pair.Right.Select(static contract => contract.Identity).ToImmutableArray().AddRange(pair.Left));
        // Block every missing dependency, but only report an error if its missing origin has no error of its own.
        var unavailable = links
            .Aggregate(
                static (left, right) => left.Combine(right).Select(static (pair, _) => pair.Left.AddRange(pair.Right)))
            .Combine(reported)
            .Select(static (pair, token) => FindUnavailablePlans(pair.Left, pair.Right, token));
        foreach (var drafts in _drafts)
        {
            var output = drafts
                .Combine(unavailable)
                .Select(static (pair, _) => pair.Left.Bind(pair.Right.All, pair.Right.Unreported))
                .WithTrackingName("Foam.PlanNodeVerdict");
            context.RegisterSourceOutput(output, PlanLowering.Publish);
            var rejections = CheckRejections(output.Where(static emission => emission.Rejection is not null))
                .SelectMany(static (checks, _) => checks.IsEmpty ? [] : ImmutableArray.Create(checks))
                .WithTrackingName("Foam.PlanRejection");
            context.RegisterSourceOutput(rejections, static (production, checks) =>
            {
                foreach (var check in checks)
                {
                    if (check.Report is { } report)
                    {
                        production.ReportDiagnostic(report);
                    }
                }
            });
        }

        var planErrors = _planErrors.Aggregate(
            rejected.Select(static (steps, _) => new EquatableArray<StepIdentityInfo>(steps)),
            static (left, right) =>
                left.Combine(right)
                    .Select(static (pair, _) => new EquatableArray<StepIdentityInfo>(pair.Left.Concat(pair.Right))));
        var records = _sources
            .Aggregate(
                static (left, right) => left.Combine(right).Select(static (pair, _) => pair.Left.AddRange(pair.Right)))
            .Combine(planErrors)
            .Select(static (pair, token) => WithUnprojectableMessages(pair.Left, pair.Right, token));
        MochaModuleGenerator.Register(context, records);
        HotChocolateGenerator.Register(context, records);
        StepListGenerator.Register(context, records);

        var files = records
            .SelectMany((batch, token) => SourceBatch.Partition(prefix, batch, token))
            .WithTrackingName(prefix + ".Files");

        context.RegisterSourceOutput(files, s_sourceGenerator.Generate);
    }

    public void AddDiagnostics(IncrementalValuesProvider<EquatableArray<DiagnosticInfo>> diagnostics)
    {
        var reported = diagnostics
            .Where(static items => items.Count != 0)
            .Combine(context.CompilationProvider)
            .Select(static (pair, _) => (Diagnostics: pair.Left, Locations: ResolveLocations(pair.Left, pair.Right)));
        context.RegisterSourceOutput(
            reported,
            static (production, item) => ReportDiagnostics(production, item.Diagnostics, item.Locations));
    }

    private static EquatableArray<StepIdentityInfo> ReadPlanErrors(
        ImmutableArray<(StepIdentityInfo Step, EquatableArray<DiagnosticInfo> Issues)> plans,
        Compilation compilation)
    {
        if (plans.IsEmpty)
        {
            return default;
        }

        // Use the same locations as diagnostic reporting, including per-file severity overrides.
        var diagnostics = plans
            .SelectMany(plan =>
                plan.Issues.Select(issue =>
                    (
                        plan.Step,
                        Report: ToDiagnostic(
                            issue,
                            NeedsAuthoredLocation(issue) ? ResolveLocation(issue.Location, compilation) : null))
                )
            )
            .ToArray();
        var effective = CompilationWithAnalyzers.GetEffectiveDiagnostics(
            diagnostics.Select(static item => item.Report),
            compilation);
        var errors = new HashSet<(string Id, Location Site)>(
            effective
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error && !issue.IsSuppressed)
                .Select(static issue => (issue.Id, issue.Location)));
        return new(
            diagnostics
                .Where(item => errors.Contains((item.Report.Id, item.Report.Location)))
                .Select(static item => item.Step)
                .Distinct());
    }

    private static ImmutableArray<RecordOutput> WithUnprojectableMessages(
        ImmutableArray<RecordOutput> records,
        EquatableArray<StepIdentityInfo> errors,
        CancellationToken cancellationToken)
    {
        if (errors.Count == 0
            || !records.Any(static item =>
                item.Record.Shape.Message is not null && item.Record.Contract.CanProjectMessageResponse
            ))
        {
            return records;
        }

        // Recovery can consume a callee's runtime failures but cannot make its rejected plan available.
        var callers = new Dictionary<StepIdentityInfo, List<StepIdentityInfo>>();
        foreach (var item in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Record.Plan is { } plan)
            {
                AddCallers(plan, item.Record.Contract.Identity);
            }
        }

        var affected = new HashSet<StepIdentityInfo>(errors);
        var pending = new Queue<StepIdentityInfo>(errors);
        while (pending.Count != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!callers.TryGetValue(pending.Dequeue(), out var dependents))
            {
                continue;
            }
            foreach (var caller in dependents)
            {
                if (affected.Add(caller))
                {
                    pending.Enqueue(caller);
                }
            }
        }
        ImmutableArray<RecordOutput>.Builder? updated = null;
        for (var i = 0; i < records.Length; i++)
        {
            var item = records[i];
            var record = item.Record;
            if (record.Shape.Message is not null
                && record.Contract.CanProjectMessageResponse
                && affected.Contains(record.Contract.Identity))
            {
                updated ??= records.ToBuilder();
                updated[i] = item with
                {
                    Record = record with
                    {
                        Contract = record.Contract with { MessageErrorSource = MessageErrorSource.InvalidCallee }
                    }
                };
            }
        }
        return updated?.MoveToImmutable() ?? records;

        void AddCallers(PlanOperationInfo node, StepIdentityInfo caller)
        {
            if (node.Call is { ImportedMetadataName: null } call)
            {
                if (!callers.TryGetValue(call.Step, out var dependents))
                {
                    callers.Add(call.Step, dependents = []);
                }
                dependents.Add(caller);
            }
            foreach (var child in node.FlowChildren)
            {
                AddCallers(child, caller);
            }
        }
    }

    // Reporting and effective severity checks share these selectors. Resolving every
    // diagnostic adds work to unrelated edits.
    private static bool NeedsAuthoredLocation(DiagnosticInfo issue)
        => issue.DescriptorId == Errors.CollectionForEach.Id
        || issue.DescriptorId == Errors.ProofIgnoresAnswer.Id
        || issue.DescriptorId == Errors.HandwrittenContractNotUsed.Id
        || issue.DescriptorId == Errors.FallbackHandlesEveryError.Id
        || issue.DescriptorId == Errors.HandlerOnStepWithoutErrors.Id
        || issue.DescriptorId == Errors.ValidateWithoutErrors.Id
        || issue.DescriptorId == Errors.RetryNeverRetries.Id
        || issue.DescriptorId == Errors.ErrorSwitchWithoutCatchAll.Id
        || issue.DescriptorId == Errors.SharedConcurrentResource.Id
        || issue.DescriptorId == Errors.ParallelForEachWithoutAsynchronousWork.Id
        || issue.DescriptorId == Errors.RecoveryInsideWrapper.Id
        || issue.DescriptorId == Errors.IncompatibleMessageResponse.Id;

    // Store only the locations so unrelated tree edits can reuse the output.
    private static EquatableArray<(int Index, Location Site)> ResolveLocations(
        EquatableArray<DiagnosticInfo> diagnostics,
        Compilation compilation)
        => new(
            diagnostics
                .Select(static (issue, index) => (Issue: issue, Index: index))
                .Where(static item => NeedsAuthoredLocation(item.Issue))
                .Select(item => (item.Index, ResolveLocation(item.Issue.Location, compilation))));

    private static void ReportDiagnostics(
        SourceProductionContext context,
        EquatableArray<DiagnosticInfo> diagnostics,
        EquatableArray<(int Index, Location Site)> locations)
    {
        var locationIndex = 0;
        for (var i = 0; i < diagnostics.Count; i++)
        {
            var resolved =
                locationIndex < locations.Count && locations[locationIndex].Index == i
                    ? locations[locationIndex++].Site
                    : null;
            ReportDiagnostic(context, diagnostics[i], resolved);
        }
    }

    // Rejection callbacks pass the current syntax-tree location for mapping and diagnostic suppression.
    private static void ReportDiagnostic(
        SourceProductionContext context,
        DiagnosticInfo diagnostic,
        Location? resolved = null)
        => context.ReportDiagnostic(ToDiagnostic(diagnostic, resolved));

    // Keep the batch intact: fanning it out makes Roslyn visit the collected inputs
    // for every individual output when it records tracked steps.
    private IncrementalValueProvider<ImmutableArray<PlanRejectionChecks.Result>> CheckRejections(
        IncrementalValuesProvider<PlanNodeEmissionInfo> emissions)
        => emissions
            .Collect()
            .Combine(cache)
            .Combine(context.CompilationProvider)
            .Select(static (input, token) => input.Left.Right.Rejections.Read(input.Left.Left, input.Right, token));

    private static (DiagnosticInfo Diagnostic, Location Location) ReadMissingPlanDiagnostic(
        RecordGenerationInfo record,
        Compilation compilation)
    {
        var step = record.Contract.Identity;
        var name = step.DisplayName.Replace("@", "");
        var metadataName = step.Arity == 0 ? name : name + "`" + step.Arity;
        var location =
            KnownTypeSymbols
                .GetOrCreate(compilation)
                .FindSourceType(metadataName)
                ?.Locations.FirstOrDefault(site => site.SourceTree?.FilePath == record.Shape.SourceFile)
            ?? Location.None;
        return (PlanDiagnosticBuilder.Build(step, new("no liftable composition", null), location), location);
    }

    internal static Location ResolveLocation(LocationInfo? source, Compilation compilation)
    {
        if (source is not { } site)
        {
            return Location.None;
        }
        var tree = compilation.SyntaxTrees.FirstOrDefault(tree =>
            tree.FilePath == site.Path && tree.Length >= site.Span.End
        );
        return tree is null ? site.ToLocation() : Location.Create(tree, site.Span);
    }

    private static bool HasReportedError(EquatableArray<DiagnosticInfo> diagnostics, Compilation compilation)
        // Error-type diagnostics take precedence over copied-name checks, but do not replace binding errors.
        => diagnostics.Any(issue =>
            issue.DescriptorId != Errors.UnknownErrorType.Id
            && Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error
            && IsEffectiveError(
                ToDiagnostic(issue, NeedsAuthoredLocation(issue) ? ResolveLocation(issue.Location, compilation) : null),
                compilation)
        );

    // No setting lowers an error, but a SuppressMessage attribute can still hide it.
    private static bool IsEffectiveError(Diagnostic error, Compilation compilation)
        => CompilationWithAnalyzers
            .GetEffectiveDiagnostics([error], compilation)
            .Any(static issue => !issue.IsSuppressed);

    internal static Diagnostic ToDiagnostic(DiagnosticInfo diagnostic, Location? resolved)
        => Diagnostic.Create(
            Errors.GetDescriptor(diagnostic.DescriptorId),
            resolved ?? diagnostic.Location.ToLocation(),
            diagnostic.AdditionalLocations.Select(static location => location.ToLocation()),
            diagnostic.Properties.ToRoslyn(diagnostic.DescriptorId),
            diagnostic.Arguments.ToArray());

    private static (
        EquatableArray<StepIdentityInfo> All,
        EquatableArray<StepIdentityInfo> Unreported) FindUnavailablePlans(
        ImmutableArray<(StepIdentityInfo Step, EquatableArray<StepIdentityInfo> Edges)> entries,
        ImmutableArray<StepIdentityInfo> reported,
        CancellationToken cancellationToken)
    {
        var rejected = new HashSet<StepIdentityInfo>(reported);
        var candidates = new HashSet<StepIdentityInfo>(entries.Select(static entry => entry.Step));
        var unreported = new HashSet<StepIdentityInfo>();
        var callers = new Dictionary<StepIdentityInfo, List<StepIdentityInfo>>();
        var missing = new HashSet<StepIdentityInfo>();
        var pending = new Queue<StepIdentityInfo>();
        foreach (var (step, edges) in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var callee in edges)
            {
                if (!callers.TryGetValue(callee, out var dependents))
                {
                    callers.Add(callee, dependents = []);
                }
                dependents.Add(step);
                if ((!candidates.Contains(callee) || rejected.Contains(callee)) && missing.Add(callee))
                {
                    pending.Enqueue(callee);
                    if (!rejected.Contains(callee))
                    {
                        unreported.Add(callee);
                    }
                }
            }
        }

        // Propagate from missing callees, not from roots. A recursive component
        // is publishable as long as none of its dependencies is missing.
        while (pending.Count != 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!callers.TryGetValue(pending.Dequeue(), out var dependents))
            {
                continue;
            }
            foreach (var caller in dependents)
            {
                if (missing.Add(caller))
                {
                    pending.Enqueue(caller);
                }
            }
        }
        return (Sort(missing), Sort(unreported));

        static EquatableArray<StepIdentityInfo> Sort(HashSet<StepIdentityInfo> steps)
            => new(
                steps
                    .OrderBy(static step => step.DisplayName, StringComparer.Ordinal)
                    .ThenBy(static step => step.Arity));
    }
}
