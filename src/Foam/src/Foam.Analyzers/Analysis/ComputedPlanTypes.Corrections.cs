using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Corrects the types that C# gives to an expression before the factories exist. Without the type of a step value, C#
/// binds a call on it to an extension method of that name, also when the value has such a method itself.
/// </summary>
internal partial class ComputedPlanTypes
{
    internal const string GuessedTypeRejection = "type of another member";

    // The planned types of the lambda inputs and range variables, by declaration.
    private readonly Dictionary<int, string> _slotTypes = [];

    // The operations whose type differs from the one that the plan had, by address.
    private HashSet<string>? _corrected;

    /// <summary>
    /// Gets the type of the expression with the types of the plan, when C# gives it another type before the factories
    /// exist.
    /// </summary>
    public ITypeSymbol? FindChangedType(ExpressionSyntax expression)
        => FindChangedType(expression, known: null, preserveNullability: true, out _) is { } type
            ? ReadLinkedType(type, expression.SpanStart)
            : null;

    /// <summary>
    /// Gets the type that the expression has with the types of the plan.
    /// </summary>
    public ITypeSymbol? FindPlannedType(ExpressionSyntax expression)
    {
        if (ReadSlots(expression) is not { Count: > 0 } slots
            || (InferInBranch(expression) ?? Infer(expression, slots, out _, out _)) is not { } type)
        {
            return null;
        }

        // C# gives the type without the '?' that its name has.
        var linked = ReadLinkedType(type, expression.SpanStart);
        return linked is not null && CanBeNull(linked) && type.EndsWith("?", StringComparison.Ordinal)
            ? linked.WithNullableAnnotation(NullableAnnotation.Annotated)
            : linked;
    }

    /// <summary>
    /// Whether the expression reads a value of an earlier step whose planned type has a nullable part.
    /// </summary>
    public bool ReadsNullableValue(ExpressionSyntax expression)
        => ReadSlots(expression)?.Any(static slot => slot.Type?.IndexOf('?') >= 0) == true;

