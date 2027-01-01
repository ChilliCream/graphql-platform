using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the expressions that can leave a method as its result.
/// </summary>
internal sealed class LeafOutcomes(SemanticModel model, KnownTypeSymbols symbols, CancellationToken cancellationToken)
{
    private enum BindingPhase
    {
        Provisional,
        Final
    }

    /// <summary>
    /// Reports whether the authored signature returns an outcome, rather than a plain value.
    /// </summary>
    public static bool ReturnsOutcome(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        if (ExecutionMethod.TaskKind(type) != ExecutionMethodKind.Sync
            && type is INamedTypeSymbol { Arity: 1 } task)
        {
            type = task.TypeArguments[0];
        }
        return type.IsDefinition(symbols.Result);
    }

    internal static bool IsPrivateResultMethod(IMethodSymbol method, INamedTypeSymbol? owner, KnownTypeSymbols symbols)
        => owner is { IsRecord: true }
        && method.MethodKind == MethodKind.Ordinary
        && method.DeclaredAccessibility == Accessibility.Private
        && method.OriginalDefinition.ReturnType.IsDefinition(symbols.Result)
        && SymbolEqualityComparer.Default.Equals(method.ContainingType.OriginalDefinition, owner.OriginalDefinition);

    public static bool IsFlowCall(SymbolInfo info, KnownTypeSymbols symbols)
    {
        // A generated factory in the argument may prevent binding the invocation yet.
        return info.Symbol is { } selected
            ? IsFlowMethod(selected)
            : info.CandidateSymbols.Length > 0 && info.CandidateSymbols.All(IsFlowMethod);

        bool IsFlowMethod(ISymbol symbol)
            => symbol is IMethodSymbol method && method.ContainingType.IsDefinition(symbols.Flow);
    }

    public List<OutcomeSite> ReadResultProvisional(
        MethodDeclarationSyntax syntax,
        Action<SyntaxTree>? addDependency,
        IMethodSymbol? construction = null,
        bool deferOpenRecursion = false,
        OverloadBinder? overloads = null)
        => ReadResult(syntax, BindingPhase.Provisional, addDependency, construction, deferOpenRecursion, overloads);

    public List<OutcomeSite> ReadResultBound(
        MethodDeclarationSyntax syntax,
        IMethodSymbol? construction = null,
        bool deferOpenRecursion = false)
        => ReadResult(
            syntax,
            BindingPhase.Final,
            addDependency: null,
            construction,
            deferOpenRecursion,
            overloads: null);

    public List<ExpressionSyntax> ReadBound(
        MethodDeclarationSyntax syntax,
        bool droppingResult = false,
        bool noValue = false)
        => Read(syntax, model, BindingPhase.Final, droppingResult, noValue, unwrapCastsAndSuppressions: false);

    // A generated instance method can replace an extension that binds successfully in the first pass.
    public bool MayChangeBinding(ExpressionSyntax outcome)
        => model.GetTypeInfo(outcome, cancellationToken).Type is { TypeKind: TypeKind.Error }
        || outcome
            .DescendantNodesAndSelf(static node => node is not AnonymousFunctionExpressionSyntax)
            .OfType<InvocationExpressionSyntax>()
            .Any(call =>
                model.GetSymbolInfo(call, cancellationToken).Symbol switch
                {
                    null => true,
                    IMethodSymbol { ReducedFrom: not null, ReceiverType: { } receiver } => HasPartialReceiver(
                        call,
                        receiver),
                    _ => false
                }
            );

    private bool HasPartialReceiver(InvocationExpressionSyntax call, ITypeSymbol receiver)
    {
        var type = call.Expression is MemberAccessExpressionSyntax access
            ? model.GetTypeInfo(access.Expression, cancellationToken).Type ?? receiver
            : receiver;
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (HasPartialDeclaration(current))
            {
                return true;
            }
        }
        return type.AllInterfaces.Any(HasPartialDeclaration);

