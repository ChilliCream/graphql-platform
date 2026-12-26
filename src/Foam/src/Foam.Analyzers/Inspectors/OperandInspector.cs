using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Records what lowering reads from an authored operand, so that lowering does not read its syntax again.
/// </summary>
internal static class OperandInspector
{
    // The source of a continuation is an operation with operands of its own. Reading its names here
    // would walk the whole chain again at every link.
    public static OperandInfo ReadSource(SyntaxNode source, int methodStart)
        => new(Relative(source.Span, methodStart), ReadFlags(source));

    public static OperandInfo Read(SyntaxNode operand, int methodStart)
    {
        var names = default(ImmutableArray<string>);
        foreach (var node in operand.DescendantNodesAndSelf())
        {
            if (node is IdentifierNameSyntax identifier
                && ProjectionNames.IsReadName(identifier))
            {
                Add(ref names, identifier.Identifier.ValueText);
            }
        }
        return new(Relative(operand.Span, methodStart), ReadFlags(operand))
        {
            Names = names.IsDefault ? default : new(names)
        };
    }

    // An expression lowering copies as it is. The copy can need the null facts of the branches
    // around it, so this also records the names it declares.
    public static OperandInfo ReadExpression(ExpressionSyntax expression, int methodStart)
    {
        var names = default(ImmutableArray<string>);
        var otherNames = default(ImmutableArray<string>);
        // A lambda that is the whole operand declares its names for the operand itself.
        var canDeclare = expression is AnonymousFunctionExpressionSyntax;
        // Most arguments of a call are a single name. The walk allocates more than the rest of the operand.
        if (expression is IdentifierNameSyntax single)
        {
            Add(ref names, single.Identifier.ValueText);
        }
        else
        {
            foreach (var node in expression.DescendantNodesAndSelf())
            {
                if (node is IdentifierNameSyntax identifier)
                {
                    if (ProjectionNames.IsReadName(identifier))
                    {
                        Add(ref names, identifier.Identifier.ValueText);
                    }
                    else
                    {
                        Add(ref otherNames, identifier.Identifier.ValueText);
                    }
                }
                else if (node is SingleVariableDesignationSyntax or QueryClauseSyntax)
                {
                    // Outside a lambda, nothing else in an expression declares a name.
                    canDeclare = true;
                }
            }
        }

        return new(Relative(expression.Span, methodStart), ReadFlags(expression))
        {
            Names = names.IsDefault ? default : new(names),
            Declarations = canDeclare ? Relative(ProjectionNames.ReadDeclarations(expression), methodStart) : default,
            OtherNames = otherNames.IsDefault ? default : new(otherNames)
        };
    }

    public static SwitchOperandsInfo ReadSwitch(SwitchExpressionSyntax match, bool isErrorSwitch, int methodStart)
    {
        var results = new TextSpan[match.Arms.Count];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = Relative(match.Arms[i].Expression.Span, methodStart);
        }

