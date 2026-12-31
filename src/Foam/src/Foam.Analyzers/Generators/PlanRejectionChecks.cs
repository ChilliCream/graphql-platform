using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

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
                continue;
            }

            results[i] = new(emission.Step, CreateReport(emission.Step, input, tree, compilation));
            cache?[emission.Step] = new(input, results[i]);
        }
        return ImmutableArray.Create(results);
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

    private static Diagnostic? CreateReport(
        StepIdentityInfo step,
        CheckInput input,
        SyntaxTree? tree,
        Compilation compilation)
    {
        if (input.Rejection.Reason is "projection contains yield" or PlanNodeSemanticInspector.AuthoredBindingError
            || CanUseEarlierError(input) && RecordGenerator.HasReportedError(input.BindingErrors))
        {
            return null;
        }

        var site = input.Rejection.Location;
        var location =
            site is not { } source ? Location.None
            : tree is not null && tree.Length >= source.Span.End ? Location.Create(tree, source.Span)
            : RecordGenerator.ResolveLocation(site, compilation);
        var issue = PlanDiagnosticBuilder.Build(step, input.Rejection, location);
        return RecordGenerator.ToDiagnostic(issue, location);
    }

    internal readonly record struct Result(StepIdentityInfo Step, Diagnostic? Report);

    private readonly record struct CheckInput(
        PlanNodeRejectionInfo Rejection,
        EquatableArray<DiagnosticInfo> BindingErrors);

    private readonly record struct CachedCheck(CheckInput Input, Result Result);
}
