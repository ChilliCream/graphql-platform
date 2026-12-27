using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Corrects the types that C# gives to an expression before the factories exist. Without the type of a step value, C#
/// binds a call on it to an extension method of that name, also when the value has such a method itself.
/// </summary>
internal partial class ComputedPlanTypes
{
    internal const string GuessedTypeRejection = "type of another member";
    private const string FailureType = "global::Foam.Failure";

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
    private string? InferInBranch(SyntaxNode expression, bool requireWritableTuple = false)
    {
        const NullableContext nullable = NullableContext.AnnotationsEnabled | NullableContext.WarningsEnabled;
        if ((model.GetNullableContext(expression.SpanStart) & nullable) != nullable)
        {
            return null;
        }

        // C# infers the type of a block from its returns when a lambda with that block is an argument.
        var text = StateSteps(expression) ?? expression.ToString();
        if (expression is BlockSyntax)
        {
            text = $"global::System.Array.ConvertAll(new int[0], __foamItem => {text})[0]";
        }
        var conditions = new List<SyntaxNode>();
        for (var node = expression; node != method; node = node.Parent!)
        {
            text = StateArm(node, StateCondition(node, text, conditions), conditions);
        }
        // Two variables of one name cannot both be parameters, and a variable of a condition would hide a parameter.
        if (conditions.Count == 0
            || ReadSlots([.. conditions, expression]) is not { } slots
            || slots.Select(static slot => slot.Name).Distinct().Count() != slots.Count
            || conditions
                .SelectMany(static condition => condition.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
                .Any(variable => slots.Any(slot => slot.Name == variable.Identifier.ValueText)))
        {
            return null;
        }

        return
            InferExpression(text, slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"))
                is { } result
            ? ReadInferredType(result, expression.SpanStart, out _, requireWritableTuple)
            : null;
    }

    // The type without each '?' that the branch around the expression excludes. Null when it excludes none.
    private string? InferNarrowerType(SyntaxNode expression, string? type)
        => type?.IndexOf('?') >= 0
        && InferInBranch(expression) is { } narrowed
        && narrowed != type
        && WithoutNullability(narrowed) == WithoutNullability(type)
            ? narrowed
            : null;

    // The type of a choice whose branches differ in the '?' of their types only. C# compares the types of the results
    // and operations there, and converts a step to the type that they have. Null when the branches do not differ, or
    // when they are steps alone.
    private string? InferSharedNullability(PlanOperationInfo choice, string?[] types)
    {
        if (types.Append(choice.ValueType).Distinct().Count(static type => type is not null) < 2)
        {
            return null;
        }

        var branches = choice
            .FlowChildren.Select((branch, i) => (Type: types[i], Contract: FindContract(branch)))
            .Where(static branch => branch.Contract is not null)
            .ToArray();
        // An operation gives an IStep<T>, which is the type of the choice as soon as one branch has it.
        if (branches.Any(static branch => branch.Contract == "global::Foam.IStep"))
        {
            branches = [.. branches.Where(static branch => branch.Contract == "global::Foam.IStep")];
        }
        else if (choice.FlowChildren.Any(static branch => FindResult(branch).FlowKind is not (Ok or Fail or Choice)))
        {
            return null;
        }
        if (branches.Length == 0
            || branches.Any(branch =>
                branch.Type is not { } type || WithoutNullability(type) != WithoutNullability(branches[0].Type!)
            ))
        {
            return null;
        }

        var parameters = branches.Select(static (branch, i) => $"{branch.Contract}<{branch.Type}> __foamBranch{i}");
        var names = branches.Select(static (_, i) => $"__foamBranch{i}");
        return
            choice.Site is { } site
            && InferExpression($"new[] {{ {string.Join(", ", names)} }}", parameters)
                is IArrayTypeSymbol { ElementType: INamedTypeSymbol { TypeArguments.Length: 1 } shared }
            ? ReadInferredType(
                shared.TypeArguments[0].WithNullableAnnotation(shared.TypeArgumentNullableAnnotations[0]),
                method.SpanStart + site.Start,
                out _,
                requireWritableTuple: false)
            : null;
    }

    private static string? FindContract(PlanOperationInfo branch)
    {
        var result = FindResult(branch);
        return result.FlowKind switch
        {
            Ok => "global::Foam.Result",
            Bind or Do or Sequence or Fallback => "global::Foam.IStep",
            Choice => result
                .FlowChildren.Select(FindContract)
                .OrderBy(static contract => contract, StringComparer.Ordinal)
                .FirstOrDefault(static contract => contract is not null),
            _ => null
        };
    }

    // A branch with pattern variables declares them before its result.
    private static PlanOperationInfo FindResult(PlanOperationInfo branch)
        => branch.Form == PlanForm.Pattern ? branch.FlowChildren[branch.FlowChildren.Count - 1] : branch;

    internal static string WithoutNullability(string type) => type.Replace("?", "");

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
            string.Join(", ", inputs.Select(input => StateSteps(input.Argument) ?? input.Argument.ToString())),
            slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"))?.TypeArguments;
    }

    /// <summary>
    /// Infers the type arguments that C# cannot know before generation, because an argument reads the value of an
    /// earlier step. None when such a value converts to another type: only the author can say which one is meant.
    /// </summary>
    public IReadOnlyList<ITypeSymbol>? LinkTypeArguments(
        IReadOnlyList<ITypeParameterSymbol> typeParameters,
        IReadOnlyList<(ITypeSymbol Type, ExpressionSyntax Argument)> inputs)
    {
        if (!inputs.Any(input => UnboundValues.DecideType(model, input.Argument, cancellationToken))
            || InferTypeArguments(typeParameters, inputs) is not { } linked)
        {
            return null;
        }

        foreach (var (type, argument) in inputs)
        {
            for (var i = 0; i < typeParameters.Count; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(type, typeParameters[i])
                    && FindPlannedType(argument) is { } planned
                    && !model.Compilation.ClassifyCommonConversion(planned, linked[i]).IsIdentity)
                {
                    return null;
                }
            }
        }
        return linked;
    }