    // The type with what the conditions and the switch arms around the expression prove about null. None outside of
    // them.
    private string? InferInBranch(ExpressionSyntax expression, bool requireWritableTuple = false)
    {
        const NullableContext nullable = NullableContext.AnnotationsEnabled | NullableContext.WarningsEnabled;
        if ((model.GetNullableContext(expression.SpanStart) & nullable) != nullable)
        {
            return null;
        }

        var text = expression.ToString();
        var conditions = new List<SyntaxNode>();
        for (SyntaxNode node = expression; node != method; node = node.Parent!)
        {
            text = StateArm(node, StateCondition(node, text, conditions), conditions);
        }
        // Two variables of one name cannot both be parameters.
        if (conditions.Count == 0
            || ReadSlots([.. conditions, expression]) is not { } slots
            || slots.Select(static slot => slot.Name).Distinct().Count() != slots.Count)
        {
            return null;
        }

        return
            InferExpression(text, slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"))
                is { } result
            ? ReadInferredType(result, expression.SpanStart, out _, requireWritableTuple)
            : null;
    }

    /// <summary>
    /// Infers the type arguments of a call as C# does, with the types of the plan. The call passes each expression to a
    /// parameter of the given type.
    /// </summary>
    public IReadOnlyList<ITypeSymbol>? InferTypeArguments(
        IReadOnlyList<ITypeParameterSymbol> typeParameters,
        IReadOnlyList<(ITypeSymbol Type, ExpressionSyntax Argument)> inputs)
    {
        IEnumerable<Slot> slots = [];
        foreach (var (_, argument) in inputs)
        {
            if (ReadSlots(argument) is not { } reads)
            {
                return null;
            }
            slots = slots.Union(reads);
        }

        var names = typeParameters.Select(static type => CSharpIdentifier.Escape(type.Name));
        var parameters = inputs.Select((input, i) => $"{_names.Format(input.Type)} value{i}");
        // Only this constraint changes what 'T?' means.
        var constraints = typeParameters
            .Where(static type => type.HasValueTypeConstraint)
            .Select(static type => $" where {CSharpIdentifier.Escape(type.Name)} : struct");
        return BindProbe(
            $"<{string.Join(", ", names)}>({string.Join(", ", parameters)}){string.Concat(constraints)}",
            string.Join(", ", inputs.Select(static input => input.Argument)),
            slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"))?.TypeArguments;
    }

    private string? FindChangedType(
        ExpressionSyntax expression,
        string? known,
        bool preserveNullability,
        out bool mayContainNull)
    {
        mayContainNull = false;
        return
            ReadGuessedType(expression, known) is { } guessed
            && ReadSlots(expression) is { } slots
            && InferOrDynamic(expression, slots, out mayContainNull, preserveNullability) is { } type
            && IsOtherType(type, guessed, expression.SpanStart)
            ? type
            : null;
    }

    // The type that the plan was built with. Without one of C#, it can come from a variable that is corrected.
    private ITypeSymbol? ReadGuessedType(ExpressionSyntax expression, string? known)
    {
        var authored = model.GetTypeInfo(expression, cancellationToken).Type;
        if (ValueExpressionInspector.IsUnbound(authored) || ContainsErrorType(authored!, expression.SpanStart))
        {
            return known is null || _corrected is null ? null : ReadLinkedType(known, expression.SpanStart);
        }
        return UnboundValues.DecideType(model, expression, cancellationToken) ? authored : null;
    }

    private string? FindChangedPatternType(SingleVariableDesignationSyntax variable, string? known)
    {
        if (model.GetDeclaredSymbol(variable, cancellationToken) is not ILocalSymbol { Type: var authored })
        {
            return null;
        }

        var guessed = ValueExpressionInspector.IsUnbound(authored)
            ? known is null || _corrected is null
                ? null
                : ReadLinkedType(known, variable.SpanStart)
            : UnboundValues.DecideType(model, variable, cancellationToken)
                ? authored
                : null;
        return
            guessed is not null
            && InferDeclaredType(variable) is { } type
            && IsOtherType(type, guessed, variable.SpanStart)
            ? type
            : null;
    }

    private string? InferDeclaredType(SingleVariableDesignationSyntax variable)
    {
        var name = variable.Identifier.Text;
        if (variable.Ancestors().FirstOrDefault(DeclaresPattern) is { } pattern
            && ReadSlots(pattern is SwitchExpressionArmSyntax ? pattern.Parent! : pattern) is { } patternSlots
            && InferPatternType(variable, patternSlots) is { } type)
        {
            return type;
        }

        // An out argument is no part of a pattern, and a pattern can read another variable of the same condition.
        foreach (var node in variable.Ancestors())
        {
            switch (node)
            {
                case ConditionalExpressionSyntax { Condition: var condition }
                    when condition.Span.Contains(variable.Span):
                    return InferFrom(condition, $"({condition}) ? {name} : throw null!");
                case SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match, WhenClause: { } guard } arm
                    when guard.Span.Contains(variable.Span):
                    return InferFrom(
                        match,
                        $"({match.GoverningExpression}) switch {{ {arm.Pattern} {guard} => {name}, _ => throw null! }}");
            }
        }
        return null;

        string? InferFrom(ExpressionSyntax expression, string text)
            => ReadSlots(expression) is { } slots ? InferOrDynamic(expression, slots, out _, text: text) : null;
    }

    // The type that C# gives the variable of a pattern that reads no value of the plan. The plan leaves it out when a
    // step in the matched value makes it uncertain for a check.
    private string? ReadAuthoredType(SingleVariableDesignationSyntax variable, ITypeSymbol? declared)
        => !ValueExpressionInspector.IsUnbound(declared)
        && !ValueExpressionInspector.HasUnboundPart(declared!)
        && ForEachSourceBinding.FindMatch(variable) is { } match
        && ReadSlots(match.Value) is { Count: 0 }
        && !UnboundValues.DecideType(model, variable, cancellationToken)
            ? FlowTypeInspector.Read(model.Compilation, declared)?.DisplayName
            : null;

    // The type that the pattern states for the variable. Another generator can supply it, so C# does not know it yet. The
    // plan has no type for such a part of a dynamic value.
    private string? ReadWrittenType(SingleVariableDesignationSyntax variable)
    {
        var tested = variable.Ancestors().FirstOrDefault(DeclaresPattern) switch
        {
            IsPatternExpressionSyntax match => match.Expression,
            { Parent: SwitchExpressionSyntax match } => match.GoverningExpression,
            _ => null
        };
        if (tested is null
            || model.GetTypeInfo(tested, cancellationToken).Type is { TypeKind: TypeKind.Dynamic })
        {
            return null;
        }

        var written = variable.Parent switch
        {
            DeclarationPatternSyntax pattern => pattern.Type,
            RecursivePatternSyntax pattern => pattern.Type,
            _ => null
        };
        return
            written is not null
            && model.GetTypeInfo(written, cancellationToken).Type is { } type
            && ContainsErrorType(type, written.SpanStart)
            ? written.ToString()
            : null;
    }

    private bool IsOtherType(string type, ITypeSymbol authored, int position)
        => ReadLinkedType(type, position) is { TypeKind: not TypeKind.Error } linked
        && !SymbolEqualityComparer.Default.Equals(linked, authored);

    // Puts the text for a switch arm below the patterns that lead to it. The arms before it prove something too.
    private static string StateArm(SyntaxNode value, string text, List<SyntaxNode> conditions)
    {
        if (value.Parent is not SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } arm
            || value != arm.Expression)
        {
            return text;
        }

        conditions.Add(match.GoverningExpression);
        var arms = new List<string>();
        foreach (var tested in match.Arms.Take(match.Arms.IndexOf(arm) + 1))
        {
            conditions.Add(tested.Pattern);
            if (tested.WhenClause is { } guard)
            {
                conditions.Add(guard);
            }
            arms.Add($"{tested.Pattern} {tested.WhenClause} => {(tested == arm ? text : "throw null!")}");
        }
        return $"({match.GoverningExpression}) switch {{ {string.Join(", ", arms)} }}";
    }

