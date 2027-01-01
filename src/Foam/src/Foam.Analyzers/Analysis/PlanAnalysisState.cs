using System.Globalization;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Holds the bound plan and accumulates diagnostics and dependencies across the walk.
/// Unlike <see cref="FlowState"/>, it is shared by all paths.
/// </summary>
internal class PlanAnalysisState(BoundPlan plan, CancellationToken cancellationToken)
{
    public BoundPlan Plan { get; set; } = plan;
    public DeclarationInfo ContainingStep { get; } = plan.Owner;
    public LocationInfo? PrivateCall { get; set; }
    public CancellationToken CancellationToken { get; } = cancellationToken;
    public List<DiagnosticInfo> Diagnostics { get; } = [];
    public HashSet<object>? ReportedResultChecks { get; set; }
    public HashSet<string>? UnnamedResultCheckFacts { get; set; }
    public Dictionary<(LocationInfo Site, string Fact), HashSet<LocationInfo>>? ResultCheckCalls { get; set; }

    /// <summary>
    /// Every proof that an answer of this plan can give, for the advice in a diagnostic. It does not say that one
    /// holds.
    /// </summary>
    public List<AnswerProof> AnswerProofs { get; } = [];

    public HashSet<(string Fact, string Scope)>? ClosedPrivateConditions { get; set; }

    /// <summary>
    /// The tested answers that prove a fact in a branch.
    /// </summary>
    public List<CountedAnswerInfo> CountedAnswers { get; } = [];

    public SortedSet<int>? SelectedSteps { get; set; }

    public SortedSet<string> Resources { get; set; } = [with(StringComparer.Ordinal)];
    public SortedSet<string>? Services { get; set; }
    public SortedSet<string>? OptionalResources { get; set; }
    public bool HasUnknownServices { get; set; }
    public bool HasUnreliableErrors { get; set; }
    public bool RecoversChild { get; set; }

    /// <summary>
    /// Whether a handler of the wrapper also succeeds after an error that does not come from the child.
    /// </summary>
    public bool RecoversMoreThanChild { get; set; }

    public FlowValue? ChildResult { get; set; }
    public HashSet<string>? Supplied { get; set; }
    public bool IsUnreachableRecovery { get; set; }
    public bool IsUnreachableContinuation { get; set; }

    public void IncludeDiagnostics(List<DiagnosticInfo>? diagnostics)
    {
        if (diagnostics is not null)
        {
            Diagnostics.AddRange(diagnostics);
        }
    }

    public FlowResult UnsupportedExpression(
        PlanOperationInfo operation,
        string expression,
        string syntaxKind,
        (string Reason, string? Factory)? handwrittenConstructorRejection = null)
        => Reject(
            FoamDiagnosticBuilder
                .Create(Errors.UnrecognizedPlanConstruct, operation.Location)
                .Step(Plan.Owner.Contract.DisplayName)
                .What(
                    string.Format(
                        PlanAnalysisState_UnsupportedExpression_What,
                        Plan.Owner.Contract.DisplayName,
                        expression))
                .Found(
                    handwrittenConstructorRejection?.Reason
                        ?? string.Format(PlanAnalysisState_UnsupportedExpression_Found, syntaxKind))
                .Guide(
                    handwrittenConstructorRejection switch
                    {
                        { Factory: { } factory } => string.Format(
                            PlanAnalysisState_UnsupportedExpression_GuideHandwrittenFactory,
                            factory),
                        { } => PlanAnalysisState_UnsupportedExpression_GuideHandwrittenConstructor,
                        null => PlanAnalysisState_UnsupportedExpression_Guide
                    })
                .Avoid(PlanAnalysisState_UnsupportedExpression_Avoid));

    public FlowResult Reject(FoamDiagnosticBuilder diagnostic)
    {
        Diagnostics.Add(diagnostic.Build());
        return FlowResult.Leaf(Unknown);
    }

    public static EquatableArray<string> Sorted(IEnumerable<string> types)
        => new(types.OrderBy(static t => t, StringComparer.Ordinal));

    public static string Short(string type) => type.Substring(type.LastIndexOf('.') + 1);

    public static string DisplayType(string type)
    {
        var arguments = type.IndexOf('<');
        var nameEnd = arguments < 0 ? type.Length - 1 : arguments;
        return type.Substring(type.LastIndexOf('.', nameEnd) + 1).Replace("global::", "");
    }

    public static string DisplayTypes(IEnumerable<string> types)
    {
        var names = types.Select(static type => type.Replace("global::", ""));
        var text = string.Join(", ", names.OrderBy(static name => name, StringComparer.Ordinal));
        return text.Length == 0 ? "none" : text;
    }

    public string DescribePath(LocationInfo location)
    {
        var line = (location.Lines.Start.Line + 1).ToString(CultureInfo.InvariantCulture);
        if (Plan.Owner.Body?.Location.Path is { } body
            && location.Path is { } source
            && source != body)
        {
            var file = Path.GetFileName(source);
            return AuthoredText(location) is { } call
                ? string.Format(PlanAnalysisState_DescribePath_PathAtFileLine, call, file, line)
                : string.Format(PlanAnalysisState_DescribePath_FileLine, file, line);
        }
        return AuthoredText(location) is { } text
            ? string.Format(PlanAnalysisState_DescribePath_PathAtLine, text, line)
            : $"line {line}";
    }

    public (string? Continuation, string Local) CheckContinuation(
        CallOperationInfo operation,
        CallArgumentInfo argument)
    {
        var local = "checkedValue";
        var authored = Plan.Owner.Body?.Authored?.Method;
        if (authored is not null)
        {
            while (authored.IndexOf(local, StringComparison.Ordinal) >= 0)
            {
                local += "_";
            }
        }
        var text = DiagnosticChoices.AuthoredText(Plan.Owner, operation.Location);
        if (operation.Arguments.Count != 1
            || operation.Extension is not null
            || operation.IsFactoryMethodGroup
            || text is null
            || argument.Value?.Binding is null && argument.Variable is null
            || SyntaxFactory.ParseExpression(text)
                is not (InvocationExpressionSyntax or ObjectCreationExpressionSyntax))
        {
            return (null, local);
        }
        var start = argument.Location.Span.Start - operation.Location.Span.Start;
        var end = start + argument.Location.Span.Length;
        return start >= 0 && end <= text.Length
            ? (text.Substring(0, start) + local + text.Substring(end), local)
            : (null, local);
    }

    public CompositionStyle ReadStyle(LocationInfo location)
    {
        if (Plan.Owner.Body?.Authored is not { } authored || AuthoredText(location) is null)
        {
            return CompositionStyle.Fluent;
        }
        // Parse only when reporting a repair. Apply the style detector to the original span in the method.
        var tree = CSharpSyntaxTree.ParseText("class Repair {" + authored.Method + "}");
        var method = tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        var start = method is null ? -1 : "class Repair {".Length + location.Span.Start - authored.Start;
        return start < 0 || start + location.Span.Length > tree.Length
            ? CompositionStyle.Fluent
            : CompositionStyleDetector.At(Location.Create(tree, new(start, location.Span.Length)));
    }

    // Diagnostic snippets can change layout; edit spans use the raw source above.
    public string? AuthoredText(LocationInfo location)
        => (
            DiagnosticChoices.AuthoredText(Plan.Owner, location)
            ?? (PrivateCall is null ? null : DiagnosticChoices.AuthoredText(ContainingStep, location)))
            is { } source
            ? DiagnosticSource.Quote(source)
            : null;
}