    // The value of a generic step when an argument reads the value of an earlier step. C# has no type for that argument
    // yet, so the plan has only the type parameter of the step. Null when the plan learns nothing.
    private string? InferCall(PlanOperationInfo node)
    {
        if (node.Call is not { Step.Arity: > 0 } call
            || FindConstructor(call) is not { ContainingType: var step } constructor
            || node.Site is not { } site
            || FindSite(site) is not InvocationExpressionSyntax invocation
            || FindGenericName(invocation.Expression) is not null)
        {
            return null;
        }

        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        var inputs = PlanNodeSemanticInspector.FindOpenInputs(
            symbols,
            constructor,
            invocation.ArgumentList.Arguments,
            offset: 0);
        if (LinkTypeArguments(step.TypeParameters, inputs) is not { } arguments
            || arguments.Any(type =>
                ReadInferredType(type, invocation.SpanStart, out _, requireWritableTuple: false) is null
            ))
        {
            return null;
        }

        var constructed = step.Construct(
            [.. arguments],
            [.. arguments.Select(static type => type.NullableAnnotation)]);
        // Only a referenced step has its interface already.
        var result = SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, model.Compilation.Assembly)
            ? ConstructedCallTypeInspector
                .Read(model.Compilation, symbols, constructed, cancellationToken)
                ?.Result?.DisplayName
            : constructed.AllInterfaces.FirstOrDefault(item => item.IsDefinition(symbols.Step))
                ?.TypeArguments[0].TypeName();
        return result == node.ValueType ? null : result;
    }

    private string? FindChangedType(
        ExpressionSyntax expression,
        string? known,
        bool preserveNullability,
        out bool mayContainNull)
    {
        mayContainNull = false;
        var text = StateSteps(expression);
        if (ReadGuessedType(expression, known, takesStep: text is not null) is not { } guessed
            || ReadSlots(expression) is not { } slots)
        {
            return null;
        }

        var type = text is not null && slots.Count == 0
            ? InferExpression(text, []) is { } inferred
                ? ReadInferredType(inferred, expression.SpanStart, out _, requireWritableTuple: false)
                : null
            : InferOrDynamic(expression, slots, out mayContainNull, preserveNullability);
        return type is not null && IsOtherType(type, guessed, expression.SpanStart) ? type : null;
    }

    // The type that the plan was built with. Without one of C#, it can come from a variable that is corrected.
    private ITypeSymbol? ReadGuessedType(ExpressionSyntax expression, string? known, bool takesStep)
    {
        var authored = model.GetTypeInfo(expression, cancellationToken).Type;
        if (ValueExpressionInspector.IsUnbound(authored) || ContainsErrorType(authored!, expression.SpanStart))
        {
            return known is null || _corrected is null ? null : ReadLinkedType(known, expression.SpanStart);
        }
        return takesStep
            || ReadsCorrectedValue(expression)
            || UnboundValues.DecideType(model, expression, cancellationToken)
                ? authored
                : null;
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

    // The type that the pattern states for the variable. Another generator can supply it, so C# does not know it yet. A
    // value that is known to have the written type needs no other one.
    private string? ReadWrittenType(SingleVariableDesignationSyntax variable, string? known)
    {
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
            && (known is null || FlowTypeInspector.Read(model.Compilation, type)?.DisplayName != known)
            ? written.ToString()
            : null;
    }

    private bool IsOtherType(string type, ITypeSymbol authored, int position)
        => ReadLinkedType(type, position) is { TypeKind: not TypeKind.Error } linked
        && !SymbolEqualityComparer.Default.Equals(linked, authored);

    // Puts the text for a switch arm below the patterns that lead to it. The arms before it prove something too.
    private string StateArm(SyntaxNode value, string text, List<SyntaxNode> conditions)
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
        // The probe has the error as a Failure, which the pattern of an error does not match.
        var conversion = IsFailure(match.GoverningExpression) ? "(object)" : "";
        return $"({conversion}({match.GoverningExpression})) switch {{ {string.Join(", ", arms)} }}";
    }

    private bool IsFailure(ExpressionSyntax expression)
        => SymbolExtensions.Unwrap(expression) is IdentifierNameSyntax read
        && FindDeclaration(read) is { } declaration
        && _slotTypes.TryGetValue(declaration, out var type)
        && type == FailureType;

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
    // operation that has no type yet did not take a guess. A later check of the generated plan reports the overload that
    // C# selects for a step.
    private bool RejectGuessedType(PlanOperationInfo node, ExpressionSyntax expression)
    {
        if (!UnboundValues.DecideType(model, expression, cancellationToken)
            || FindChangedType(expression) is not { } type)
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