    private List<Slot>? ReadSlots(SyntaxNode expression) => ReadSlots([expression]);

    // The variables that the parts read and none of them declares, with their planned types. None when one of them has
    // no planned type.
    private List<Slot>? ReadSlots(IReadOnlyList<SyntaxNode> parts)
    {
        var slots = new List<Slot>();
        foreach (var (name, declaration) in parts.SelectMany(ReadOuterVariables).Distinct())
        {
            if (parts.Any(part => part.Span.Contains(method.SpanStart + declaration)))
            {
                continue;
            }
            if (!_slotTypes.TryGetValue(declaration, out var type)
                && !_variableTypes.TryGetValue(declaration, out type))
            {
                return null;
            }
            slots.Add(new(name, type, declaration));
        }
        return slots;
    }

    private bool IsCorrected(PlanOperationInfo node) => _corrected?.Contains(node.Address) == true;

    private (string? Type, bool IsRebound) SaveCorrection(PlanOperationInfo node, string type)
    {
        (_corrected ??= [with(StringComparer.Ordinal)]).Add(node.Address);
        return SaveResult(node, type);
    }

    // The errors and the resources of a step are known before the plan is linked, so they cannot be corrected here. An
    // operation that has no type yet did not take a guess.
    private bool RejectGuessedType(PlanOperationInfo node, ExpressionSyntax expression)
    {
        if (FindChangedType(expression) is not { } type)
        {
            return false;
        }

        AddTypeRejection(
            node,
            expression,
            GuessedTypeRejection,
            type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        return true;
    }

    private (string? Type, bool IsRebound) ReadFail(PlanOperationInfo node, TypeSite context)
    {
        if (node is { OperationType: not null, Site: { } site }
            && FindSite(site) is ExpressionSyntax error)
        {
            var isCall =
                error is InvocationExpressionSyntax call
                && SymbolExtensions.NameOf(call.Expression) == "Error"
                && model
                    .GetSymbolInfo(call, cancellationToken)
                    .Symbol?.ContainingType.IsDefinition(KnownTypeSymbols.GetOrCreate(model.Compilation).Flow) == true;
            var payload = isCall ? FindPayload((InvocationExpressionSyntax)error) : error;
            if (payload is not null)
            {
                RejectGuessedType(node, payload);
            }
        }
        return VisitChildren(node, context);

        static ExpressionSyntax? FindPayload(InvocationExpressionSyntax call)
            => FindGenericName(call.Expression) is null && call.ArgumentList.Arguments is { Count: 1 } arguments
                ? arguments[0].Expression
                : null;
    }

    private (string? Type, bool IsRebound) ReadProvide(PlanOperationInfo node, TypeSite context)
    {
        var isRejected =
            node is { OperationType: not null, Site: { } site }
            && FindSite(site) is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 2 } arguments } call
            && FindGenericName(call.Expression) is null
            && RejectGuessedType(node, SymbolExtensions.ArgumentFor(arguments, 1, "resource"));
        return isRejected ? VisitChildren(node, context) : ReadScope(node, context);
    }

    private (string? Type, bool IsRebound) ReadProtected(PlanOperationInfo node, TypeSite context)
    {
        var result = VisitChildren(node, context);
        return (node.FlowChildren.Count == 0 ? null : ReadCorrection(node, 0)) ?? result;
    }

    // The type of an operation that passes on the value of this child, when the child has another type than planned.
    private (string? Type, bool IsRebound)? ReadCorrection(PlanOperationInfo node, int child)
    {
        var source = node.FlowChildren[child];
        return IsCorrected(source) ? SaveResult(node, _types!.Find(type => type.Address == source.Address).Type) : null;
    }

    // C# takes a condition through 'operator true' when its type has no conversion to bool. The operator can also be an
    // extension, and the type can come from an overload that C# selects only once a step has its interface.
    private void CheckCondition(PlanOperationInfo node)
    {
        if (node.Site is { } site
            && FindSite(site) is ConditionalExpressionSyntax { Condition: var condition }
            && (ReadConditionType(condition) is not { } type
                || !model
                    .Compilation.ClassifyCommonConversion(
                        type,
                        model.Compilation.GetSpecialType(SpecialType.System_Boolean))
                    .IsImplicit))
        {
            (_types ??= []).Add(new(node.Address + PlanSemanticAttachment.ConditionSuffix, "bool", null));
        }
    }

    // The type of the condition, or null when C# can still give it another one.
    private ITypeSymbol? ReadConditionType(ExpressionSyntax condition)
    {
        var type = model.GetTypeInfo(condition, cancellationToken).Type;
        if (!ValueExpressionInspector.IsUnbound(type)
            && !UnboundValues.IsUncertain(model, condition, cancellationToken))
        {
            return type;
        }

        var tested = LeaveOutPatterns(condition);
        return
            ReadSlots(condition) is { Count: > 0 } slots
            // Infer gives no type for a pattern that Roslyn cannot bind.
            && Infer(condition, slots, out _, out _, text: tested.ToString()) is not null
            && LinkCode(slots, tested, condition.SpanStart) is var (linked, code)
            && !UnboundValues.IsUncertain(linked, code, cancellationToken)
            ? linked.GetTypeInfo(code, cancellationToken).Type
            : null;
    }

    // An 'is' pattern gives a bool whatever it tests, and Roslyn can fail when it binds one again. The condition keeps a
    // pattern only when another part of it reads a variable of the pattern.
    private ExpressionSyntax LeaveOutPatterns(ExpressionSyntax condition)
    {
        var patterns = condition
            .DescendantNodesAndSelf(static node => node is not IsPatternExpressionSyntax)
            .OfType<IsPatternExpressionSyntax>()
            .Where(pattern =>
                !condition
                    .DescendantNodes()
                    .OfType<IdentifierNameSyntax>()
                    .Any(name =>
                        !pattern.Span.Contains(name.Span)
                        && VariableReferences.Find(model, name, cancellationToken) is { } reference
                        && pattern.Span.Contains(reference.Declaration)
                    )
            );
        return condition.ReplaceNodes(
            patterns,
            static (pattern, _) =>
                SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression).WithTriviaFrom(pattern));
    }

    private static GenericNameSyntax? FindGenericName(ExpressionSyntax callee)
        => (callee is MemberAccessExpressionSyntax member ? member.Name : callee) as GenericNameSyntax;
}
