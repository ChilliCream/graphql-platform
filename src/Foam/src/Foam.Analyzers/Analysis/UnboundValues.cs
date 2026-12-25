using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the expressions whose type C# cannot know yet. The value of a step has no type before its factory is
/// generated. C# still binds a call on it to any extension method of that name, and gives the type of that method to
/// the call and to every variable that is computed from it. A helper method that has the name of a step does
/// the same to the call of the step.
/// </summary>
internal static class UnboundValues
{
    /// <summary>
    /// Reports whether the type of the expression depends on a variable without a type, directly or through the values
    /// of other variables.
    /// </summary>
    public static bool DecideType(SemanticModel model, ExpressionSyntax expression, CancellationToken cancellationToken)
        => DecideType(model, [expression], cancellationToken);

    /// <summary>
    /// Reports whether the type of a pattern or out variable depends on a variable without a type.
    /// </summary>
    public static bool DecideType(
        SemanticModel model,
        SingleVariableDesignationSyntax variable,
        CancellationToken cancellationToken)
        => DecideType(model, FindSources(model, variable, cancellationToken), cancellationToken);

    /// <summary>
    /// Reports whether the members that a call or an index can use depend on a variable without a type.
    /// </summary>
    public static bool DecideReceiver(SemanticModel model, SyntaxNode call, CancellationToken cancellationToken)
        => DecideType(model, FindReceivers(call), cancellationToken);

    /// <summary>
    /// Gets the type of the expression, or <c>null</c> when C# can only guess it.
    /// </summary>
    public static ITypeSymbol? ReadKnownType(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
        => DecideType(model, expression, cancellationToken)
            ? null
            : model.GetTypeInfo(expression, cancellationToken).Type;

    /// <summary>
    /// Reports whether C# takes the type of the expression from a helper method that has the name of a step. Without
    /// <paramref name="isStep"/>, any helper method that returns a step counts.
    /// </summary>
    public static bool ReadsHelper(
        SemanticModel model,
        ExpressionSyntax expression,
        CancellationToken cancellationToken,
        Func<SimpleNameSyntax, bool>? isStep = null)
        => DecideType(model, [expression], cancellationToken, onlyHelpers: true, isStep);

    // A plan cannot call a method that returns a step without being a factory. Such a call is rejected or runs the step of
    // the same name, whose value can have another type.
    private static bool BindsHelper(SemanticModel model, SymbolInfo info)
    {
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        // C# also gives a call the type of a method that its arguments do not fit.
        var methods = info.Symbol is { } bound ? [bound] : info.CandidateSymbols;
        return methods.OfType<IMethodSymbol>().Any(IsHelper);

        bool IsHelper(IMethodSymbol method)
        {
            var step = method.ReturnType.IsDefinition(symbols.Step)
                ? method.ReturnType
                : method.ReturnType.AllInterfaces.FirstOrDefault(item => item.IsDefinition(symbols.Step));
            return step is not null
                && !(method.ReducedFrom ?? method).HasAttribute(symbols.StepFactoryAttribute)
                && !SymbolEqualityComparer.Default.Equals(method.ContainingAssembly, step.ContainingAssembly);
        }
    }

    private static bool DecideType(
        SemanticModel model,
        IEnumerable<SyntaxNode> sources,
        CancellationToken cancellationToken,
        bool onlyHelpers = false,
        Func<SimpleNameSyntax, bool>? isStep = null)
    {
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<SyntaxNode>(sources);
        while (pending.Count != 0)
        {
            foreach (var name in ReadTypeSources(model, pending.Pop(), cancellationToken))
            {
                var info = model.GetSymbolInfo(name, cancellationToken);
                if (BindsHelper(model, info) && isStep?.Invoke(name) != false)
                {
                    return true;
                }

                var variable = info.Symbol;
                if (name is not IdentifierNameSyntax identifier
                    || !ProjectionNames.IsUnqualifiedName(identifier)
                    || variable is not (ILocalSymbol or IParameterSymbol or IRangeVariableSymbol)
                    || !visited.Add(variable))
                {
                    continue;
                }

                if (!onlyHelpers && ValueExpressionInspector.IsUnbound(model.GetTypeInfo(name, cancellationToken).Type))
                {
                    return true;
                }

                var declaration = variable.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken);
                foreach (var source in FindSources(model, declaration, cancellationToken))
                {
                    pending.Push(source);
                }
            }
        }
        return false;
    }

