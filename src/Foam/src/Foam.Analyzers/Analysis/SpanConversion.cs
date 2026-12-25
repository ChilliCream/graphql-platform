using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the places where C# converts a variable of an inline array to a <c>Span&lt;T&gt;</c>, which can write it. C#
/// also makes this span on the way to a type that declares a conversion from <c>Span&lt;T&gt;</c>.
/// </summary>
internal static class SpanConversion
{
    /// <summary>
    /// Whether the code around the expression converts it to a <c>Span&lt;T&gt;</c>.
    /// </summary>
    /// <param name="place">The expression that names the variable.</param>
    /// <param name="model">The model of the authored code.</param>
    /// <param name="includeGuesses">
    /// Whether to count each place that can convert its value. The types of the plan decide about it later.
    /// </param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static bool IsPossible(
        ExpressionSyntax place,
        SemanticModel model,
        bool includeGuesses,
        CancellationToken cancellationToken)
    {
        if (includeGuesses)
        {
            var type = UnboundValues.ReadKnownType(model, place, cancellationToken);
            return IsSpan(type)
                || (ValueExpressionInspector.IsUnbound(type) || WritingMembers.InlineArrayElement(type!) is not null)
                    && FindContext(place, model, cancellationToken) != place;
        }

        // Without the type of the variable, the types that the code around it asks for have to decide.
        return Converts(place, model, cancellationToken) switch
        {
            true => true,
            false when !ValueExpressionInspector.IsUnbound(model.GetTypeInfo(place, cancellationToken).Type) => false,
            _ => FindContext(place, model, cancellationToken) is var context
                && context != place
                && place
                    .Ancestors()
                    .TakeWhile(node => node != context.Parent)
                    .SelectMany(node => ReadTargets(node, place, model, cancellationToken))
                    .Any(static target => target is null || SymbolExtensions.HasTypePart(target, TakesSpan))
        };
    }

    /// <summary>
    /// Reports whether C# converts the expression to a <c>Span&lt;T&gt;</c>, or <c>null</c> when the code around it
    /// does not bind.
    /// </summary>
    public static bool? Converts(ExpressionSyntax place, SemanticModel model, CancellationToken cancellationToken)
    {
        var types = model.GetTypeInfo(place, cancellationToken);
        if (IsSpan(types.Type) || IsSpan(types.ConvertedType))
        {
            return true;
        }

        var context = Unwrap(FindContext(place, model, cancellationToken));
        var value = model.GetOperation(Unwrap(place), cancellationToken);
        var isCopy = false;
        for (var operation = value; operation is not (null or IInvalidOperation); operation = operation.Parent)
        {
            if (!isCopy
                && operation is IConversionOperation conversion
                && (IsSpan(conversion.Type)
                    || conversion.OperatorMethod is { } converter && IsSpan(converter.Parameters[0].Type)))
            {
                return true;
            }
            if (operation.Syntax == context)
            {
                return false;
            }

            // The conversions of the variable itself come first.
            isCopy |= operation != value && operation is not IConversionOperation;
        }
        return null;
    }

    /// <summary>
    /// Whether the expression is the argument of a call that returns a reference, and the call takes the variable
    /// itself or a <c>ReadOnlySpan&lt;T&gt;</c> of it.
    /// </summary>
    public static bool IsReferenced(ExpressionSyntax place, SemanticModel model, CancellationToken cancellationToken)
    {
        var value = model.GetOperation(Unwrap(place), cancellationToken);
        var isSpan = false;
        var operation = value?.Parent;
        while (operation is IConversionOperation { OperatorMethod: null } or IConditionalOperation)
        {
            isSpan |= operation.Type.IsSystemType("ReadOnlySpan", arity: 1);
            operation = operation.Parent;
        }
        return operation is IArgumentOperation { Parent: IInvocationOperation call } argument
            && call.TargetMethod.RefKind == RefKind.Ref
            && (isSpan || argument.Value == value && argument.Parameter is { RefKind: not RefKind.None });
    }

    /// <summary>
    /// Finds the code that decides to which type C# converts the expression. It is the expression itself when the code
    /// around it does not convert it, and the argument when the call is one of a generated factory, which has no
    /// symbol.
    /// </summary>
    public static SyntaxNode FindContext(
        ExpressionSyntax place,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var value = place;
        var isText = false;
        while (true)
        {
            switch (value.Parent)
            {
                // These take the type that the code around them asks for, or one that fits all their parts.
                case ParenthesizedExpressionSyntax
                or CheckedExpressionSyntax
                or PostfixUnaryExpressionSyntax
                or InitializerExpressionSyntax
                or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression }
                or AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax }
                or ImplicitObjectCreationExpressionSyntax:
                    value = (ExpressionSyntax)value.Parent;
                    continue;
                case ConditionalExpressionSyntax choice when choice.Condition != value:
                    value = choice;
                    continue;
                case SwitchExpressionArmSyntax { Parent: ExpressionSyntax match }:
                    value = match;
                    continue;
                case ExpressionElementSyntax { Parent: ExpressionSyntax collection }:
                    value = collection;
                    continue;
                case ArgumentSyntax { Parent: TupleExpressionSyntax tuple }:
                    value = tuple;
                    continue;
                case ArgumentSyntax
                {
                    Parent.Parent: ImplicitObjectCreationExpressionSyntax or ImplicitElementAccessSyntax
                } argument:
                    value = (ExpressionSyntax)argument.Parent!.Parent!;
                    continue;
                case ArgumentSyntax { Parent.Parent: { } call } argument:
                    return IsFactory(call) ? argument : call;
                // A handler takes all parts of a text.
                case InterpolationSyntax { Parent: ExpressionSyntax text }:
                    value = text;
                    isText = true;
                    continue;
                case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } sum when isText:
                    value = sum;
                    continue;
                case BinaryExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.IsExpression or (int)SyntaxKind.AsExpression
                }:
                // C# copies the elements before it compares two tuples.
                case BinaryExpressionSyntax when value is TupleExpressionSyntax:
                    return value;
                case BinaryExpressionSyntax
                or CastExpressionSyntax
                or AssignmentExpressionSyntax
                or ObjectCreationExpressionSyntax
                or WithExpressionSyntax
                or ArrayCreationExpressionSyntax
                or ImplicitArrayCreationExpressionSyntax
                or StackAllocArrayCreationExpressionSyntax
                or ImplicitStackAllocArrayCreationExpressionSyntax:
                    return value.Parent;
                case EqualsValueClauseSyntax { Parent.Parent: VariableDeclarationSyntax local }:
                    return local;
                case ReturnStatementSyntax
                or YieldStatementSyntax
                or ArrowExpressionClauseSyntax
                or AnonymousFunctionExpressionSyntax:
                    switch (value.Parent.FirstAncestorOrSelf<SyntaxNode>(IsFunction))
                    {
                        case LocalFunctionStatementSyntax local:
                            return local;
                        case AnonymousFunctionExpressionSyntax lambda when !InfersResult(lambda):
                            value = lambda;
                            continue;
                        default:
                            return value;
                    }
                case SelectOrGroupClauseSyntax or QueryClauseSyntax or OrderingSyntax:
                    var query = value.FirstAncestorOrSelf<QueryExpressionSyntax>(whole => whole != value)!;
                    return ConvertsResult(query, value.Parent) ? query : value;
                default:
                    return value;
            }
        }

        static bool IsFunction(SyntaxNode node)
            => node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or MemberDeclarationSyntax;

        // A generated factory is called by its name, which can also name the step, or through a type.
        bool IsFactory(SyntaxNode node)
        {
            if (node is not InvocationExpressionSyntax call || !ReadMethods(call).IsEmpty)
            {
                return false;
            }

            var called = call.Expression;
            while (called is MemberAccessExpressionSyntax member)
            {
                called = member.Expression;
            }
            return called is SimpleNameSyntax or AliasQualifiedNameSyntax
                && model.GetSymbolInfo(called, cancellationToken)
                    is { Symbol: null or INamespaceOrTypeSymbol } info
                && info.CandidateSymbols.All(static symbol => symbol is INamespaceOrTypeSymbol);
        }

        // Whether C# takes the type of the result from the lambda itself, as it does for Map.
        bool InfersResult(AnonymousFunctionExpressionSyntax lambda)
        {
            ExpressionSyntax value = lambda;
            while (value.Parent is ParenthesizedExpressionSyntax parentheses)
            {
                value = parentheses;
            }
            if (lambda is ParenthesizedLambdaExpressionSyntax { ReturnType: not null }
                || value.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } argument
                || ((call.Expression as MemberAccessExpressionSyntax)?.Name ?? call.Expression) is GenericNameSyntax
                || IsFactory(call)
                || UnboundValues.DecideReceiver(model, call, cancellationToken))
            {
                return false;
            }

            // A call on the result of a generated factory has no methods yet. A parameter of the lambda that has the type
            // of the result gives it first, as the seed of Aggregate does.
            return ReadMethods(call)
                .All(method =>
                    UnboundValues.FindDelegate(method.ConstructedFrom, argument) is { ReturnType: var result } invoke
                    && SymbolExtensions.HasOpenType(result, TypeParameterKind.Method)
                    && !invoke.Parameters.Any(item => SharesTypeParameter(item.Type, result))
                );
        }

        static bool SharesTypeParameter(ITypeSymbol type, ITypeSymbol other)
            => SymbolExtensions.HasTypePart(
                type,
                part =>
                    part is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
                    && SymbolExtensions.HasTypePart(
                        other,
                        item => SymbolEqualityComparer.Default.Equals(item, part)));

        // Whether the operator of a clause asks for a type that is not the one of the value. The operators of LINQ and
        // of steps do not.
        bool ConvertsResult(QueryExpressionSyntax query, SyntaxNode clause)
        {
            var info = clause switch
            {
                SelectOrGroupClauseSyntax last => model.GetSymbolInfo(last, cancellationToken),
                OrderingSyntax ordering => model.GetSymbolInfo(ordering, cancellationToken),
                _ => model.GetQueryClauseInfo((QueryClauseSyntax)clause, cancellationToken).OperationInfo
            };
            var operators = info.Symbol is { } called ? [called] : info.CandidateSymbols;
            return UnboundValues.DecideType(model, query.FromClause.Expression, cancellationToken)
                || operators
                    .OfType<IMethodSymbol>()
                    .SelectMany(static method => method.ConstructedFrom.Parameters)
                    .Any(static parameter =>
                        (parameter.Type as INamedTypeSymbol)?.DelegateInvokeMethod?.ReturnType
                            is { SpecialType: not SpecialType.System_Boolean } result
                        && !SymbolExtensions.HasOpenType(result, TypeParameterKind.Method)
                    );
        }

        ImmutableArray<IMethodSymbol> ReadMethods(InvocationExpressionSyntax call)
        {
            var info = model.GetSymbolInfo(call, cancellationToken);
            var symbols =
                info.Symbol is { } called ? [called]
                : !info.CandidateSymbols.IsEmpty ? info.CandidateSymbols
                : model.GetMemberGroup(call.Expression, cancellationToken);
            return [.. symbols.OfType<IMethodSymbol>()];
        }
    }

    // The types to which the code can convert the expression in it, or null for one that is not known at all.
    private static IEnumerable<ITypeSymbol?> ReadTargets(
        SyntaxNode code,
        ExpressionSyntax place,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        return code switch
        {
            CastExpressionSyntax cast => [Read(cast)],
            VariableDeclarationSyntax local => [Read(local.Type)],
            LocalFunctionStatementSyntax local => [Read(local.ReturnType)],
            ParenthesizedLambdaExpressionSyntax { ReturnType: { } result } => [Read(result)],
            ArrayCreationExpressionSyntax or StackAllocArrayCreationExpressionSyntax => [Read((ExpressionSyntax)code)],
            ConditionalExpressionSyntax or SwitchExpressionSyntax => ReadParts((ExpressionSyntax)code),
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions.SelectMany(ReadParts),
            ImplicitStackAllocArrayCreationExpressionSyntax array =>
                array.Initializer.Expressions.SelectMany(ReadParts),
            BinaryExpressionSyntax binary => ReadOperand(binary.Left).Concat(ReadOperand(binary.Right)),
            AssignmentExpressionSyntax assignment => ReadOperand(assignment.Left),
            InitializerExpressionSyntax { Parent: BaseObjectCreationExpressionSyntax creation } => Read(creation)
                ?.GetMembers("Add")
                .SelectMany(static member => ReadParameters(member))
                .Select(static item => item.Type)
                ?? [null],
            ArgumentSyntax { Parent: BaseArgumentListSyntax { Parent: { } call } list } argument => ReadCall(
                call,
                list.Arguments.IndexOf(argument),
                argument.NameColon?.Name.Identifier.ValueText),
            QueryExpressionSyntax => [null],
            _ => []
        };

        ITypeSymbol? Read(ExpressionSyntax expression) => model.GetTypeInfo(expression, cancellationToken).Type;

        // The types of which C# chooses one that fits all parts. A part such as default has none.
        IEnumerable<ITypeSymbol?> ReadParts(ExpressionSyntax part)
            => part switch
            {
                ParenthesizedExpressionSyntax parentheses => ReadParts(parentheses.Expression),
                ConditionalExpressionSyntax choice => ReadParts(choice.WhenTrue).Concat(ReadParts(choice.WhenFalse)),
                SwitchExpressionSyntax match => match.Arms.SelectMany(arm => ReadParts(arm.Expression)),
                _ => Read(part) is { } type ? [type] : []
            };

        // An operator can take a span itself.
        IEnumerable<ITypeSymbol?> ReadOperand(ExpressionSyntax operand)
        {
            if (operand.Span.Contains(place.Span))
            {
                return [];
            }
            if (Read(operand) is not { TypeKind: not TypeKind.Error } type)
            {
                return [null];
            }

            return type.GetMembers()
                .Where(static member => member is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator })
                .SelectMany(static member => ReadParameters(member))
                .Select(static item => item.Type)
                .Prepend(type);
        }

        IEnumerable<ITypeSymbol?> ReadCall(SyntaxNode call, int index, string? name)
        {
            var info = model.GetSymbolInfo(call, cancellationToken);
            var candidates =
                info.Symbol is { } called ? [called]
                : !info.CandidateSymbols.IsEmpty ? info.CandidateSymbols
                : call switch
                {
                    InvocationExpressionSyntax invocation => model.GetMemberGroup(
                        invocation.Expression,
                        cancellationToken),
                    ElementAccessExpressionSyntax element => ImmutableArray<ISymbol>.CastUp(
                        model.GetIndexerGroup(element.Expression, cancellationToken)),
                    _ => []
                };
            if (candidates.IsEmpty)
            {
                // A generated factory takes its inputs by value.
                return FindContext(place, model, cancellationToken) is ArgumentSyntax ? [] : [null];
            }

            return candidates
                .Select(ReadParameters)
                .Where(static parameters => !parameters.IsEmpty)
                .Select(parameters =>
                    name is null
                        ? parameters[Math.Min(index, parameters.Length - 1)]
                        : parameters.FirstOrDefault(item => item.Name == name)
                )
                .OfType<IParameterSymbol>()
                .Select(static item => item.Type);
        }
    }

    // Whether C# makes a span to convert a value to the type, or to append it to a text of the type.
    private static bool TakesSpan(ITypeSymbol type)
        => ConvertsFromSpan(type)
        || type.GetMembers("AppendFormatted")
            .SelectMany(static member => ReadParameters(member))
            .Any(static item => ConvertsFromSpan(item.Type));

    private static bool ConvertsFromSpan(ITypeSymbol type)
    {
        for (var part = type; part is not null; part = part.BaseType)
        {
            if (part.GetMembers()
                    .Any(static member =>
                        member is IMethodSymbol { MethodKind: MethodKind.Conversion } converter
                        && IsSpan(converter.Parameters[0].Type)
                    ))
            {
                return true;
            }
        }
        return IsSpan(type);
    }

    private static ImmutableArray<IParameterSymbol> ReadParameters(ISymbol member)
        => member switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol indexer => indexer.Parameters,
            _ => []
        };

    // These forms have no operation of their own.
    private static SyntaxNode Unwrap(SyntaxNode node)
        => node switch
        {
            ParenthesizedExpressionSyntax parentheses => Unwrap(parentheses.Expression),
            CheckedExpressionSyntax block => Unwrap(block.Expression),
            PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } suppressed =>
                Unwrap(suppressed.Operand),
            _ => node
        };

    private static bool IsSpan(ITypeSymbol? type) => type.IsSystemType("Span", arity: 1);
}
