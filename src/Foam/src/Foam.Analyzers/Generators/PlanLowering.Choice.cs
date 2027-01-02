using System.Globalization;
using System.Text;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Generators;

internal sealed partial class PlanLowering
{
    private LoweredNode? WriteSwitch(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        SwitchOperandsInfo match,
        PrepareContinuation next)
    {
        var failure = node is ChoiceOperationInfo { FailureBinding: { } name }
            ? scope.LastOrDefault(slot => slot.Name.TrimStart('@') == name && slot.Type == FailureType)
            : null;
        var selectorType = failure is null ? match.Subject.Type : "object";
        if (node.FlowChildren.Count != match.Results.Count
            || ReadPatterns(node, selectorType) is not { } patterns)
        {
            return null;
        }
        AddBranches(match, scope);
        var bodies = new List<LoweredNode>();
        var replaceSubject = failure is not null && match.UnwrappedSubject != failure.Name;
        var offset = replaceSubject ? 1 : 0;
        var changes = new TextChange[match.Results.Count + offset];
        if (replaceSubject)
        {
            changes[0] = new(match.Subject.Span, failure!.Name);
        }
        var tuple = PatternType(patterns);
        for (var i = 0; i < match.Results.Count; i++)
        {
            changes[i + offset] = new(match.Results[i], PatternValue(patterns, i));
        }
        var text = RewriteMappedExpression(match.Expression.Span, changes);
        var select = ChoiceFunction(
            "Switch",
            tuple,
            scope,
            match.Expression,
            text,
            failure,
            errorSwitchKeyword: match.Keyword,
            replaced: [.. changes.Select(static change => change.Span)]);
        return Capture(
            scope,
            new(tuple, node.MappedLocation),
            select,
            (selection, inner, _) =>
            {
                for (var i = 0; i < patterns.Length; i++)
                {
                    if (BuildArm(node.FlowChildren[i], type, inner, new(patterns[i], selection, next)) is not { } body)
                    {
                        return null;
                    }
                    bodies.Add(body);
                }
                var selected = Read(selection);
                var arm = Compute(
                    patterns.Any(static pattern => pattern.Length != 0) ? $"{selected}.Item1" : selected,
                    selection);
                var value = AddScalar("int", arm, node.MappedLocation);
                return AddSwitch(next.Type, value, bodies, node.MappedLocation);
            });
    }

    private LoweredNode? WritePatternConditional(
        PlanOperationInfo node,
        string type,
        IReadOnlyList<Slot> scope,
        ConditionalOperandsInfo conditional,
        PrepareContinuation next)
    {
        if (ReadPatterns(node, conditional.PatternSubject?.Type) is not { Length: 2 } patterns)
        {
            return null;
        }
        var condition = conditional.Condition;
        var tuple = PatternType(patterns);
        // A value that may be null only moves to its branch here, where the authored uses still report it.
        var test = ChoiceFunction(
            "Condition",
            tuple,
            scope,
            condition,
            $"{_text.ToString(condition.Span)} ? {PatternValue(patterns, 0, mayBeNull: true)} : {PatternValue(patterns, 1, mayBeNull: true)}");
        return Capture(
            scope,
            new(tuple, node.MappedLocation),
            test,
            (selection, inner, _) =>
            {
                var yes = BuildArm(node.FlowChildren[0], type, inner, new(patterns[0], selection, next));
                var no = BuildArm(node.FlowChildren[1], type, inner, new(patterns[1], selection, next));
                if (yes is null || no is null)
                {
                    return null;
                }
                var selected = Read(selection);
                var arm = patterns.Any(static pattern => pattern.Length != 0) ? $"{selected}.Item1" : selected;
                var value = AddComputed("bool", Compute($"{arm} == 0", selection));
                return AddConditional(next.Type, value, (yes, no), node.MappedLocation);
            });
    }

