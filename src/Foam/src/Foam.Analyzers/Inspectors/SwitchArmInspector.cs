using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Reads the tests that lead to the arms of a switch. Lowering states them again for each arm that it copies, so an arm
/// names only those arms before it that can change what C# knows about null there. With all of them, the text of a
/// switch with guards would grow with the square of its arms. Guards that all differ still do that.
/// </summary>
internal sealed class SwitchArmInspector
{
    private readonly SwitchExpressionArmSyntax[] _arms;
    private readonly SwitchArmTestInfo[] _tests;
    private readonly int[] _repetitions;
    private readonly SemanticModel _model;
    private readonly CancellationToken _cancellationToken;

    private SwitchArmInspector(
        SwitchExpressionSyntax match,
        int methodStart,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        _model = model;
        _cancellationToken = cancellationToken;
        _arms = [.. match.Arms];
        _tests = [.. _arms.Select(arm => ReadTest(arm, methodStart))];
        _repetitions = FindRepetitions();
    }

    public static EquatableArray<SwitchArmTestInfo> Read(
        SwitchExpressionSyntax match,
        SwitchOperandsInfo operands,
        int methodStart,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var inspector = new SwitchArmInspector(match, methodStart, model, cancellationToken);
        return new(
            operands.UnwrappedSubject is null
                ? inspector.ReadTests()
                : inspector.ReadErrorTests(operands.SubjectUses));
    }

    private static SwitchArmTestInfo ReadTest(SwitchExpressionArmSyntax arm, int methodStart)
    {
        List<ConditionVariableInfo>? variables = null;
        List<ConditionUseInfo>? uses = null;
        OperandInspector.ReadTest(arm.Pattern, methodStart, ref variables, ref uses);
        if (arm.WhenClause is { } guard)
        {
            OperandInspector.ReadTest(guard.Condition, methodStart, ref variables, ref uses);
        }

        var start = arm.Pattern.SpanStart;
        var end = (arm.WhenClause ?? (SyntaxNode)arm.Pattern).Span.End;
        return new(new(start - methodStart, end - start))
        {
            Guard = arm.WhenClause is { Span: var span } ? new(span.Start - methodStart, span.Length) : default,
            IsEmpty = arm is { Pattern: DiscardPatternSyntax, WhenClause: null },
            Variables = variables is null ? default : new(variables),
            Uses = uses is null ? default : new(uses)
        };
    }

    // Without a guard, only an arm that can take null says something about the arms after it.
    private IEnumerable<SwitchArmTestInfo> ReadTests()
    {
        var before = new List<int>();
        for (var i = 0; i < _arms.Length; i++)
        {
            yield return _tests[i] with
            {
                Before = new(
                    before.Where(earlier =>
                        _arms[earlier].WhenClause is null
                        || _repetitions[earlier] >= i && !AreDisjoint(earlier, i)
                    ))
            };
            if (_arms[i].WhenClause is not null || _arms[i].Pattern.DescendantNodesAndSelf().Any(CanTakeNull))
            {
                before.Add(i);
            }
        }
    }

    // A pattern matches only null (true) or all non-null values (false) if its optional type test is total.
    public static (bool? MatchesNull, TypeSyntax? Type) ReadNullMatch(PatternSyntax pattern)
    {
        switch (pattern)
        {
            case ParenthesizedPatternSyntax inner:
                return ReadNullMatch(inner.Pattern);
            case UnaryPatternSyntax not:
                var (matchesNull, type) = ReadNullMatch(not.Pattern);
                return (!matchesNull, type);
            case ConstantPatternSyntax constant when IsNull(constant):
                return (true, null);
            case RecursivePatternSyntax
            {
                Type: null,
                PositionalPatternClause: null,
                PropertyPatternClause.Subpatterns.Count: 0
            }:
                return (false, null);
            case DeclarationPatternSyntax declaration:
                return (false, declaration.Type);
            case TypePatternSyntax typePattern:
                return (false, typePattern.Type);
            case ConstantPatternSyntax { Expression: TypeSyntax possibleType }:
                return (false, possibleType);
            default:
                return default;
        }
    }

    private static bool IsNull(ConstantPatternSyntax pattern)
        => SymbolExtensions.Unwrap(pattern.Expression).IsKind(SyntaxKind.NullLiteralExpression);