        var subject = match.GoverningExpression;
        List<ConditionVariableInfo>? subjectVariables = null;
        List<ConditionUseInfo>? subjectUses = null;
        ReadTest(subject, methodStart, ref subjectVariables, ref subjectUses);
        return new(ReadExpression(match, methodStart), new(Relative(subject.Span, methodStart)))
        {
            Keyword = Relative(match.SwitchKeyword.Span, methodStart),
            SubjectFirstTokenEnd = subject.GetFirstToken().Span.End - methodStart,
            UnwrappedSubject = isErrorSwitch ? SymbolExtensions.Unwrap(subject).ToString() : null,
            Results = new(results),
            Tests = subjectVariables is not null
                ? default
                : new(
                    match.Arms.Select(arm =>
                        isErrorSwitch ? ReadErrorArmTest(arm, subjectUses, methodStart) : ReadArmTest(arm, methodStart)
                    )),
            SubjectUses = subjectUses is null ? default : new(subjectUses)
        };
    }

    private static SwitchArmTestInfo ReadArmTest(SwitchExpressionArmSyntax arm, int methodStart)
    {
        List<ConditionVariableInfo>? variables = null;
        List<ConditionUseInfo>? uses = null;
        ReadTest(arm.Pattern, methodStart, ref variables, ref uses);
        if (arm.WhenClause is { } guard)
        {
            ReadTest(guard.Condition, methodStart, ref variables, ref uses);
        }

        var end = (arm.WhenClause ?? (SyntaxNode)arm.Pattern).Span.End;
        return new(Relative(TextSpan.FromBounds(arm.Pattern.SpanStart, end), methodStart))
        {
            IsEmpty = arm is { Pattern: DiscardPatternSyntax, WhenClause: null },
            CanTakeNull =
                arm.WhenClause is not null
                || arm.Pattern.DescendantNodesAndSelf()
                    .Any(static node =>
                        node.RawKind is (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.NotPattern
                    ),
            Variables = variables is null ? default : new(variables),
            Uses = uses is null ? default : new(uses)
        };
    }

    // C# does not accept the patterns of an error switch outside the switch that lowering rewrites. A guard that does
    // not read the error still proves what it says about other values.
    private static SwitchArmTestInfo ReadErrorArmTest(
        SwitchExpressionArmSyntax arm,
        List<ConditionUseInfo>? subjectUses,
        int methodStart)
    {
        List<ConditionVariableInfo>? variables = null;
        List<ConditionUseInfo>? uses = null;
        if (arm.WhenClause is { } guard)
        {
            ReadTest(guard.Condition, methodStart, ref variables, ref uses);
        }

        var declared = ProjectionNames.ReadDeclarations(arm.Pattern);
        if (uses is null
            || uses.Any(use =>
                declared?.ContainsKey(use.Name) == true || subjectUses?.Any(item => item.Name == use.Name) == true
            ))
        {
            return new(default) { IsEmpty = true };
        }

        return new(Relative(arm.WhenClause!.Span, methodStart))
        {
            CanTakeNull = arm.Pattern is DiscardPatternSyntax,
            Variables = variables is null ? default : new(variables),
            Uses = new(uses)
        };
    }

    // A branch is copied away from its condition, so lowering states the condition again in the copy.
    // This records what that statement renames.
    public static ConditionalOperandsInfo ReadConditional(ConditionalExpressionSyntax conditional, int methodStart)
    {
        var condition = conditional.Condition;
        List<ConditionVariableInfo>? variables = null;
        List<ConditionUseInfo>? uses = null;
        ReadTest(condition, methodStart, ref variables, ref uses);
        return new(
            ReadExpression(condition, methodStart),
            Relative(conditional.WhenTrue.Span, methodStart),
            Relative(conditional.WhenFalse.Span, methodStart))
        {
            PatternSubject = condition is IsPatternExpressionSyntax match
                ? new(Relative(match.Expression.Span, methodStart))
                : null,
            Variables = variables is null ? default : new(variables),
            Uses = uses is null ? default : new(uses)
        };
    }

    private static void ReadTest(
        SyntaxNode test,
        int methodStart,
        ref List<ConditionVariableInfo>? variables,
        ref List<ConditionUseInfo>? uses)
    {
        var declarations = ProjectionNames.ReadDeclarations(test);
        foreach (var declared in declarations ?? [])
        {
            // A name declared inside a lambda stays local to it.
            foreach (var declaration in declared.Value.Where(static item => item.ConflictsWithParameter))
            {
                var isPatternVariable =
                    test.FindToken(declaration.Name.Start).Parent is SingleVariableDesignationSyntax;
                (variables ??= []).Add(new(declared.Key, Relative(declaration.Name, methodStart), isPatternVariable));
            }
        }

        foreach (var identifier in test.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            var name = identifier.Identifier.ValueText;
            if (!VariableReferences.IsVariableName(identifier)
                || declarations?.TryGetValue(name, out var declared) == true
                    && declared.Any(item => !item.ConflictsWithParameter && item.Scope.Contains(identifier.Span)))
            {
                continue;
            }

            (uses ??= []).Add(new(name, Relative(identifier.Span, methodStart), ReadUseFlags(identifier)));
        }
    }

    internal static ConditionUseFlags ReadUseFlags(IdentifierNameSyntax identifier)
    {
        var flags = identifier.FirstAncestorOrSelf<InterpolationSyntax>() is null
            ? ConditionUseFlags.None
            : ConditionUseFlags.Interpolated;
        // A qualifier and a constant pattern cannot refer to a variable either.
        if (SyntaxFacts.IsInTypeOnlyContext(identifier)
            || identifier.Parent is QualifiedNameSyntax
            || identifier.FirstAncestorOrSelf<ConstantPatternSyntax>() is not null)
        {
            return flags | ConditionUseFlags.TypeName;
        }

        var name = identifier.Identifier.ValueText;
        return identifier.Parent switch
        {
            MemberAccessExpressionSyntax access when access.Expression == identifier => flags
                | ConditionUseFlags.Receiver,
            AnonymousObjectMemberDeclaratorSyntax { NameEquals: null } => flags | ConditionUseFlags.AnonymousMember,
            ArgumentSyntax { NameColon: null, Parent: TupleExpressionSyntax tuple }
                when !SyntaxFacts.IsReservedTupleElementName(name)
                    && tuple.Arguments.Count(item =>
                        (item.NameColon?.Name.Identifier.ValueText ?? item.Expression.TryGetInferredMemberName())
                        == name
                    ) == 1 => flags | ConditionUseFlags.TupleElement,
            _ => flags
        };
    }

    // A call or an object creation, with what lowering reads when it rewrites it around a child.
    public static ExpressionOperandsInfo ReadCall(ExpressionSyntax call, int methodStart)
    {
        var name = FindGenericName(call);
        return new(ReadExpression(call, methodStart))
        {
            Arguments = ReadArguments(call, methodStart),
            IsInvocation = call is InvocationExpressionSyntax,
            TypeArgumentCount = name?.Arity ?? 0,
            FirstTypeArgument = name?.TypeArgumentList.Arguments[0].ToString(),
            FirstTokenEnd = call.GetFirstToken().Span.End - methodStart
        };
    }

    // Ok copies its argument only, not the call.
    public static ExpressionOperandsInfo ReadOk(InvocationExpressionSyntax call, int methodStart)
        => new(ReadSource(call, methodStart))
        {
            Arguments = ReadArguments(call, methodStart),
            IsInvocation = true,
            TypeArgumentCount = FindGenericName(call)?.Arity ?? 0,
            IsExplicitNullableOk = ComputedPlanTypes.IsExplicitNullableOk(call)
        };

    private static EquatableArray<OperandInfo> ReadArguments(ExpressionSyntax call, int methodStart)
    {
        var arguments = call switch
        {
            InvocationExpressionSyntax invocation => invocation.ArgumentList.Arguments,
            ObjectCreationExpressionSyntax creation => creation.ArgumentList?.Arguments ?? default,
            _ => default
        };
        if (arguments.Count == 0)
        {
            return default;
        }

        var operands = new OperandInfo[arguments.Count];
        for (var i = 0; i < operands.Length; i++)
        {
            operands[i] = ReadExpression(arguments[i].Expression, methodStart);
        }
        return new(operands);
    }

    private static GenericNameSyntax? FindGenericName(ExpressionSyntax call)
        => call switch
        {
            InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax member }
            } => member,
            InvocationExpressionSyntax { Expression: GenericNameSyntax invoked } => invoked,
            ObjectCreationExpressionSyntax { Type: QualifiedNameSyntax { Right: GenericNameSyntax qualified } } =>
                qualified,
            ObjectCreationExpressionSyntax { Type: AliasQualifiedNameSyntax { Name: GenericNameSyntax aliased } } =>
                aliased,
            ObjectCreationExpressionSyntax { Type: GenericNameSyntax created } => created,
            _ => null
        };

    public static OperandInfo ReadProjection(SyntaxNode projection, int methodStart)
    {
        var declarations = ProjectionNames.ReadDeclarations(projection);
        var names = default(ImmutableArray<string>);
        foreach (var identifier in ProjectionNames.ReadOuterUses(projection, declarations))
        {
            Add(ref names, identifier.Identifier.ValueText);
        }

        var otherNames = default(ImmutableArray<string>);
        foreach (var identifier in projection.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            var name = identifier.Identifier.ValueText;
            if (names.IsDefault || names.BinarySearch(name, StringComparer.Ordinal) < 0)
            {
                Add(ref otherNames, name);
            }
        }

        return new(Relative(projection.Span, methodStart), ReadFlags(projection))
        {
            Names = names.IsDefault ? default : new(names),
            Declarations = Relative(declarations, methodStart),
            OtherNames = otherNames.IsDefault ? default : new(otherNames)
        };
    }

    public static OperandFlags ReadFlags(SyntaxNode operand)
    {
        if (operand is not ExpressionSyntax expression)
        {
            return operand is BlockSyntax ? OperandFlags.Block : OperandFlags.None;
        }

        var tuple = expression is TupleExpressionSyntax ? OperandFlags.Tuple : OperandFlags.None;
        return tuple
            | SymbolExtensions.Unwrap(expression) switch
            {
                AnonymousFunctionExpressionSyntax => OperandFlags.AnonymousFunction,
                PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } =>
                    OperandFlags.SuppressedNull,
                LiteralExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.NullLiteralExpression or (int)SyntaxKind.DefaultLiteralExpression
                } => OperandFlags.Literal | OperandFlags.NullOrDefaultLiteral,
                LiteralExpressionSyntax => OperandFlags.Literal,
                IdentifierNameSyntax => OperandFlags.Identifier,
                _ => OperandFlags.None
            };
    }

    private static TextSpan Relative(TextSpan span, int methodStart) => new(span.Start - methodStart, span.Length);

    private static EquatableArray<OperandDeclarationInfo> Relative(
        Dictionary<string, List<ProjectionNames.Declaration>>? declarations,
        int methodStart)
        => declarations is null
            ? default
            : new(
                declarations.SelectMany(pair =>
                    pair.Value.Select(declaration => new OperandDeclarationInfo(
                        pair.Key,
                        Relative(declaration.Name, methodStart),
                        Relative(declaration.Scope, methodStart),
                        declaration.ConflictsWithParameter,
                        declaration.IsInQueryLambda))
                ));

    // Keeps the names unique and in ordinal order. Most operands have one or two names, for which
    // building the array directly allocates less than a list.
    private static void Add(ref ImmutableArray<string> names, string name)
    {
        if (names.IsDefault)
        {
            names = [name];
            return;
        }

        var index = names.BinarySearch(name, StringComparer.Ordinal);
        if (index < 0)
        {
            names = names.Insert(~index, name);
        }
    }
}