    private PatternSlot[][]? ReadPatterns(PlanOperationInfo node, string? selectorType)
    {
        var index = 1;
        var result = new PatternSlot[node.FlowChildren.Count][];
        for (var arm = 0; arm < result.Length; arm++)
        {
            var branch = node.FlowChildren[arm];
            var bindings = new List<PatternSlot>();
            if (branch is { FlowKind: Sequence, Form: PlanForm.Pattern })
            {
                foreach (var binding in branch.FlowChildren.Take(branch.FlowChildren.Count - 1))
                {
                    if (binding.LocalNames.Count != 1)
                    {
                        return null;
                    }
                    var name = binding.LocalNames[0];
                    var declaration = binding.LocalDeclarations[0];
                    // The arm needs the variable that it reads, or that is read after the whole choice.
                    if (branch.BranchBody is { } body
                        && node.Site is { } choice
                        && !source.References.Any(item =>
                            item.Declaration == declaration
                            && (body.Contains(item.Identifier.Start) || !choice.Contains(item.Identifier.Start))
                        ))
                    {
                        continue;
                    }
                    foreach (var variable in semantics.RejectedVariables)
                    {
                        if (variable.Declaration == declaration && binding.Site is { } site)
                        {
                            _rejection ??= new(variable.Reason, ReadLocation(site))
                            {
                                Detail = variable.Type
                            };
                            return null;
                        }
                    }
                    // A variable for a part of the value does not have the type of the selector, but 'object' takes any part.
                    var fallback =
                        binding.NamesPart && selectorType?.TrimEnd('?') is not ("object" or "global::System.Object")
                            ? null
                            : selectorType;
                    if ((ValueType(binding) ?? fallback) is not { } type)
                    {
                        return null;
                    }
                    bindings.Add(
                        new(CSharpIdentifier.Escape(name), type, ++index, binding.MappedLocation)
                        {
                            Declaration = declaration,
                            // Only code that never runs reads a variable that the branch does not assign.
                            IsUnassigned =
                                branch.Site is { } authored
                                && semantics.UnassignedVariables.Contains((authored.Start, declaration))
                        });
                }
            }
            result[arm] = bindings.ToArray();
        }
        return result;
    }

    private LoweredNode? BuildArm(
        PlanOperationInfo branch,
        string type,
        IReadOnlyList<Slot> scope,
        PatternArm arm,
        int index = 0)
    {
        var (bindings, selection, next) = arm;
        if (index == bindings.Length)
        {
            var body = branch.Form == PlanForm.Pattern ? branch.FlowChildren[branch.FlowChildren.Count - 1] : branch;
            return Prepare(body, type, scope, next);
        }
        var binding = bindings[index];
        var value = $"{Read(selection)}.Item{binding.Index.ToString(CultureInfo.InvariantCulture)}";
        return Capture(
            scope,
            new(binding.Type, binding.Location),
            Compute(value, selection),
            (_, inner, _) => BuildArm(branch, type, inner, arm, index + 1),
            (binding.Name, binding.Declaration));
    }