    private bool CanTakeNull(SyntaxNode part)
        => part.RawKind is (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.NotPattern
        || part is ConstantPatternSyntax constant
            && _model.GetConstantValue(constant.Expression, _cancellationToken) is { HasValue: true, Value: null };

    // The generated code has the error under another type, so the statement leaves the patterns out when no guard needs
    // them. A guard proves nothing after an arm that also fails for its pattern, unless the later arm takes such
    // errors.
    private IEnumerable<SwitchArmTestInfo> ReadErrorTests(EquatableArray<ConditionUseInfo> subjectUses)
    {
        var before = new List<int>();
        for (var i = 0; i < _arms.Length; i++)
        {
            var pattern = _arms[i].Pattern;
            var readsPattern = ReadsPattern(i);
            var canStatePattern = CanState(pattern) && !(readsPattern && TakesEveryError(pattern));
            var earlier = before
                .Where(item =>
                    _repetitions[item] >= i
                    && (
                        TakesEveryError(_arms[item].Pattern)
                        || canStatePattern && !TakesEveryError(pattern) && !AreDisjoint(item, i))
                )
                .ToArray();
            var hasGuard = StatesGuard(i) && (!readsPattern || canStatePattern);
            yield return _tests[i] with
            {
                Span = hasGuard ? _tests[i].Span : new(_tests[i].Span.Start, pattern.Span.Length),
                Guard = hasGuard ? _tests[i].Guard : default,
                IsEmpty = !hasGuard,
                Before = new(earlier),
                NeedsErrorPatterns =
                    hasGuard && readsPattern || earlier.Any(item => !TakesEveryError(_arms[item].Pattern))
            };
            if (hasGuard && canStatePattern)
            {
                before.Add(i);
            }
        }

        bool StatesGuard(int index)
        {
            var guard = _tests[index].Guard;
            var uses = _tests[index].Uses.Where(use => guard.Contains(use.Span)).ToArray();
            return uses.Length != 0 && !uses.Any(use => subjectUses.Any(item => item.Name == use.Name));
        }
    }

    private static bool TakesEveryError(PatternSyntax pattern) => pattern is DiscardPatternSyntax or VarPatternSyntax;

    // The statement tests an object, which has the members of an error only below a type.
    private static bool CanState(PatternSyntax pattern)
        => pattern switch
        {
            ParenthesizedPatternSyntax inner => CanState(inner.Pattern),
            UnaryPatternSyntax inner => CanState(inner.Pattern),
            BinaryPatternSyntax both => CanState(both.Left) && CanState(both.Right),
            RecursivePatternSyntax { Type: null } => false,
            VarPatternSyntax { Designation: ParenthesizedVariableDesignationSyntax } => false,
            _ => pattern
                is DiscardPatternSyntax
                    or VarPatternSyntax
                    or DeclarationPatternSyntax
                    or TypePatternSyntax
                    or RecursivePatternSyntax
                    or ConstantPatternSyntax
        };

    private bool ReadsPattern(int index)
    {
        var (guard, variables, uses) = (_tests[index].Guard, _tests[index].Variables, _tests[index].Uses);
        return variables.Any(variable =>
            !guard.Contains(variable.Identifier)
            && uses.Any(use => guard.Contains(use.Span) && use.Name == variable.Name)
        );
    }

    // The next arm that says the same about null and takes every value of this one. What an arm says does not depend on
    // the state before it, so the later arm makes the earlier one superfluous.
    private int[] FindRepetitions()
    {
        string?[] shapes =
        [
            .. _arms.Select(arm => arm.WhenClause is { } guard ? ReadShape(guard.Condition) : null)
        ];
        return [.. _arms.Select((arm, i) => FindRepetition(arm.Pattern, i))];

        int FindRepetition(PatternSyntax pattern, int index)
        {
            var next = index + 1;
            while (next < shapes.Length
                && (
                    shapes[index] is null
                    || shapes[next] != shapes[index]
                    || !SyntaxFactory.AreEquivalent(pattern, _arms[next].Pattern)
                        && !PatternRelations.IsIncluded(pattern, _arms[next].Pattern, _model, _cancellationToken)))
            {
                next++;
            }
            return next;
        }
    }

    // The guard without the values of its literals, which make no difference to what it says about null. They do in a
    // constant condition such as 1 > 2, because C# leaves out the part that never runs.
    private string ReadShape(ExpressionSyntax guard)
    {
        var hasConstantCondition = guard
            .DescendantNodesAndSelf()
            .OfType<BinaryExpressionSyntax>()
            .Any(part => _model.GetConstantValue(part, _cancellationToken).Value is bool);
        return hasConstantCondition
            ? guard.ToString()
            : string.Join(
                " ",
                guard
                    .DescendantTokens()
                    .Select(static token =>
                        token.RawKind
                            is (int)SyntaxKind.NumericLiteralToken
                                or (int)SyntaxKind.StringLiteralToken
                                or (int)SyntaxKind.CharacterLiteralToken
                            ? $"<{token.Value?.GetType().Name}>"
                            : token.Text
                    ));
    }

    private bool AreDisjoint(int first, int second)
        => PatternRelations.AreDisjoint(_arms[first].Pattern, _arms[second].Pattern, _model, _cancellationToken);
}
