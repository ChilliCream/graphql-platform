using System.Globalization;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// One thing that the code around a variable does with the storage of the variable: it assigns it, or it runs a
/// member on it. The path names the member, such as <c>Inner.Next()</c> for a method and <c>Inner.Count</c> for a
/// property, and is empty for the variable itself.
/// </summary>
internal readonly record struct VariableUse(SyntaxNode Node, string Path, bool IsAssignment)
{
    public const string Indexer = "[]";
    public const string Span = "<span>";
    public const string Reference = "<ref>";
    public const string UnionCase = "<case>";

    /// <summary>
    /// The last member of the path.
    /// </summary>
    public string Member => Path.Substring(Path.LastIndexOf('.') + 1);

    /// <summary>
    /// Reads the uses of a variable, or of a member of the step, that the expression names. C# runs a member on
    /// a copy after a cast, a deconstruction or a pattern on a field, so these are not uses of the variable.
    /// </summary>
    /// <param name="variable">The name of the variable.</param>
    /// <param name="model">The model of the authored code.</param>
    /// <param name="includeGuesses">
    /// Whether to add the uses that are possible when C# guesses the type of an index or an argument wrong.
    /// </param>
    /// <param name="cancellationToken">Stops the search.</param>
    /// <param name="includeReferences">
    /// Whether to add the calls and spans that take a reference to the variable.
    /// </param>
    public static List<VariableUse>? Read(
        ExpressionSyntax variable,
        SemanticModel model,
        bool includeGuesses,
        CancellationToken cancellationToken,
        bool includeReferences = true)
    {
        if (SyntaxFacts.IsInTypeOnlyContext(variable))
        {
            return null;
        }

        List<VariableUse>? uses = null;
        var path = "";
        var place = Unwrap(variable);
        while (true)
        {
            if (FindAssignment(place) is { } assignment)
            {
                (uses ??= []).Add(new(assignment, path, IsAssignment: true));
                return uses;
            }
            // The code can write the variable through a reference that a call returns or a span holds.
            if (includeReferences
                && ReferenceFlow.Writes(place, model, isWrite: null, cancellationToken) != false)
            {
                Add(place, Append(Reference));
            }

            switch (place.Parent)
            {
                case MemberAccessExpressionSyntax member when member.Expression == place:
                    path = Append(member.Name.Identifier.ValueText);
                    if (member.Parent is InvocationExpressionSyntax call)
                    {
                        Add(call, path + "()");
                    }
                    if (FindAssignment(Unwrap(member)) is null)
                    {
                        Add(member, path);
                    }
                    place = Unwrap(member);
                    continue;
                case ElementAccessExpressionSyntax element when element.Expression == place:
                    if (element.ArgumentList.Arguments is { Count: 1 } arguments)
                    {
                        // The argument has no type yet when it comes from a generated factory.
                        var index = ReadType(arguments[0].Expression);
                        var isRange = index.IsSystemType("Range");
                        var isUnknown = index is null or { TypeKind: TypeKind.Error };
                        if (isRange || isUnknown)
                        {
                            Add(element, Append("Slice()"));
                        }
                        if (isRange)
                        {
                            Add(element, Append(Span));
                        }
                        else if (isUnknown)
                        {
                            Add(element.ArgumentList, Append(Span));
                        }
                        if ((isRange || isUnknown || index.IsSystemType("Index"))
                            && NeedsLength(arguments[0].Expression))
                        {
                            Add(element.ArgumentList, Append("Length"));
                            Add(element.ArgumentList, Append("Count"));
                        }
                    }
                    path = Append(Indexer);
                    if (FindAssignment(Unwrap(element)) is null)
                    {
                        Add(element, path);
                    }
                    place = Unwrap(element);
                    continue;
                case AwaitExpressionSyntax wait:
                    Add(wait, Append("GetAwaiter()"));
                    return uses;
                case ForEachStatementSyntax { Type: RefTypeSyntax { ReadOnlyKeyword.RawKind: 0 } } loop
                    when loop.Expression == place:
                    Add(place, Append(Span));
                    return uses;
                case EqualsValueClauseSyntax { Parent.Parent.Parent: FixedStatementSyntax } value:
                    Add(value, Append("GetPinnableReference()"));
                    return uses;
                // A range variable with a type calls Cast on its source, before the first operator of the query.
                case FromClauseSyntax { Type: not null } from:
                    Add(from, Append("Cast()"));
                    return uses;
                case JoinClauseSyntax { Type: not null } join when join.InExpression == place:
                    Add(join, Append("Cast()"));
                    return uses;
            }

            if (SpanConversion.IsPossible(place, model, includeGuesses, cancellationToken))
            {
                Add(place, Append(Span));
            }
            // C# matches a copy of what a call returns.
            if (path.Length == 0 && variable is not InvocationExpressionSyntax)
            {
                if (place.Parent is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression } test)
                {
                    AddCase(test, test.Right);
                }
                foreach (var pattern in FindPatterns(place, model, cancellationToken))
                {
                    AddPattern(pattern);
                }
            }
            if (!IsRead(place))
            {
                (uses ??= []).Add(new(place, path, IsAssignment: true));
            }
            return uses;
        }

        string Append(string member) => path.Length == 0 ? member : path + "." + member;

        // C# reads the length of the value for a position from the end.
        bool NeedsLength(ExpressionSyntax index)
            => index is not RangeExpressionSyntax { LeftOperand: var start, RightOperand: { } end }
            || !IsNumber(end)
            || start is not null && !IsNumber(start);

        bool IsNumber(ExpressionSyntax position) => ReadType(position) is { SpecialType: not SpecialType.None };

        ITypeSymbol? ReadType(ExpressionSyntax expression)
            => includeGuesses
                ? UnboundValues.ReadKnownType(model, expression, cancellationToken)
                : model.GetTypeInfo(expression, cancellationToken).Type;

        void Add(SyntaxNode node, string member) => (uses ??= []).Add(new(node, member, IsAssignment: false));

        // C# asks a union for the type of the pattern with a TryGetValue whose result can hold that type.
        void AddCase(SyntaxNode pattern, ExpressionSyntax tested)
            => AddTypeCase(pattern, model.GetTypeInfo(tested, cancellationToken).Type);

        void AddTypeCase(SyntaxNode pattern, ITypeSymbol? type)
        {
            if (type is { SpecialType: SpecialType.System_Object })
            {
                // Every value is an object, so C# only compares it with null.
                return;
            }
            if (type is null or ITypeParameterSymbol or { TypeKind: TypeKind.Error })
            {
                Add(pattern, UnionCase);
                return;
            }

            for (var part = type; part is not null; part = part.BaseType)
            {
                Add(pattern, WritingMembers.CaseOf(part));
            }
            foreach (var implemented in type.AllInterfaces)
            {
                Add(pattern, WritingMembers.CaseOf(implemented));
            }
            if (type.TypeKind == TypeKind.Interface)
            {
                Add(pattern, WritingMembers.CaseOf(model.Compilation.ObjectType));
            }
        }

        // Behind a pattern such as object, C# has no struct to deconstruct, so it asks for ITuple to match the positions.
        void AddTupleCase(SyntaxNode pattern, SyntaxNode positions)
        {
            if (OperationBinding.Read(model, positions, cancellationToken)
                is not IPatternOperation { InputType: { IsValueType: true } or { TypeKind: TypeKind.Error } })
            {
                AddTypeCase(pattern, FindTupleInterface());
            }
        }

        ITypeSymbol? FindTupleInterface()
            => model.Compilation.GetTypeByMetadataName("System.Runtime.CompilerServices.ITuple");

        // The cases that C# asks a union for. A pattern on its Value asks the union for the same ones.
        void AddUnionCases(PatternSyntax pattern)
        {
            switch (pattern)
            {
                case ParenthesizedPatternSyntax parenthesized:
                    AddUnionCases(parenthesized.Pattern);
                    break;
                case UnaryPatternSyntax not:
                    AddUnionCases(not.Pattern);
                    break;
                case BinaryPatternSyntax binary:
                    AddUnionCases(binary.Left);
                    AddUnionCases(binary.Right);
                    break;
                case ConstantPatternSyntax { Expression.RawKind: (int)SyntaxKind.NullLiteralExpression }:
                    break;
                case ConstantPatternSyntax constant:
                    AddCase(constant, constant.Expression);
                    break;
                case RelationalPatternSyntax relational:
                    AddCase(relational, relational.Expression);
                    break;
                case TypePatternSyntax test:
                    AddCase(test, test.Type);
                    break;
                case DeclarationPatternSyntax declaration:
                    AddCase(declaration, declaration.Type);
                    break;
                case RecursivePatternSyntax { Type: { } type }:
                    AddCase(pattern, type);
                    break;
                case RecursivePatternSyntax { PositionalPatternClause: not null }
                or VarPatternSyntax { Designation: ParenthesizedVariableDesignationSyntax }:
                    AddTypeCase(pattern, FindTupleInterface());
                    break;
                // These match every case.
                case RecursivePatternSyntax or VarPatternSyntax or DiscardPatternSyntax:
                    break;
                default:
                    Add(pattern, UnionCase);
                    break;
            }
        }

        // The members that a pattern uses on its input. The input of a nested pattern is a copy, except for the Value
        // of a union.
        void AddPattern(SyntaxNode pattern)
        {
            switch (pattern)
            {
                case ParenthesizedPatternSyntax parenthesized:
                    AddPattern(parenthesized.Pattern);
                    break;
                case UnaryPatternSyntax not:
                    AddPattern(not.Pattern);
                    break;
                case BinaryPatternSyntax binary:
                    AddPattern(binary.Left);
                    AddPattern(binary.Right);
                    break;
                case ListPatternSyntax list
                    when list.Patterns.Any(static item =>
                        item is SlicePatternSyntax { Pattern: { } rest } && !IsDiscard(rest)
                    ):
                    Add(list, "Slice()");
                    break;
                case VarPatternSyntax variable:
                    AddPattern(variable.Designation);
                    if (variable.Designation is ParenthesizedVariableDesignationSyntax)
                    {
                        AddTupleCase(variable, variable.Designation);
                    }
                    break;
                case ParenthesizedVariableDesignationSyntax positions:
                    if (!positions.Variables.All(IsUnused))
                    {
                        Add(positions, "Deconstruct()");
                    }
                    break;
                // A pattern of another type reads the boxed value.
                case RecursivePatternSyntax recursive
                    when recursive.Type is null
                        || model.GetTypeInfo(recursive.Type, cancellationToken).Type is not { IsReferenceType: true }:
                    if (recursive.Type is { } type)
                    {
                        AddCase(recursive, type);
                    }
                    if (recursive.PositionalPatternClause is { } positional)
                    {
                        if (!positional.Subpatterns.All(item => IsUnused(item.Pattern)))
                        {
                            Add(positional, "Deconstruct()");
                        }
                        AddTupleCase(recursive, recursive);
                    }
                    foreach (var property in recursive.PropertyPatternClause?.Subpatterns ?? default)
                    {
                        AddProperty(property, 0);
                    }
                    break;
                // The first name is the element of a tuple literal that the variable stands in.
                case SubpatternSyntax property:
                    AddProperty(property, 1);
                    break;
                // These only read the value, but C# asks a union for the case with TryGetValue.
                case ConstantPatternSyntax
                or RelationalPatternSyntax
                or TypePatternSyntax
                or DeclarationPatternSyntax
                or RecursivePatternSyntax:
                    AddUnionCases((PatternSyntax)pattern);
                    break;
                case CaseSwitchLabelSyntax { Value.RawKind: (int)SyntaxKind.NullLiteralExpression }:
                    break;
                case CaseSwitchLabelSyntax label:
                    AddCase(label, label.Value);
                    break;
                // These move the value to another variable or do not use it.
                case DiscardPatternSyntax
                or ListPatternSyntax
                or SingleVariableDesignationSyntax
                or DiscardDesignationSyntax:
                    break;
                default:
                    (uses ??= []).Add(new(pattern, "", IsAssignment: true));
                    break;
            }
        }

        // C# does not call Deconstruct when it needs none of the parts. A nested pattern of discards still compares its
        // part with null when the part can be null.
        bool IsUnused(SyntaxNode part)
            => part switch
            {
                DiscardPatternSyntax or DiscardDesignationSyntax => true,
                ParenthesizedPatternSyntax parenthesized => IsUnused(parenthesized.Pattern),
                VarPatternSyntax variable => IsUnused(variable.Designation),
                ParenthesizedVariableDesignationSyntax nested => IsNeverNull(nested) && nested.Variables.All(IsUnused),
                RecursivePatternSyntax
                {
                    Type: null,
                    PositionalPatternClause: { } nested,
                    PropertyPatternClause: null,
                    Designation: null
                } => IsNeverNull(part) && nested.Subpatterns.All(item => IsUnused(item.Pattern)),
                _ => false
            };

        // A guessed type of the variable does not tell the types of its parts.
        bool IsNeverNull(SyntaxNode part)
            => !(includeGuesses && UnboundValues.DecideType(model, variable, cancellationToken))
            && OperationBinding.Read(model, part, cancellationToken) is IPatternOperation { InputType: var type }
            && type.IsValueType
            && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;

        // The member of the variable has the given position in a dotted name such as Inner.Count.
        void AddProperty(SubpatternSyntax property, int position)
        {
            var names = ReadNames(property).ToList();
            if (names.ElementAtOrDefault(position) is not { } name)
            {
                return;
            }

            Add(name, name.Identifier.ValueText);
            if (position == names.Count - 1 && name.Identifier.ValueText == "Value")
            {
                AddUnionCases(property.Pattern);
            }
        }
    }

    /// <summary>
    /// Whether the code that declares the variable also assigns it, as <c>out var</c> does.
    /// </summary>
    public static bool IsAssigned(SingleVariableDesignationSyntax variable)
    {
        SyntaxNode node = variable;
        while (node.Parent is VariableDesignationSyntax)
        {
            node = node.Parent;
        }
        return node.Parent is DeclarationExpressionSyntax declaration && FindAssignment(declaration) is not null;
    }

    // The forms that only read the value. A form that is not in this list counts as a write, so a form that nobody
    // thought of gives an error instead of a wrong value.
    private static bool IsRead(ExpressionSyntax place)
        => place.Parent switch
        {
            // C# can match the elements of a tuple literal in place, so the form around the literal decides.
            ArgumentSyntax { Parent: TupleExpressionSyntax tuple } => Unwrap(tuple) is var whole
                && (whole.Parent is MemberAccessExpressionSyntax || IsRead(whole)),
            // A parameter without ref or out takes a copy, or a reference that cannot write.
            ArgumentSyntax argument => argument.RefKindKeyword.Kind() is SyntaxKind.None or SyntaxKind.InKeyword,
            // An operator takes its operands by value. AddressOfExpression is not one of these.
            PrefixUnaryExpressionSyntax prefix => prefix.Kind()
                is SyntaxKind.UnaryPlusExpression
                    or SyntaxKind.UnaryMinusExpression
                    or SyntaxKind.LogicalNotExpression
                    or SyntaxKind.BitwiseNotExpression
                    or SyntaxKind.IndexExpression,
            BinaryExpressionSyntax or RangeExpressionSyntax or CastExpressionSyntax => true,
            // The result is a value, also when both branches are variables.
            ConditionalExpressionSyntax or SwitchExpressionArmSyntax => true,
            // The value moves to another variable, element or member.
            AssignmentExpressionSyntax assignment => assignment.Right == place,
            EqualsValueClauseSyntax
            or InitializerExpressionSyntax
            or ExpressionElementSyntax
            or AnonymousObjectMemberDeclaratorSyntax => true,
            // AppendFormatted takes the value as an argument, which cannot have ref.
            InterpolationSyntax => true,
            // The value leaves the code. Returning the variable itself needs a ref expression.
            ReturnStatementSyntax
            or YieldStatementSyntax
            or ArrowExpressionClauseSyntax
            or AnonymousFunctionExpressionSyntax
            or ThrowStatementSyntax
            or ThrowExpressionSyntax => true,
            // C# evaluates a condition or a size to a value.
            IfStatementSyntax
            or WhileStatementSyntax
            or DoStatementSyntax
            or ForStatementSyntax
            or WhenClauseSyntax
            or CatchFilterClauseSyntax
            or ArrayRankSpecifierSyntax => true,
            // C# runs the members that these forms call on a copy, or on what a reference points to. The
            // GetEnumerator of a loop or a spread is the documented exception.
            CommonForEachStatementSyntax loop => loop.Expression == place,
            SpreadElementSyntax
            or UsingStatementSyntax
            or LockStatementSyntax
            or WithExpressionSyntax
            or ConditionalAccessExpressionSyntax => true,
            // A query passes its first source by value and evaluates the other expressions in lambdas.
            FromClauseSyntax
            or LetClauseSyntax
            or JoinClauseSyntax
            or WhereClauseSyntax
            or OrderingSyntax
            or SelectClauseSyntax
            or GroupClauseSyntax => true,
            // What a pattern does with the variable is read from the pattern.
            IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax => true,
            // The called delegate is a reference, and the name of a method or a label has no storage.
            InvocationExpressionSyntax or GotoStatementSyntax or BreakStatementSyntax or ContinueStatementSyntax =>
                true,
            // A constant, which can only name a type or its constant here.
            ConstantPatternSyntax
            or RelationalPatternSyntax
            or CaseSwitchLabelSyntax
            or AttributeArgumentSyntax
            or InterpolationAlignmentClauseSyntax
            or QualifiedNameSyntax => true,
            _ => false
        };

    /// <summary>
    /// Whether the code assigns the result of the call that takes the variable, or a part of the result. This decides
    /// when C# cannot bind the call.
    /// </summary>
    public static bool IsStoredByCall(ExpressionSyntax place)
        => place.FirstAncestorOrSelf<InvocationExpressionSyntax>() is { } taker && IsStored(taker);

    private static bool IsStored(ExpressionSyntax reference)
    {
        var place = Unwrap(reference);
        return place.Parent switch
        {
            MemberAccessExpressionSyntax or ElementAccessExpressionSyntax => IsStored((ExpressionSyntax)place.Parent),
            RefExpressionSyntax { Parent: ConditionalExpressionSyntax choice } => IsStored(choice),
            RefExpressionSyntax { Parent.Parent.Parent: VariableDeclarationSyntax { Type: RefTypeSyntax local } } =>
                local.ReadOnlyKeyword.RawKind == 0,
            _ => FindAssignment(place) is not null
        };
    }

    /// <summary>
    /// Finds the syntax that takes the storage of the expression to write it. A ref can write it wherever it goes.
    /// </summary>
    public static SyntaxNode? FindAssignment(ExpressionSyntax place)
        => place.Parent switch
        {
            ArgumentSyntax { Parent: TupleExpressionSyntax tuple } => FindAssignment(Unwrap(tuple)),
            AssignmentExpressionSyntax assignment
                when assignment.Left == place
                    && assignment.Parent?.Kind()
                        is not (SyntaxKind.ObjectInitializerExpression or SyntaxKind.WithInitializerExpression) =>
                assignment,
            PrefixUnaryExpressionSyntax prefix
                when prefix.Kind() is SyntaxKind.PreIncrementExpression or SyntaxKind.PreDecrementExpression => prefix,
            PostfixUnaryExpressionSyntax postfix
                when postfix.Kind() is SyntaxKind.PostIncrementExpression or SyntaxKind.PostDecrementExpression =>
                postfix,
            ArgumentSyntax argument
                when argument.RefKindKeyword.Kind() is SyntaxKind.RefKeyword or SyntaxKind.OutKeyword => argument,
            RefExpressionSyntax reference => reference,
            _ => null
        };

    // C# matches the elements of a tuple literal in place, without making the tuple. It copies a nested one.
    private static IEnumerable<SyntaxNode> FindPatterns(
        ExpressionSyntax place,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        return place.Parent switch
        {
            IsPatternExpressionSyntax test => [test.Pattern],
            SwitchExpressionSyntax match when match.GoverningExpression == place => match.Arms.Select(static arm =>
                arm.Pattern
            ),
            SwitchStatementSyntax match => match
                .Sections.SelectMany(static section => section.Labels)
                .Where(static label => label is not DefaultSwitchLabelSyntax)
                .Select(static label =>
                    label is CasePatternSwitchLabelSyntax match ? match.Pattern : (SyntaxNode)label
                ),
            ArgumentSyntax { Parent: TupleExpressionSyntax tuple } element
                when Unwrap(tuple) is var matched && matched.Parent is not ArgumentSyntax => FindPatterns(
                    matched,
                    model,
                    cancellationToken)
                .SelectMany(pattern => ElementPatterns(pattern, tuple.Arguments.IndexOf(element))),
            _ => []
        };

        IEnumerable<SyntaxNode> ElementPatterns(SyntaxNode pattern, int index)
            => pattern switch
            {
                ParenthesizedPatternSyntax parenthesized => ElementPatterns(parenthesized.Pattern, index),
                UnaryPatternSyntax not => ElementPatterns(not.Pattern, index),
                BinaryPatternSyntax binary => ElementPatterns(binary.Left, index)
                    .Concat(ElementPatterns(binary.Right, index)),
                VarPatternSyntax variable => ElementPatterns(variable.Designation, index),
                ParenthesizedVariableDesignationSyntax positional => positional.Variables.Skip(index).Take(1),
                RecursivePatternSyntax recursive => (
                    recursive.PositionalPatternClause?.Subpatterns.Skip(index).Take(1) ?? [])
                    .Concat(
                        recursive.PropertyPatternClause?.Subpatterns.Where(property => NamesElement(property, index))
                            ?? [])
                    .Select(static element =>
                        element.ExpressionColon?.Expression is MemberAccessExpressionSyntax
                            ? (SyntaxNode)element
                            : element.Pattern
                    ),
                // Any other pattern takes the tuple as a whole.
                _ => [pattern]
            };

        bool NamesElement(SubpatternSyntax property, int index)
            => ReadNames(property).First() is { } name
            && (
                model.GetSymbolInfo(name, cancellationToken).Symbol is not IFieldSymbol field
                || (field.CorrespondingTupleField ?? field).Name
                    == "Item" + (index + 1).ToString(CultureInfo.InvariantCulture));
    }

    // C# does not make the slice that a discard ignores.
    private static bool IsDiscard(PatternSyntax pattern)
        => pattern switch
        {
            ParenthesizedPatternSyntax parenthesized => IsDiscard(parenthesized.Pattern),
            _ => pattern is DiscardPatternSyntax or VarPatternSyntax { Designation: DiscardDesignationSyntax }
        };

    // The names of a property pattern from the first to the last.
    private static IEnumerable<IdentifierNameSyntax?> ReadNames(SubpatternSyntax property)
    {
        return Read(property.ExpressionColon?.Expression);

        static IEnumerable<IdentifierNameSyntax?> Read(ExpressionSyntax? expression)
            => expression is MemberAccessExpressionSyntax member
                ? Read(member.Expression).Append(member.Name as IdentifierNameSyntax)
                : [expression as IdentifierNameSyntax];
    }

    /// <summary>
    /// Finds the outermost form around the expression that still means its storage, such as parentheses.
    /// </summary>
    public static ExpressionSyntax Unwrap(ExpressionSyntax expression)
    {
        while (
            expression.Parent
                is ParenthesizedExpressionSyntax
                    or CheckedExpressionSyntax
                    or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression }
        )
        {
            expression = (ExpressionSyntax)expression.Parent;
        }
        return expression;
    }
}
