using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Reuses a rejected plan's diagnostic decision for the same authored tree and declaration surface.
/// </summary>
internal sealed class PlanRejectionChecks
{
    private readonly ConditionalWeakTable<SyntaxTree, ConcurrentDictionary<StepIdentityInfo, CachedCheck>> _checks =
        new();

    public ImmutableArray<Result> Read(
        ImmutableArray<PlanNodeEmissionInfo> emissions,
        Compilation compilation,
        CancellationToken cancellationToken)
    {
        if (emissions.IsEmpty)
        {
            return [];
        }

        var results = new Result[emissions.Length];
        var pending = new List<PendingCheck>();
        for (var i = 0; i < emissions.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var emission = emissions[i];
            var rejection = emission.Rejection!.Value;
            var site = rejection.Location;
            var tree = site?.Path is { } path ? PlanNodeSemanticInspector.FindUniqueTree(compilation, path) : null;
            var cache = tree is not null && tree.Length >= site!.Value.Span.End ? _checks.GetOrCreateValue(tree) : null;
            var input = new CheckInput(rejection, emission.BindingErrors);
            if (cache is not null
                && cache.TryGetValue(emission.Step, out var previous)
                && previous.Input == input)
            {
                results[i] = previous.Result;
            }
            else
            {
                pending.Add(new(i, emission.Step, input, tree, cache));
            }
        }

        if (pending.Count == 0)
        {
            return ImmutableArray.Create(results);
        }

        // Roslyn creates a source suppression context for every call. Share one across each
        // batch of cache misses, rather than building it for every individual diagnostic.
        // Error-type diagnostics do not replace binding errors.
        var earlierErrors = EffectiveErrors(
            pending
                .Where(item => CanUseEarlierError(item.Input))
                .SelectMany(item => item.Input.BindingErrors)
                .Where(issue =>
                    issue.DescriptorId != Errors.UnknownErrorType.Id
                    && Errors.GetDescriptor(issue.DescriptorId).DefaultSeverity == DiagnosticSeverity.Error
                )
                .Select(issue => RecordGenerator.ToDiagnostic(issue, resolved: null)),
            compilation);
        var reports = new List<(PendingCheck Check, Diagnostic Report)>();
        foreach (var check in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (check.Input.Rejection.Reason == "projection contains yield"
                || CanUseEarlierError(check.Input)
                    && check.Input.BindingErrors.Any(issue =>
                        earlierErrors.Contains((issue.DescriptorId, issue.Location.ToLocation()))
                    ))
            {
                Complete(check, new(check.Step, HasError: true, Report: null));
                continue;
            }

            var site = check.Input.Rejection.Location;
            var location =
                site is not { } source ? Location.None
                : check.Tree is { } tree && tree.Length >= source.Span.End ? Location.Create(tree, source.Span)
                : RecordGenerator.ResolveLocation(site, compilation);
            var issue = PlanDiagnosticBuilder.Build(check.Step, check.Input.Rejection, location);
            reports.Add((check, RecordGenerator.ToDiagnostic(issue, location)));
        }

        var effectiveReports = EffectiveErrors(reports.Select(report => report.Report), compilation);
        foreach (var (check, report) in reports)
        {
            Complete(check, new(check.Step, effectiveReports.Contains((report.Id, report.Location)), report));
        }
        return ImmutableArray.Create(results);

        void Complete(PendingCheck check, Result result)
        {
            results[check.Index] = result;
            if (check.Cache is { } cache)
            {
                cache[check.Step] = new(check.Input, result);
            }
        }
    }

    private static bool CanUseEarlierError(CheckInput input)
        => input.Rejection.Reason
            is not (
                "statements before return"
                or "step-returning helper"
                or "method syntax or directives"
                or TypeNameDiagnostic.FileLocal
                or TypeNameDiagnostic.Anonymous
                or TypeNameDiagnostic.Dynamic)
        || input.Rejection.Reason == "step-returning helper"
            && input.BindingErrors.Any(issue =>
                issue.DescriptorId == Errors.StepReturningHelper.Id
                // The call is ambiguous between a step and the helper, or the helper hides the step.
                || (
                    issue.DescriptorId == Errors.AmbiguousStep.Id
                    || issue.Properties.Rejects(ConditionAnalysis.HiddenStepRejection))
                    && issue.Location == input.Rejection.Location
            );

    // No setting lowers an error, but a SuppressMessage attribute can still hide it.
    private static HashSet<(string Id, Location Location)> EffectiveErrors(
        IEnumerable<Diagnostic> errors,
        Compilation compilation)
        => [with(
            CompilationWithAnalyzers
                .GetEffectiveDiagnostics(errors, compilation)
                .Where(static error => !error.IsSuppressed)
                .Select(static error => (error.Id, error.Location)))];

    internal readonly record struct Result(StepIdentityInfo Step, bool HasError, Diagnostic? Report);

    private readonly record struct CheckInput(
        PlanNodeRejectionInfo Rejection,
        EquatableArray<DiagnosticInfo> BindingErrors);

    private readonly record struct CachedCheck(CheckInput Input, Result Result);

    private readonly record struct PendingCheck(
        int Index,
        StepIdentityInfo Step,
        CheckInput Input,
        SyntaxTree? Tree,
        ConcurrentDictionary<StepIdentityInfo, CachedCheck>? Cache);
}
