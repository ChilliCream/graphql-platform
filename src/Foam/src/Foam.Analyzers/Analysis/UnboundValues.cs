using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the expressions whose type C# cannot know yet. The value of a step has no type before its factory is
/// generated. C# still binds a call on it to any extension method of that name, and gives the type of that method to
/// the call and to every variable that is computed from it. A helper method, or a step of a referenced project, that has
/// the name of a step does the same to the call of the step.
/// </summary>
internal static partial class UnboundValues
{
    /// <summary>
    /// Reports whether the type of the expression depends on a variable without a type, directly or through the values
    /// of other variables.
    /// </summary>
    public static bool DecideType(SemanticModel model, ExpressionSyntax expression, CancellationToken cancellationToken)
        => DecideType(model, [expression], cancellationToken);

    /// <summary>
    /// Reports whether C# can only guess the type of a composition. It leaves an operand without a type out of the
    /// inference, so <c>Ok(Max(1, earlier))</c> gets the type of <c>1</c>. A referenced step with the name of a step of
    /// the project does not count, because the inspection knows which one the call means.
    /// </summary>
    public static bool IsGuessed(SemanticModel model, ExpressionSyntax expression, CancellationToken cancellationToken)
        => DecideType(model, [expression], cancellationToken, isStepKnown: true);

    /// <summary>
    /// Reports whether the type of a pattern or out variable depends on a variable without a type.
    /// </summary>
    public static bool DecideType(
        SemanticModel model,
        SingleVariableDesignationSyntax variable,
        CancellationToken cancellationToken)
        => DecideType(model, FindSources(model, variable, cancellationToken), cancellationToken);

    /// <summary>
    /// Reports whether C# can give the value or the pattern variable another type once the plan knows the types of its
    /// variables and the steps are generated. A check counts for no such type.
    /// </summary>
    public static bool IsUncertain(
        SemanticModel model,
        SyntaxNode value,
        CancellationToken cancellationToken,
        bool isStepKnown = false)
        => ReadsExtensionOfStep(model, value, cancellationToken)
        || DecideType(
            model,
            value is SingleVariableDesignationSyntax variable
                ? FindSources(model, variable, cancellationToken)
                : [value],
            cancellationToken,
            isStepKnown: isStepKnown,
            countsSteps: true);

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
        => DecideType(
            model,
            [expression],
            cancellationToken,
            (name, info) => BindsHelper(model, info) && isStep?.Invoke(name) != false);

    /// <summary>
    /// Reports whether C# takes the type of the expression, the lambda parameter or the pattern variable from one of the
    /// calls, which are given by the name of the step.
    /// </summary>
    public static bool ReadsCall(
        SemanticModel model,
        SyntaxNode node,
        HashSet<SyntaxNode> calls,
        CancellationToken cancellationToken)
        => DecideType(
            model,
            node is ExpressionSyntax ? [node] : FindSources(model, node, cancellationToken),
            cancellationToken,
            (name, _) => calls.Contains(name));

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

    // C# cannot see the steps of the project yet, so it binds a call to a referenced step of the same name.
    private static bool BindsReferencedStep(SemanticModel model, SymbolInfo info)
    {
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        var methods = info.Symbol is { } bound ? [bound] : info.CandidateSymbols;
        return methods
            .OfType<IMethodSymbol>()
            .Any(method =>
                (method.ReducedFrom ?? method).HasAttribute(symbols.StepFactoryAttribute)
                && ImportedStepContracts.For(model.Compilation).HasSourceStep(method.Name)
            );
    }

    // Without isGuess, a variable without a type counts too, and so does every call that can mean another step, unless
    // the caller knows the step. With countsSteps, a step as an argument or as a receiver counts as well. With
    // followsResult, the code whose value a composition discards does not count.
    private static bool DecideType(
        SemanticModel model,
        IEnumerable<SyntaxNode> sources,
        CancellationToken cancellationToken,
        Func<SimpleNameSyntax, SymbolInfo, bool>? isGuess = null,
        bool isStepKnown = false,
        bool countsSteps = false,
        bool followsResult = false)
    {
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var pending = new Stack<SyntaxNode>(sources);
        while (pending.Count != 0)
        {
            var current = pending.Pop();
            foreach (var node in ReadTypeSources(model, current, cancellationToken, followsResult))
            {
                if (countsSteps
                    && node is ExpressionSyntax expression
                    && (expression.HasAnnotation(UncertainStep)
                        || DependsOnStep(model, expression, current, cancellationToken)))
                {
                    return true;
                }
                if (node is not SimpleNameSyntax name)
                {
                    continue;
                }

                var info = model.GetSymbolInfo(name, cancellationToken);
                if (isGuess?.Invoke(name, info)
                    ?? (BindsHelper(model, info) || !isStepKnown && BindsReferencedStep(model, info)))
                {
                    return true;
                }

                var variable = info.Symbol;
                if (name is not IdentifierNameSyntax identifier
                    || !ProjectionNames.IsUnqualifiedName(identifier)
                    || variable is not (ILocalSymbol or IParameterSymbol or IRangeVariableSymbol))
                {
                    continue;
                }

                if (followsResult && FindGroupPart(model, variable, identifier, cancellationToken) is { } part)
                {
                    pending.Push(part);
                    continue;
                }

                if (!visited.Add(variable))
                {
                    continue;
                }

                if (isGuess is null
                    && model.GetTypeInfo(name, cancellationToken).Type is var type
                    && ValueExpressionInspector.IsUnbound(type)
                    && !IsOwnTypeParameter(type, variable))
                {
                    return true;
                }

                var declaration = variable.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(cancellationToken);
                // The authored code declares the variables that a speculative expression reads from outside.
                if (declaration is not null
                    && declaration.SyntaxTree != model.SyntaxTree
                    && model.ParentModel is { } authored)
                {
                    if (countsSteps && ReadsExtensionOfStep(authored, declaration, cancellationToken)
                        || DecideType(
                            authored,
                            FindSources(authored, declaration, cancellationToken),
                            cancellationToken,
                            isGuess,
                            isStepKnown,
                            countsSteps,
                            followsResult))
                    {
                        return true;
                    }
                    continue;
                }

                if (countsSteps && ReadsExtensionOfStep(model, declaration, cancellationToken))
                {
                    return true;
                }
                foreach (var source in FindSources(model, declaration, cancellationToken))
                {
                    pending.Push(source);
                }
            }
        }
        return false;
    }

