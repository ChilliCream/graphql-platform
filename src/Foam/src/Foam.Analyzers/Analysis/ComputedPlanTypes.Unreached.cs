using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

// C# checks neither assignments nor null values in code that it never reaches. A copy of that code stands in a method
// of its own, where C# would check them again. A condition such as 'x > 0 && false' or a pattern on a constant has only
// one outcome without being a constant, so the analysis of C# decides.
internal partial class ComputedPlanTypes
{
    /// <summary>
    /// The branches and switch arms that C# never reaches, relative to the method start. Read fills them.
    /// </summary>
    public EquatableArray<TextSpan> UnreachedCode { get; private set; }

    /// <summary>
    /// The variables of a condition that C# does not count as assigned at the start of a branch, and that no reached
    /// code of the branch reads, by the start of the branch. Read fills them.
    /// </summary>
    public EquatableArray<(int Branch, int Declaration)> UnassignedVariables { get; private set; }

    private void ReadUnreachedCode()
    {
        var unreached = new List<TextSpan>();
        var unassigned = new List<(int Branch, int Declaration)>();
        foreach (var node in method.DescendantNodes())
        {
            switch (node)
            {
                case ConditionalExpressionSyntax { Condition: var condition } conditional:
                    if (ReadOutcome(condition) is { } outcome)
                    {
                        unreached.Add(Relative((outcome ? conditional.WhenFalse : conditional.WhenTrue).Span));
                    }
                    unassigned.AddRange(FindUnassigned(condition, conditional.WhenTrue, holds: true));
                    unassigned.AddRange(FindUnassigned(condition, conditional.WhenFalse, holds: false));
                    break;
                case SwitchExpressionSyntax match:
                    unreached.AddRange(FindUnreachedArms(match).Select(arm => Relative(arm.Expression.Span)));
                    break;
                case SwitchExpressionArmSyntax { WhenClause.Condition: var guard } arm:
                    unassigned.AddRange(FindUnassigned(guard, arm.Expression, holds: true));
                    break;
            }
        }
        UnreachedCode = unreached.Count == 0 ? default : new(unreached);
        UnassignedVariables = unassigned.Count == 0 ? default : new(unassigned);
    }

    // Only a guard, or a pattern on a constant, can exclude an arm that C# accepts.
    private IEnumerable<SwitchExpressionArmSyntax> FindUnreachedArms(SwitchExpressionSyntax match)
    {
        var subject = match.GoverningExpression;
        var isConstant = model.GetConstantValue(subject, cancellationToken).HasValue;
        var isDecided = false;
        foreach (var arm in match.Arms)
        {
            var matches =
                arm.Pattern
                    is DiscardPatternSyntax
                        or VarPatternSyntax { Designation: not ParenthesizedVariableDesignationSyntax }
                    ? true
                : isConstant ? ProbeOutcome($"({subject}) is {arm.Pattern}", [])
                : null;
            var holds = arm.WhenClause is { } guard ? ReadOutcome(guard.Condition) : true;
            if (isDecided || matches == false || holds == false)
            {
                yield return arm;
            }
            isDecided |= matches == true && holds == true;
        }
    }

    // The only outcome that C# lets the condition have, or null when it can have both or when that is not known.
    private bool? ReadOutcome(ExpressionSyntax condition)
    {
        if (model.GetConstantValue(condition, cancellationToken) is { HasValue: true, Value: bool constant })
        {
            return constant;
        }

        // Only a pattern or a constant operand can decide a condition that is not a constant.
        return
            condition.DescendantNodesAndSelf(IsEvaluated).Any(CanDecide) && ReadSlots(condition) is { } slots
                ? ProbeOutcome(condition.ToString(), slots)
                : null;

        bool CanDecide(SyntaxNode node)
            => node is PatternSyntax
            || node is ExpressionSyntax part
                && model.GetConstantValue(part, cancellationToken) is { HasValue: true, Value: bool };
    }

    private bool? ProbeOutcome(string condition, List<Slot> slots)
    {
        return IsUnreached($"({condition})") ? false
            : IsUnreached($"!({condition})") ? true
            : null;

        // C# takes no null value from code that it never reaches.
        bool IsUnreached(string test)
            => BindProbe(
                    "<TResult>(global::System.Func<TResult> projection)",
                    $"() => (string?)null is var __foamNull && {test} ? __foamNull : \"\"",
                    slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"))
                is { TypeArgumentNullableAnnotations: { Length: 1 } annotations }
            && annotations[0] == NullableAnnotation.NotAnnotated;
    }

    // The variables that the condition declares and that C# does not count as assigned where the branch starts. One
    // that the branch reads in code that C# reaches is an error of the authored code, which the copy must not hide. The
    // branch runs when the condition holds or when it does not.
    private IEnumerable<(int Branch, int Declaration)> FindUnassigned(
        ExpressionSyntax condition,
        ExpressionSyntax branch,
        bool holds)
    {
        var variables = condition
            .DescendantNodesAndSelf(IsEvaluated)
            .OfType<SingleVariableDesignationSyntax>()
            .ToArray();
        if (variables.Length == 0
            || !HasCertainFlow(condition, holds)
            || model.AnalyzeDataFlow(branch)
                is not { Succeeded: true, DefinitelyAssignedOnEntry: var assigned, DataFlowsIn: var read })
        {
            return [];
        }

        return variables
            .Where(variable =>
                model.GetDeclaredSymbol(variable, cancellationToken) is { } symbol
                && !assigned.Contains(symbol, SymbolEqualityComparer.Default)
                && !read.Contains(symbol, SymbolEqualityComparer.Default)
            )
            .Select(variable => (branch.SpanStart - method.SpanStart, variable.SpanStart - method.SpanStart));
    }

    // A value without a type can hide from C# that the condition assigns a variable. A single pattern assigns its
    // variables when it matches, whatever it tests. C# takes two types that it does not know for unrelated ones, so a
    // pattern with an unknown part can seem to match nothing and to assign nothing.
    private bool HasCertainFlow(ExpressionSyntax condition, bool holds)
        => SymbolExtensions.Unwrap(condition)
            is IsPatternExpressionSyntax { Expression: var tested, Pattern: var pattern }
        && !tested.DescendantNodesAndSelf().OfType<SingleVariableDesignationSyntax>().Any()
            ? holds != AssignsWhenTrue(pattern) || !HasUnknownPart(pattern)
            : !HasUnknownPart(condition) && !UnboundValues.IsUncertain(model, condition, cancellationToken);

    private static bool AssignsWhenTrue(PatternSyntax pattern)
        => pattern switch
        {
            ParenthesizedPatternSyntax inner => AssignsWhenTrue(inner.Pattern),
            UnaryPatternSyntax negated => !AssignsWhenTrue(negated.Pattern),
            _ => true
        };

    // A member that C# does not find, such as one of an unknown base, leaves only the pattern for it without a type.
    private bool HasUnknownPart(SyntaxNode code)
        => code.DescendantNodesAndSelf(IsEvaluated)
            .Any(node =>
                node is ExpressionSyntax or PatternSyntax
                && model.GetTypeInfo(node, cancellationToken).Type is { TypeKind: TypeKind.Error }
            );

    private static bool IsEvaluated(SyntaxNode node) => node is not AnonymousFunctionExpressionSyntax;
}
