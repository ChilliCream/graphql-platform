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

    private readonly List<IncrementalValuesProvider<RecordGenerationInfo>> _rejectedDeclarations = [];
    private readonly List<IncrementalValueProvider<EquatableArray<StepIdentityInfo>>> _planErrors = [];
    private IncrementalValuesProvider<(
        StepIdentityInfo Owner,
        EquatableArray<DiagnosticInfo> Diagnostics)>? _privateFallbacks;

    public IncrementalValueProvider<ImmutableArray<StepContract>> GetInvalidContracts(
        IncrementalValuesProvider<InspectionInfo> inspections)
        => inspections
            .Where(static item => item.InvalidContract is not null && HasReportedError(item.Diagnostics))
            .Select(static (item, _) => item.InvalidContract!)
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
        _privateFallbacks = linked
            .Where(static plan => plan.RejectedOwnerDiagnostics.Count != 0)
            .Select(static (plan, _) => (plan.Output.Contract.Identity.PrivateOwner, plan.RejectedOwnerDiagnostics));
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

    public void AddAnalyzed(
        IncrementalValuesProvider<PlanAnalysisInfo> plans,
        string stage,
        IncrementalValueProvider<ImmutableArray<PlanAnalysisInfo>>? linked = null)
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
                                        || issue.Properties.Rejects(PlanAnalysis.GuardedStepValueRejection)
                                        || issue.Properties.Rejects(PrivateResultMethods.MethodGroupRejection)
                                    ))
                        })
                .WithTrackingName(stage),
            stage,
            linked);
    }

    public void Add(
        IncrementalValuesProvider<RecordGenerationInfo> records,
        string stage,
        IncrementalValueProvider<ImmutableArray<PlanAnalysisInfo>>? linked = null)
    {
        var planContext = context.CompilationProvider.Combine(cache);
        var semantics = records
            .Where(static record => record.Authored is not null && record.Plan is not null)
            .Combine(planContext)
            .Select(static (input, _) => input.Right.Right.GetPlanInput(input.Right.Left, input.Left))
            .Select(static (input, token) => input.Read(token))
            .WithTrackingName(stage + ".PlanNodeSemantics");
        // Use the linked batch, not the individual semantic reads: collecting those would make each draft
        // depend on every other plan's semantic stage when the generator records its steps.
        var drafts = linked is { } batch
            ? semantics
                .Combine(batch.Select(PlanLowering.NumberPrivateCalls))
                .Select(
                    static (pair, _) =>
                        (
                            pair.Left.Left,
                            pair.Left.Semantics,
                            Numbering: pair.Right.TryGetValue(pair.Left.Left.Contract.Identity, out var numbering)
                                ? numbering
                                : (PlanLowering.CallNumbering?)null))
                .Select(
                    static (item, _) =>
                        PlanLowering.Draft(item.Left, item.Left.Authored!, item.Semantics, item.Numbering))
            : semantics.Select(
                static (item, _) =>
                    PlanLowering.Draft(item.Left, item.Left.Authored!, item.Semantics, numbering: null));
        _drafts.Add(drafts.WithTrackingName(stage + ".PlanNodeDraft"));
        var rejectedDeclarations = records.Where(static record =>
            record.Shape.Kind == ExecutionMethodKind.Composition && (record.Authored is null || record.Plan is null)
        );
        _rejectedDeclarations.Add(rejectedDeclarations);
        var missingDiagnostics = rejectedDeclarations.Where(static record =>
            record is not RoundLimitedRecordGenerationInfo && !HasReportedError(record.BindingErrors)
        );
        context.RegisterSourceOutput(
            missingDiagnostics.Combine(context.CompilationProvider),
            static (production, pair) =>
            {
                var (issue, location) = ReadMissingPlanDiagnostic(pair.Left, pair.Right);
                ReportDiagnostic(production, issue, location);
            });
        _sources.Add(
            records
                .Select((record, _) => new RecordOutput(stage, record))
                .WithTrackingName(stage + ".Sources")
                .Collect());
    }

    public void RegisterOutput(
        string prefix,
        IncrementalValueProvider<ImmutableArray<StepContract>> invalidContracts,
        IncrementalValueProvider<bool> isUnsupportedVersion)
    {
        var collected = _sources.Aggregate(
            static (left, right) => left.Combine(right).Select(static (pair, _) => pair.Left.AddRange(pair.Right)));
        var suffixes = collected
            // Both plan prefixes use the same identity even when the verdict changes.
            .Select(static (items, _) => PlanHintNames.Collect(items))
            .Select(PlanHintNames.AssignSuffixes)
            .WithTrackingName("Foam.PlanHintSuffixes");
        foreach (var declarations in _rejectedDeclarations)
        {
            RegisterPlanOutput(
                declarations.Select(
                    static (record, _) =>
                        new PlanNodeEmissionInfo(record.Contract.Identity, null)
                        {
                            RejectedText = PlanLowering.Reject(record),
                            IsBlockedByReportedError = record.BindingErrors.Any(PrivateMethodDiagnostics.RejectsPlan)
                        }),
                suffixes);
        }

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
        var failures = _rejectedDeclarations
            .Select(static declarations =>
                declarations.Select(static (record, _) => record.Contract.Identity).Collect()
            )
            .Concat(
                _drafts.Select(static drafts =>
                    drafts
                        .Where(static draft => draft.Output.Rejection is not null)
                        .Select(static (draft, _) => draft.Output.Step)
                        .Collect()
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
        if (_privateFallbacks is { } fallbacks)
        {
            AddDiagnostics(
                fallbacks
                    .Combine(reported.Combine(unavailable))
                    .Where(static pair =>
                        pair.Right.Left.Contains(pair.Left.Owner) || pair.Right.Right.All.Contains(pair.Left.Owner)
                    )
                    .Select(static (pair, _) => pair.Left.Diagnostics));
        }
        foreach (var drafts in _drafts)
        {
            var output = drafts
                .Combine(unavailable)
                .Select(static (pair, _) => pair.Left.Bind(pair.Right.All, pair.Right.Unreported))
                .WithTrackingName("Foam.PlanNodeVerdict");
            RegisterPlanOutput(output, suffixes);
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
        var records = collected
            .Combine(planErrors)
            .Select(static (pair, token) => WithUnprojectableMessages(pair.Left, pair.Right, token))
            .Select(
                static (items, _) =>
                    items.Any(static item => item.Record.Contract.PrivateOwnerArity is not null)
                        ? items.Where(static item => item.Record.Contract.PrivateOwnerArity is null).ToImmutableArray()
                        : items);
        MochaModuleGenerator.Register(context, records);
        HotChocolateGenerator.Register(context, records, isUnsupportedVersion);
        StepListGenerator.Register(context, records);

        var scopeCompilation = records
            .Select(static (batch, _) => batch.Any(static item => item.Record.Contract.Supplies.Count != 0))
            .Combine(context.CompilationProvider)
            .Select(static (pair, _) => pair.Left ? pair.Right : null);
        var files = records
            .SelectMany((batch, token) => SourceBatch.Partition(prefix, batch, token))
            .WithTrackingName(prefix + ".Files");
        var exported = files
            .Combine(scopeCompilation)
            .Select(static (pair, token) => pair.Left.FilterScopeExports(pair.Right, token));

        context.RegisterSourceOutput(exported, s_sourceGenerator.Generate);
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

    private void RegisterPlanOutput(
        IncrementalValuesProvider<PlanNodeEmissionInfo> emissions,
        IncrementalValueProvider<ImmutableDictionary<StepIdentityInfo, int>> suffixes)
    {
        var files = emissions
            .Combine(suffixes)
            .Select(static (pair, _) => (Emission: pair.Left, Hint: PlanHintNames.Read(pair.Left, pair.Right)))
            .WithTrackingName("Foam.PlanFile");
        context.RegisterSourceOutput(
            files,
            static (production, file) => PlanLowering.Publish(production, file.Emission, file.Hint));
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
        || issue.DescriptorId == Errors.PrivateMethodUsage.Id
        || issue.DescriptorId == Errors.ProofIgnoresAnswer.Id
        || issue.DescriptorId == Errors.HandwrittenContractNotUsed.Id
        || issue.Properties.Rejects(PlanAnalysis.GuardedStepValueRejection)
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
        var locations = step.PrivateOwnerArity is null
            ? compilation.FindSourceStep(step)?.Locations ?? []
            : compilation
                .FindSourceStep(step.PrivateOwner)
                ?.GetMembers(step.Name)
                .OfType<IMethodSymbol>()
                .FirstOrDefault()
                ?.Locations
                ?? [];
        var location =
            locations.FirstOrDefault(site => site.SourceTree?.FilePath == record.Shape.SourceFile) ?? Location.None;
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

    internal static bool HasReportedError(EquatableArray<DiagnosticInfo> diagnostics)
        // Error-type diagnostics take precedence over copied-name checks, but do not replace binding errors.
        => diagnostics.Any(static issue =>
            issue.DescriptorId != Errors.UnknownErrorType.Id
            && Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error
        );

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