    // A variable of a generic local function can have the type parameter of the function as its type. Elsewhere, C#
    // gives an expression the type parameter of a method when it cannot infer the type argument.
    private static bool IsOwnTypeParameter(ITypeSymbol? type, ISymbol variable)
        => type is ITypeParameterSymbol { DeclaringMethod: { } method }
            && SymbolEqualityComparer.Default.Equals(method, variable.ContainingSymbol);

    private static IEnumerable<SyntaxNode> ReadTypeSources(
        SemanticModel model,
        SyntaxNode source,
        CancellationToken cancellationToken,
        bool followsResult)
    {
        return source.DescendantNodesAndSelf(node => Counts(node) && !StatesType(node)).Where(Counts);

        bool Counts(SyntaxNode node)
            => CanDecide(node) && (!followsResult || ReachesResult(model, node, source, cancellationToken));

        // An expression that states its type has it for any operand.
        static bool StatesType(SyntaxNode node)
            => node
                is CastExpressionSyntax
                    or BaseObjectCreationExpressionSyntax
                    or ArrayCreationExpressionSyntax
                    or InterpolatedStringExpressionSyntax
                    or IsPatternExpressionSyntax
            || node.RawKind is (int)SyntaxKind.IsExpression or (int)SyntaxKind.AsExpression;

        bool CanDecide(SyntaxNode node)
            => node switch
            {
                // The name of an array type has this in place of a size.
                OmittedArraySizeExpressionSyntax => false,
                ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } list } argument
                    when node != source => DecidesType(
                    FindOverloads(model, call.Expression, list, cancellationToken),
                    argument,
                    static method => method.ReturnType),
                { Parent: WithExpressionSyntax copy } when node != source => copy.Expression == node,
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
        if (variable.Parent is DeclarationPatternSyntax or DeclarationExpressionSyntax { Type.IsVar: false })
        {
            return [];
        }

        foreach (var node in variable.Ancestors())
        {
            switch (node)
            {
                // The type in 'Child { Name: var x }' or in 'Child and var x' decides, whatever the value is.
                case RecursivePatternSyntax { Type: not null }:
                case BinaryPatternSyntax { RawKind: (int)SyntaxKind.AndPattern } both
                    when !both.Left.Span.Contains(variable.Span) && StatesType(model, both.Left, cancellationToken):
                    return [];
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

    // C# parses the type in 'Child and var x' as a constant.
    private static bool StatesType(SemanticModel model, PatternSyntax pattern, CancellationToken cancellationToken)
        => pattern switch
        {
            DeclarationPatternSyntax or TypePatternSyntax or RecursivePatternSyntax { Type: not null } => true,
            ConstantPatternSyntax constant => model.GetSymbolInfo(constant.Expression, cancellationToken).Symbol
                is ITypeSymbol,
            ParenthesizedPatternSyntax inner => StatesType(model, inner.Pattern, cancellationToken),
            BinaryPatternSyntax { RawKind: (int)SyntaxKind.AndPattern } both => StatesType(
                model,
                both.Left,
                cancellationToken) || StatesType(model, both.Right, cancellationToken),
            _ => false
        };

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
                && SharesTypeParameter(inferred, type)
            : !HasOneType(overloads.Select(read))
                && !HasOneType(overloads.Select(overload => FindParameter(overload, argument)?.Type));

    private static bool SharesTypeParameter(ITypeSymbol first, ITypeSymbol second)
        => SymbolExtensions.HasTypePart(
            first,
            part =>
                part is ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method }
                && SymbolExtensions.HasTypePart(
                    second,
                    other => SymbolEqualityComparer.Default.Equals(other, part)));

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

    /// <summary>
    /// Finds the overloads that take arguments of this number and shape.
    /// </summary>
    public static IMethodSymbol[] FindOverloads(
        SemanticModel model,
        ExpressionSyntax callee,
        ArgumentListSyntax list,
        CancellationToken cancellationToken)
    {
        var hasTypeArguments =
            callee
            is GenericNameSyntax
                or MemberAccessExpressionSyntax { Name: GenericNameSyntax }
                or MemberBindingExpressionSyntax { Name: GenericNameSyntax };
        // C# gives an extension method the type arguments of its receiver, although another argument can change them.
        return model
            .GetMemberGroup(callee, cancellationToken)
            .OfType<IMethodSymbol>()
            .Select(method => hasTypeArguments ? method : method.ConstructedFrom)
            .Where(CanTake)
            .ToArray();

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

    internal static IParameterSymbol? FindParameter(IMethodSymbol method, ArgumentSyntax argument)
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