        bool HasPartialDeclaration(ITypeSymbol candidate)
            => candidate.DeclaringSyntaxReferences.Any(reference =>
                reference.GetSyntax(cancellationToken) is TypeDeclarationSyntax declaration
                && declaration.Modifiers.Any(SyntaxKind.PartialKeyword)
            );
    }

    private List<OutcomeSite> ReadResult(
        MethodDeclarationSyntax syntax,
        BindingPhase phase,
        Action<SyntaxTree>? addDependency,
        IMethodSymbol? construction,
        bool deferOpenRecursion,
        OverloadBinder? overloads)
    {
        var outcomes = new List<OutcomeSite>();
        // A leaf still requires the error type to be concrete in its helper declaration.
        var readConstructions = construction is not null;
        var root = construction ?? model.GetDeclaredSymbol(syntax, cancellationToken);
        var owner = root?.ContainingType;
        var models = new Dictionary<SyntaxTree, SemanticModel> { [model.SyntaxTree] = model };
        var definitions = new Dictionary<IMethodSymbol, List<(OutcomeSite Site, IMethodSymbol Target)>?>(
            SymbolEqualityComparer.Default);
        var active = new Dictionary<IMethodSymbol, IMethodSymbol>(SymbolEqualityComparer.Default);
        var completed = new Dictionary<IMethodSymbol, HashSet<IMethodSymbol>>(SymbolEqualityComparer.Default);
        var cyclicVisits = new HashSet<(int Target, EquatableArray<int> Callers)>();
        var constructionIds = new Dictionary<IMethodSymbol, int>(SymbolEqualityComparer.Default);
        var changes = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var visits = 0;
        var reentries = 0;
        var reportedLimit = false;
        ReadMethod(syntax, model, root, forwardingCall: null);
        return outcomes;

        IEnumerable<OutcomeSite> ReadSites(
            MethodDeclarationSyntax declaration,
            SemanticModel currentModel,
            InvocationExpressionSyntax? forwardingCall)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (
                var expression in Read(
                    declaration,
                    currentModel,
                    phase,
                    droppingResult: false,
                    noValue: false,
                    unwrapCastsAndSuppressions: true))
            {
                var binding = expression is InvocationExpressionSyntax call
                    ? currentModel.GetSymbolInfo(call, cancellationToken)
                    : default;
                yield return new(expression, declaration, currentModel, binding, forwardingCall);
            }
        }

        IMethodSymbol? ReadTarget(OutcomeSite site, out IMethodSymbol? unresolved)
        {
            unresolved = null;
            if (site.Expression is not InvocationExpressionSyntax call)
            {
                return null;
            }
            if (!readConstructions)
            {
                var binding = site.Binding;
                var candidate =
                    binding.Symbol
                    ?? (
                        phase == BindingPhase.Provisional && binding.CandidateSymbols.Length == 1
                            ? binding.CandidateSymbols[0]
                            : null);
                return candidate is IMethodSymbol selected && IsPrivateResultMethod(selected, owner, symbols)
                    ? selected
                    : null;
            }

            var candidateMethod = PrivateResultMethods.FindCall(
                site.Model,
                site.Binding,
                call,
                owner,
                symbols,
                cancellationToken);
            if (candidateMethod is null)
            {
                return null;
            }
            if (overloads is not null
                && PrivateResultMethods.NeedsFactoryBinding(site.Model, site.Binding, call, cancellationToken))
            {
                if (overloads.BindMethod(call, cancellationToken) is { } bound
                    && !PrivateResultMethods.HasUnknownArguments(bound))
                {
                    var augmented = overloads.GetModel(call)!;
                    var augmentedOwner = augmented
                        .GetEnclosingSymbol(call.SpanStart, cancellationToken)
                        ?.ContainingType;
                    if (!PrivateResultMethods.IsCandidate(
                            bound,
                            augmentedOwner,
                            KnownTypeSymbols.GetOrCreate(augmented.Compilation)))
                    {
                        return null;
                    }

                    var rebound = PrivateResultMethods.Rebind(
                        bound,
                        augmented.Compilation,
                        site.Model,
                        call.SpanStart,
                        cancellationToken);
                    if (rebound is not null)
                    {
                        return rebound;
                    }
                }
            }
            else if (site.Binding.Symbol is IMethodSymbol bound
                && !PrivateResultMethods.HasUnknownArguments(bound))
            {
                return PrivateResultMethods.IsCandidate(bound, owner, symbols) ? bound : null;
            }

            unresolved = candidateMethod;
            return null;
        }

        (MethodDeclarationSyntax Declaration, SemanticModel Model)? FindBody(IMethodSymbol method)
        {
            if (PrivateResultMethods.FindBody(method, cancellationToken) is not { } helper)
            {
                return null;
            }
            var tree = helper.SyntaxTree;
            if (!models.TryGetValue(tree, out var helperModel))
            {
                helperModel = model.Compilation.GetSemanticModel(tree);
                models.Add(tree, helperModel);
                addDependency?.Invoke(tree);
            }
            return FailingPattern.Find(helperModel, helper, cancellationToken) is null ? (helper, helperModel) : null;
        }

        List<(OutcomeSite Site, IMethodSymbol Target)> ReadCalls(
            MethodDeclarationSyntax declaration,
            SemanticModel currentModel,
            InvocationExpressionSyntax? forwardingCall,
            IMethodSymbol? construction)
        {
            var typeArguments = construction is null ? null : new MethodTypeArguments(model.Compilation, construction);
            var calls = new List<(OutcomeSite, IMethodSymbol)>();
            foreach (var site in ReadSites(declaration, currentModel, forwardingCall))
            {
                var target = ReadTarget(site, out var unresolved);
                var outcome = site with { TypeArguments = typeArguments, UnboundResultCall = unresolved };
                if (target is null)
                {
                    outcomes.Add(outcome);
                }
                else
                {
                    calls.Add((outcome, typeArguments?.Apply(target) ?? target));
                }
            }
            return calls;
        }

        HashSet<IMethodSymbol> ReadMethod(
            MethodDeclarationSyntax declaration,
            SemanticModel currentModel,
            IMethodSymbol? method,
            InvocationExpressionSyntax? forwardingCall)
        {
            var targets = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            var started = reentries;
            var constructed = readConstructions && method is { Arity: > 0 } ? method : null;
            if (constructed is not null)
            {
                active.Add(constructed.OriginalDefinition, constructed);
                targets.Add(constructed);
            }

            // A non-generic body has fixed calls. Read it once, but follow its edges from each generic path.
            var visited = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
            var pending = new Stack<List<(OutcomeSite Site, IMethodSymbol Target)>>();
            var calls = ReadCalls(declaration, currentModel, forwardingCall, constructed);
            if (constructed is null && method is not null)
            {
                visited.Add(method.OriginalDefinition);
                definitions.Add(method.OriginalDefinition, calls);
            }
            pending.Push(calls);
            while (pending.Count != 0)
            {
                foreach (var (site, target) in pending.Pop())
                {
                    if (readConstructions && target.Arity > 0)
                    {
                        if (!Follow(target, site))
                        {
                            outcomes.Add(site);
                        }
                        continue;
                    }

                    var definition = target.OriginalDefinition;
                    if (!visited.Add(definition))
                    {
                        continue;
                    }
                    if (!definitions.TryGetValue(definition, out var edges))
                    {
                        edges = FindBody(definition) is { } body
                            ? ReadCalls(body.Declaration, body.Model, (InvocationExpressionSyntax)site.Expression, null)
                            : null;
                        definitions.Add(definition, edges);
                    }
                    if (edges is not null)
                    {
                        pending.Push(edges);
                    }
                    else
                    {
                        outcomes.Add(site);
                    }
                }
            }
            if (constructed is not null)
            {
                active.Remove(constructed.OriginalDefinition);
                // A recursion cut depends on which callers are already on the path.
                if (reentries == started)
                {
                    completed.Add(constructed, targets);
                }
            }
            return targets;

            bool Follow(IMethodSymbol target, OutcomeSite site)
            {
                if (active.TryGetValue(target.OriginalDefinition, out var previous))
                {
                    reentries++;
                    RejectChangedArguments(target, previous, site);
                    return true;
                }
                if (completed.TryGetValue(target, out var reached))
                {
                    // A shared branch can encounter a different construction on this path.
                    foreach (var item in reached)
                    {
                        if (active.TryGetValue(item.OriginalDefinition, out previous))
                        {
                            RejectChangedArguments(item, previous, site);
                        }
                    }
                    targets.UnionWith(reached);
                    return true;
                }
                if (reportedLimit)
                {
                    return true;
                }

                // A recursion cut depends on the active constructions, not the order in which they were reached.
                var callers = new EquatableArray<int>(active.Values.Select(ConstructionId).OrderBy(static id => id));
                var visit = (ConstructionId(target), callers);
                if (cyclicVisits.Contains(visit))
                {
                    reentries++;
                    return true;
                }
                if (active.Count >= 128 || ++visits > 8192)
                {
                    outcomes.Add(site with { TraversalLimit = true });
                    reportedLimit = true;
                    return true;
                }
                if (FindBody(target.OriginalDefinition) is not { } body)
                {
                    return false;
                }
                var before = reentries;
                targets.UnionWith(
                    ReadMethod(body.Declaration, body.Model, target, (InvocationExpressionSyntax)site.Expression));
                if (before != reentries)
                {
                    cyclicVisits.Add(visit);
                }
                return true;
            }

            int ConstructionId(IMethodSymbol method)
            {
                if (!constructionIds.TryGetValue(method, out var id))
                {
                    id = constructionIds.Count;
                    constructionIds.Add(method, id);
                }
                return id;
            }

            void RejectChangedArguments(IMethodSymbol target, IMethodSymbol previous, OutcomeSite site)
            {
                // The emitted private step template cannot tell whether T equals a fixed argument. Each use
                // checks its constructed body before the enclosing operation can get a plan.
                if (!SymbolEqualityComparer.Default.Equals(target, previous)
                    && !(deferOpenRecursion && (HasMethodTypeArgument(target) || HasMethodTypeArgument(previous)))
                    && changes.Add(target.OriginalDefinition))
                {
                    outcomes.Add(site with { RecursiveConstruction = target });
                }
            }
        }
    }

    private static bool HasMethodTypeArgument(IMethodSymbol method)
        => method.TypeArguments.Any(static type => SymbolExtensions.HasOpenType(type, TypeParameterKind.Method));

    private List<ExpressionSyntax> Read(
        MethodDeclarationSyntax syntax,
        SemanticModel currentModel,
        BindingPhase phase,
        bool droppingResult,
        bool noValue,
        bool unwrapCastsAndSuppressions)
    {
        var outcomes = new List<ExpressionSyntax>();
        if (syntax.ExpressionBody is { } expression)
        {
            Collect(expression.Expression);
        }
        else if (syntax.Body is { } body)
        {
            foreach (
                var node in body.DescendantNodes(static n =>
                    n is not (ExpressionSyntax or LocalFunctionStatementSyntax)
                ))
            {
                if (node is ReturnStatementSyntax { Expression: { } result })
                {
                    Collect(result);
                }
            }
        }
        return outcomes;

        void Collect(ExpressionSyntax expression)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = SymbolExtensions.Unwrap(expression);
            switch (outcome)
            {
                case ThrowExpressionSyntax:
                    return;
                case AssignmentExpressionSyntax when noValue:
                    return;
                case PostfixUnaryExpressionSyntax suppression
                    when unwrapCastsAndSuppressions && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    Collect(suppression.Operand);
                    return;
                case CastExpressionSyntax cast
                    when unwrapCastsAndSuppressions
                        && currentModel.GetTypeInfo(cast.Type, cancellationToken).Type is { } target
                        && target.IsDefinition(symbols.Result)
                        && currentModel.ClassifyConversion(cast.Expression, target).IsIdentity:
                    Collect(cast.Expression);
                    return;
                case BaseObjectCreationExpressionSyntax { ArgumentList.Arguments.Count: 1 } creation
                    when noValue
                        && SymbolEqualityComparer.Default.Equals(
                            currentModel.GetTypeInfo(creation, cancellationToken).Type,
                            symbols.ValueTask):
                    Collect(creation.ArgumentList.Arguments[0].Expression);
                    return;
                case ConditionalExpressionSyntax choice:
                    Collect(choice.WhenTrue);
                    Collect(choice.WhenFalse);
                    return;
                case SwitchExpressionSyntax match:
                    foreach (var arm in match.Arms)
                    {
                        Collect(arm.Expression);
                    }
                    return;
                case BinaryExpressionSyntax choice when droppingResult && choice.IsKind(SyntaxKind.CoalesceExpression):
                    // A nullable result on the left can give the whole expression a result type.
                    outcomes.Add(choice);
                    Collect(choice.Left);
                    Collect(choice.Right);
                    return;
                case CastExpressionSyntax cast when droppingResult && IsWideningCast(cast):
                    Collect(cast.Expression);
                    return;
                case AwaitExpressionSyntax awaited
                    when droppingResult
                        && SymbolExtensions.Unwrap(awaited.Expression) is InvocationExpressionSyntax factory
                        && IsTaskResultFactory(currentModel, factory, phase):
                    Collect(factory.ArgumentList.Arguments[0].Expression);
                    return;
                case InvocationExpressionSyntax call when IsTaskResultFactory(currentModel, call, phase):
                    Collect(call.ArgumentList.Arguments[0].Expression);
                    return;
                default:
                    outcomes.Add(outcome);
                    return;
            }
        }
    }

    public bool IsWideningCast(CastExpressionSyntax cast)
        => model.GetTypeInfo(cast.Type, cancellationToken).Type is { } target
        && model.ClassifyConversion(cast.Expression, target) is { IsImplicit: true } conversion
        && (conversion.IsBoxing || conversion.IsReference);

    internal readonly record struct OutcomeSite(
        ExpressionSyntax Expression,
        MethodDeclarationSyntax Declaration,
        SemanticModel Model,
        SymbolInfo Binding,
        InvocationExpressionSyntax? ForwardingCall)
    {
        public MethodTypeArguments? TypeArguments { get; init; }

        public IMethodSymbol? RecursiveConstruction { get; init; }

        public IMethodSymbol? UnboundResultCall { get; init; }

        public bool TraversalLimit { get; init; }

        public ITypeSymbol Substitute(ITypeSymbol type) => TypeArguments?.Apply(type) ?? type;
    }

    private bool IsTaskResultFactory(SemanticModel currentModel, InvocationExpressionSyntax call, BindingPhase phase)
    {
        if (call.ArgumentList.Arguments.Count != 1
            || SymbolExtensions.NameOf(call.Expression) != "FromResult")
        {
            return false;
        }
        if (IsFrameworkFactory(currentModel.GetSymbolInfo(call, cancellationToken).Symbol))
        {
            return true;
        }

        // Generated factories in the argument can change overload resolution. The
        // member group includes framework overloads that Roslyn cannot select yet.
        if (phase == BindingPhase.Provisional)
        {
            foreach (var candidate in currentModel.GetMemberGroup(call.Expression, cancellationToken))
            {
                if (IsFrameworkFactory(candidate))
                {
                    return true;
                }
            }
        }
        return false;

        bool IsFrameworkFactory(ISymbol? symbol)
        {
            if (symbol
                is not IMethodSymbol
                {
                    Name: "FromResult",
                    IsStatic: true,
                    Arity: 1,
                    Parameters.Length: 1,
                    ContainingType: { } type
                })
            {
                return false;
            }

            return SymbolEqualityComparer.Default.Equals(type, symbols.Task)
                || SymbolEqualityComparer.Default.Equals(type, symbols.ValueTask);
        }
    }
}