    private ScopedCompute ChoiceFunction(
        string operation,
        string type,
        IReadOnlyList<Slot> scope,
        OperandInfo expression,
        string rewritten,
        Slot? failure = null,
        string? selector = null,
        string? sourceUnion = null,
        string? originalFailure = null,
        TextSpan? errorSwitchKeyword = null,
        (string Local, string[] Spans)? rethrowSites = null,
        List<Slot>? capturedReads = null,
        IReadOnlyList<TextSpan>? replaced = null,
        IReadOnlyDictionary<int, int>? copiedOffsets = null)
    {
        var reads = Reads(expression.Span, scope);
        if (capturedReads is { Count: > 0 })
        {
            reads = [.. reads.Union(capturedReads)];
        }
        if (failure is not null)
        {
            if (!reads.Contains(failure))
            {
                reads = [.. reads, failure];
            }
            if (selector is null && originalFailure is null)
            {
                (selector, sourceUnion) = SourceUnion(failure);
            }
        }
        RejectHiddenVariable(expression, reads, replaced);
        var helper = UniqueName(HelperPrefix + operation);
        var inputs = PrivateInputs(expression, reads, out var nullFacts, replaced, copiedOffsets);
        var parameters = HelperParameters(
            reads.Select(read =>
                read != failure ? DeclareCopy(read)
                : originalFailure is null ? $"{selector} {read.Name}" : $"{read.Type} {originalFailure}"
            ),
            inputs);
        var span = _text.Lines.GetLinePositionSpan(expression.Span);
        _helpers.Add(
            new(
                $"private {type} {helper}{HelperTypeParameters}({parameters}){HelperConstraints}",
                DirectiveSpan(span, inclusiveEnd: true),
                rewritten)
            {
                NullFacts = nullFacts,
                SourceUnion = sourceUnion,
                ErrorSelectorType = sourceUnion is null ? null : selector,
                RethrowSpan =
                    selector is not null && errorSwitchKeyword is { } keyword && rethrowSites is null
                        ? SwitchKeywordSpan(keyword)
                        : null,
                RethrowSites = rethrowSites,
                Prologue =
                    originalFailure is null || selector is null
                        ? null
                        : $"var {failure!.Name} = {SelectorValue(originalFailure)};\n"
            });
        if (failure is null || originalFailure is not null)
        {
            return ComputeHelper(helper, reads, inputs);
        }
        return ComputeHelperCall(
            helper,
            reads,
            inputs,
            reads.Select(read => read != failure ? ReadArgument(read) : SelectorValue(Read(read))));

        string SelectorValue(string input)
            => sourceUnion is null ? $"{input}.Value" : $"{selector}.From({input}.Value)";
    }

    private string SwitchKeywordSpan(TextSpan keyword)
        => DirectiveSpan(_text.Lines.GetLinePositionSpan(keyword), inclusiveEnd: true);

    private (string Type, string? Declaration) SourceUnion(Slot failure)
    {
        if (failure.SourceErrors.Count == 0)
        {
            return ("object", null);
        }

        var name = UniquePlanMemberName("SourceErrors" + (++_sourceUnionCount).ToString(CultureInfo.InvariantCulture));
        var text = new StringBuilder();
        text.AppendLine("[global::System.Runtime.CompilerServices.Union]");
        text.AppendLine(
            $"private readonly struct {name}{HelperTypeParameters}"
                + " : global::System.Runtime.CompilerServices.IUnion"
                + HelperConstraints);
        text.AppendLine("{");
        foreach (var type in failure.SourceErrors)
        {
            text.AppendLine($"    public {name}({type} value) => Value = value;");
        }
        text.AppendLine("    public object Value { get; }");
        text.AppendLine($"    private {name}(object value, bool _) => Value = value;");
        text.AppendLine($"    internal static {name}{HelperTypeParameters} From(object value) => new(value, true);");
        text.Append('}');
        return (name + HelperTypeParameters, text.ToString());
    }

    private static string PatternType(PatternSlot[][] patterns)
    {
        var types = patterns.SelectMany(static arm => arm).Select(static binding => binding.Type).ToArray();
        return types.Length == 0 ? "int" : $"(int, {string.Join(", ", types)})";
    }

    // A variable from a dynamic value has a type without a null annotation, though it may be null.
    private string PatternValue(PatternSlot[][] patterns, int arm, bool mayBeNull = false)
    {
        var index = arm.ToString(CultureInfo.InvariantCulture);
        var values = patterns
            .SelectMany(
                (bindings, rank) =>
                    bindings.Select(binding =>
                        rank != arm || binding.IsUnassigned ? "default!"
                        : mayBeNull
                        || semantics.DynamicVariables.Any(variable => variable.Declaration == binding.Declaration)
                            ? binding.Name + "!" : binding.Name
                    ))
            .ToArray();
        return values.Length == 0 ? index : $"({index}, {string.Join(", ", values)})";
    }

    private readonly record struct PatternArm(PatternSlot[] Bindings, Slot Selection, PrepareContinuation Next);

    private sealed record PatternSlot(string Name, string Type, int Index, LocationInfo? Location)
    {
        public int Declaration { get; init; }

        public bool IsUnassigned { get; init; }
    }
}