    private static IEnumerable<SimpleNameSyntax> ReadTypeSources(
        SemanticModel model,
        SyntaxNode source,
        CancellationToken cancellationToken)
    {
        return source.DescendantNodesAndSelf(CanDecide).OfType<SimpleNameSyntax>().Where(CanDecide);

        // An expression that states its type has it for any operand.
        bool CanDecide(SyntaxNode node)
            => node switch
            {
                CastExpressionSyntax
                or BaseObjectCreationExpressionSyntax
                or ArrayCreationExpressionSyntax
                or InterpolatedStringExpressionSyntax
                or IsPatternExpressionSyntax
                or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression or (int)SyntaxKind.AsExpression } =>
                    false,
                ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument
                    when node != source => DecidesType(
                    FindOverloads(model, call.Expression, list, cancellationToken),
                    argument,
                    static method => method.ReturnType),
                { Parent: ConditionalExpressionSyntax choice } when node != source => choice.Condition != node,
                { Parent: SwitchExpressionSyntax match } when node != source => match.GoverningExpression != node,
                _ => true
            };
    }

    // The code that gives a variable its type. A variable that states its type has none.
    private static IEnumerable<SyntaxNode> FindSources(
        SemanticModel model,
        SyntaxNode? declaration,
        CancellationToken cancellationToken)
        => declaration switch
        {
            VariableDeclaratorSyntax { Initializer.Value: { } value } => [value],
            ForEachStatementSyntax loop => [loop.Expression],
            FromClauseSyntax from => [from.Expression],
            LetClauseSyntax let => [let.Expression],
            JoinClauseSyntax join => [join.InExpression],
            JoinIntoClauseSyntax { Parent: JoinClauseSyntax join } => [join.InExpression],
            QueryContinuationSyntax { Parent: QueryBodySyntax body } => [body.SelectOrGroup],
            SingleVariableDesignationSyntax variable => FindSources(model, variable, cancellationToken),
            ParameterSyntax { Type: null } parameter => FindSources(model, parameter, cancellationToken),
            _ => []
        };

    private static IEnumerable<SyntaxNode> FindSources(
        SemanticModel model,
        SingleVariableDesignationSyntax variable,
        CancellationToken cancellationToken)
    {
        if (variable.Parent
            is DeclarationPatternSyntax
                or RecursivePatternSyntax { Type: not null }
                or DeclarationExpressionSyntax { Type.IsVar: false })
        {
            return [];
        }

        foreach (var node in variable.Ancestors())
        {
            switch (node)
            {
                case ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.OutKeyword } argument:
                    return FindSources(
                        model,
                        argument,
                        method => FindParameter(method, argument)?.Type,
                        cancellationToken);
                case IsPatternExpressionSyntax match:
                    return [match.Expression];
                case SwitchExpressionSyntax match:
                    return [match.GoverningExpression];
                case SwitchStatementSyntax match:
                    return [match.Expression];
                case AssignmentExpressionSyntax deconstruction:
                    return [deconstruction.Right];
                case ForEachVariableStatementSyntax loop:
                    return [loop.Expression];
            }
        }
        return [];
    }

    private static IEnumerable<SyntaxNode> FindSources(
        SemanticModel model,
        ParameterSyntax parameter,
        CancellationToken cancellationToken)
    {
        ExpressionSyntax lambda = parameter.FirstAncestorOrSelf<LambdaExpressionSyntax>()!;
        var index = ReadParameters((LambdaExpressionSyntax)lambda).IndexOf(parameter);
        while (lambda.Parent is ParenthesizedExpressionSyntax parentheses)
        {
            lambda = parentheses;
        }

        return lambda.Parent is ArgumentSyntax argument
            ? FindSources(
                model,
                argument,
                method => FindDelegate(method, argument)?.Parameters[index].Type,
                cancellationToken)
            : [];
    }

    // The receiver of the call and the other arguments that decide the type which 'read' gets from the called method.
    // The body of a lambda never decides the types of its own parameters.
    private static IEnumerable<SyntaxNode> FindSources(
        SemanticModel model,
        ArgumentSyntax target,
        Func<IMethodSymbol, ITypeSymbol?> read,
        CancellationToken cancellationToken)
    {
        if (target.Parent is not ArgumentListSyntax { Parent: ExpressionSyntax call } list)
        {
            return [];
        }

        var callee = (call as InvocationExpressionSyntax)?.Expression ?? call;
        var overloads = FindOverloads(model, callee, list, cancellationToken);
        var sources =
            list
                .Arguments.Where(argument => argument != target && DecidesType(overloads, argument, read))
                .ToList<SyntaxNode>();
        sources.AddRange(FindReceivers(call));
        return sources;
    }

    // The code that decides which members the call or the index can use.
    private static IEnumerable<SyntaxNode> FindReceivers(SyntaxNode call)
    {
        if (call
            is not (InvocationExpressionSyntax or ElementAccessExpressionSyntax or ElementBindingExpressionSyntax))
        {
            return [];
        }

        var callee = call switch
        {
            InvocationExpressionSyntax invocation => invocation.Expression,
            ElementAccessExpressionSyntax element => element.Expression,
            _ => null
        };
        // The receiver before '?.' or '?[' is not a part of the call.
        var receivers =
            call.Ancestors()
                .TakeWhile(static node => node is not ArgumentSyntax)
                .OfType<ConditionalAccessExpressionSyntax>()
                .Where(access => access.WhenNotNull.Span.Contains(call.Span))
                .Select(static access => access.Expression);
        return callee is null ? receivers : receivers.Prepend(callee);
    }

    // Reports whether an argument decides the type that 'read' gets from the called method. It does so when it selects
    // the overload, or when C# infers a type parameter from it that the type contains.
    private static bool DecidesType(
        IMethodSymbol[] overloads,
        ArgumentSyntax argument,
        Func<IMethodSymbol, ITypeSymbol?> read)
        => overloads.Length == 1
            ? ReadInferredType(overloads[0], argument) is { } inferred
                && read(overloads[0]) is { } type
                && SymbolExtensions.HasTypePart(
                    inferred,
                    part =>
                        part is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
                        && SymbolExtensions.HasTypePart(
                            type,
                            other => SymbolEqualityComparer.Default.Equals(other, part)))
            : !HasOneType(overloads.Select(read))
                && !HasOneType(overloads.Select(overload => FindParameter(overload, argument)?.Type));

    private static bool HasOneType(IEnumerable<ITypeSymbol?> types)
    {
        var all = types.ToArray();
        return all.Length != 0
            && all.All(type =>
                type is not null
                && !SymbolExtensions.HasOpenType(type, TypeParameterKind.Method)
                && SymbolEqualityComparer.Default.Equals(type, all[0])
            );
    }

    // C# infers type parameters from the result of a lambda, not from its parameters.
    private static ITypeSymbol? ReadInferredType(IMethodSymbol method, ArgumentSyntax argument)
        => SymbolExtensions.Unwrap(argument.Expression) is LambdaExpressionSyntax
        && FindDelegate(method, argument) is { } invoke
            ? invoke.ReturnType
            : FindParameter(method, argument)?.Type;

    // The overloads that take arguments of this number and shape.
    private static IMethodSymbol[] FindOverloads(
        SemanticModel model,
        ExpressionSyntax callee,
        ArgumentListSyntax list,
        CancellationToken cancellationToken)
    {
        return model.GetMemberGroup(callee, cancellationToken).OfType<IMethodSymbol>().Where(CanTake).ToArray();

        bool CanTake(IMethodSymbol method)
            => list.Arguments.All(argument => Fits(method, argument))
            && method.Parameters.All(parameter =>
                parameter.IsOptional
                || parameter.IsParams
                || list.Arguments.Any(argument =>
                    SymbolEqualityComparer.Default.Equals(FindParameter(method, argument), parameter)
                )
            );

        static bool Fits(IMethodSymbol method, ArgumentSyntax argument)
            => FindParameter(method, argument) is not null
            && (
                SymbolExtensions.Unwrap(argument.Expression) is not LambdaExpressionSyntax lambda
                || FindDelegate(method, argument) is not { } invoke
                || invoke.Parameters.Length == ReadParameters(lambda).Count);
    }

    private static IParameterSymbol? FindParameter(IMethodSymbol method, ArgumentSyntax argument)
    {
        if (argument.NameColon is { } name)
        {
            return method.Parameters.FirstOrDefault(parameter => parameter.Name == name.Name.Identifier.ValueText);
        }

        var index = ((ArgumentListSyntax)argument.Parent!).Arguments.IndexOf(argument);
        return index < method.Parameters.Length ? method.Parameters[index]
            : method.Parameters.LastOrDefault() is { IsParams: true } rest ? rest : null;
    }

    /// <summary>
    /// Finds the call of the delegate that the method takes for the argument.
    /// </summary>
    public static IMethodSymbol? FindDelegate(IMethodSymbol method, ArgumentSyntax argument)
        => (FindParameter(method, argument)?.Type as INamedTypeSymbol)?.DelegateInvokeMethod;

    private static List<ParameterSyntax> ReadParameters(LambdaExpressionSyntax lambda)
        => lambda is SimpleLambdaExpressionSyntax simple
            ? [simple.Parameter]
            : [.. ((ParenthesizedLambdaExpressionSyntax)lambda).ParameterList.Parameters];
}
