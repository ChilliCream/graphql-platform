using System.Globalization;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Orders diagnostic alternatives by proximity and limits only their textual presentation.
/// </summary>
internal static class DiagnosticChoices
{
    private const int Limit = 5;

    public static IEnumerable<StepIdentityInfo> Sort(IEnumerable<StepIdentityInfo> choices, string owner)
        => choices
            .Distinct()
            .OrderBy(choice => Distance(owner, choice.Namespace))
            .ThenBy(Identity, StringComparer.Ordinal);

    public static string Identity(StepIdentityInfo step)
        => step.DisplayName + (step.Arity == 0 ? "" : "<" + new string(',', step.Arity - 1) + ">");

    public static IEnumerable<string> DisplayNames(IEnumerable<StepIdentityInfo> identities)
    {
        var steps = identities.ToArray();
        var names = steps
            .Distinct()
            .GroupBy(static step => step.Name)
            .ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);
        return steps.Select(step => names[step.Name] == 1 ? step.Name : Identity(step));
    }

    public static string? AuthoredText(DeclarationInfo owner, LocationInfo location)
    {
        if (owner.Body?.Authored is not { } authored || location.Path != authored.OriginalPath)
        {
            return null;
        }
        var start = location.Span.Start - authored.Start;
        return start >= 0 && location.Span.Length > 0 && location.Span.Length <= authored.Method.Length - start
            ? authored.Method.Substring(start, location.Span.Length)
            : null;
    }

    public static string Factory(StepIdentityInfo step)
        => (step.Namespace.Length == 0 ? "global::" : "global::" + step.Namespace + ".") + "Steps." + step.Name;

    public static string List(IEnumerable<string> values)
    {
        var entries = values.ToArray();
        var displayed = string.Join(", ", entries.Take(Limit).Select(static entry => $"'{entry}'"));
        return entries.Length == 0 ? DiagnosticChoices_List_None : ListWithRemaining(displayed, entries.Length);
    }

    public static string ListWithRemaining(string displayed, int count)
        => count > Limit
            ? string.Format(
                CultureInfo.InvariantCulture,
                DiagnosticChoices_ListWithRemaining_Truncated,
                displayed,
                count - Limit)
            : displayed;

    public static string QualifyCall(CallOperationInfo operation, EquatableArray<StepIdentityInfo> choices)
    {
        if (operation.Source is { } source
            && SyntaxFactory.ParseExpression(source) is InvocationExpressionSyntax call
            && (call.Expression is SimpleNameSyntax || call.Expression is MemberAccessExpressionSyntax)
            && operation.Extension is null
            && choices.All(choice => choice.Arity == (operation.FactoryArity ?? 0))
            && choices.Select(Factory).Distinct(StringComparer.Ordinal).Count() == choices.Count)
        {
            var name = call.Expression is MemberAccessExpressionSyntax member
                ? member.Name
                : (SimpleNameSyntax)call.Expression;
            return string.Format(
                DiagnosticChoices_QualifyCall_GuideQualified,
                List(
                    choices.Select(choice =>
                        Factory(choice) + name.ToString().Substring(name.Identifier.Text.Length) + call.ArgumentList
                    )));
        }
        return DiagnosticChoices_QualifyCall_Guide;
    }

    public static DiagnosticInfo WithRepair(DiagnosticInfo diagnostic, ContractRepair repair, StepContract[] steps)
    {
        var properties = diagnostic.Properties.ToRoslyn(diagnostic.DescriptorId);
        var builder = FoamDiagnosticBuilder
            .Create(Errors.GetDescriptor(diagnostic.DescriptorId), diagnostic.Location)
            .Step(properties["foam.step"]!)
            .Fact(repair.Fact)
            .Input(properties["foam.input"]!)
            .What(repair.What);
        if (repair.Found is { } found)
        {
            builder.Found(found);
        }
        if (repair is ContractRepair.Scope scope)
        {
            var calls = steps
                .Where(static step => step.Inputs.All(input => input.IsChild || input.Default is not null))
                .Select(step => $"{Factory(step.Identity)}({scope.Call})")
                .ToArray();
            if (calls.Length == 0)
            {
                builder.Guide(
                    string.Format(
                        DiagnosticChoices_WithRepair_Guide,
                        List(DisplayNames(steps.Select(static step => step.Identity)))));
            }
            else
            {
                builder.FixWithMessage(
                    calls.Length == 1 ? calls[0] : "",
                    string.Format(DiagnosticChoices_WithRepair_Fix, List(calls)));
            }
        }
        else if (repair is ContractRepair.Condition condition)
        {
            var calls = steps
                .SelectMany(step => CheckCalls(step, condition))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var names = List(DisplayNames(steps.Select(static step => step.Identity)));
            var advice =
                condition.Check.Value is null ? string.Format(DiagnosticChoices_WithRepair_GuideBind, names)
                : calls.Length == 0 ? string.Format(DiagnosticChoices_WithRepair_GuideRequiredInputs, names)
                : string.Format(DiagnosticChoices_WithRepair_GuideCalls, names, List(calls));
            builder.Guide(advice).Avoid(DiagnosticChoices_WithRepair_Avoid);
        }
        return builder.Build().WithCandidates(steps.Select(step => Identity(step.Identity))) with
        {
            AdditionalLocations = diagnostic.AdditionalLocations
        };
    }

    private static IEnumerable<string> CheckCalls(StepContract step, ContractRepair.Condition condition)
    {
        var target = condition.Check;
        if (target.Value is null || step.Arity != 0)
        {
            yield break;
        }
        foreach (var input in step.Inputs)
        {
            if (input.Requires.Count == 0
                && (!step.IsPrivateStep || input.OpenRequires.Count == 0)
                && StepContractIndex.Establishes(input, condition, step.IsPrivateStep)
                && step.Inputs.All(other =>
                    other == input
                    || other.Default is not null
                        && other.Requires.Count == 0
                        && (!step.IsPrivateStep || other.OpenRequires.Count == 0)
                ))
            {
                var prefix =
                    step.Inputs[0] == input
                        ? ""
                        : (
                            step.IsPrivateStep
                                ? CSharpIdentifier.Escape(input.Name)
                                : char.ToLowerInvariant(input.Name[0]) + input.Name.Substring(1)) + ": ";
                var factory =
                    (step.IsPrivateStep ? CSharpIdentifier.Escape(step.Name) : Factory(step.Identity)) + "(" + prefix;
                if (target.Continuation is not { } call)
                {
                    yield return factory + target.Value + ")";
                    continue;
                }
                var anchor = target.ConvertValue
                    ? $"global::Foam.Flow.Ok<{target.Type.DisplayName}>({target.Value})"
                    : $"global::Foam.Flow.Ok({target.Value})";
                var check = factory + target.Local + ")";
                yield return target.Style switch
                {
                    CompositionStyle.Query =>
                        $"(from {target.Local} in {anchor} where {check} from checkedResult in {call} select checkedResult)",
                    _ => new FixSuggestion.CheckBefore(anchor, target.Local, check, call, "checkedResult").Render(
                        target.Style)
                };
            }
        }
    }

    public static DiagnosticInfo WithCandidates(this DiagnosticInfo diagnostic, IEnumerable<string> choices)
        => diagnostic with
        {
            Properties = new(
                diagnostic
                    .Properties.ToRoslyn(diagnostic.DescriptorId)
                    .SetItem("foam.candidates", string.Join(";", choices)))
        };

    private static int Distance(string left, string right)
    {
        var a = left.Length == 0 ? [] : left.Split('.');
        var b = right.Length == 0 ? [] : right.Split('.');
        var common = 0;
        while (common < Math.Min(a.Length, b.Length) && a[common] == b[common])
        {
            common++;
        }
        return a.Length + b.Length - 2 * common;
    }
}
