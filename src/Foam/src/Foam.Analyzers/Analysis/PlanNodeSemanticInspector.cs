using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.Models.PlanOperationKind;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Captures symbol information for a single linked plan before source emission.
/// </summary>
internal sealed class PlanNodeSemanticInspector(SemanticModel model, CancellationToken cancellationToken)
{
    public const string AuthoredBindingError = "authored binding error";

    private readonly KnownTypeSymbols _symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
    private static readonly ConditionalWeakTable<Compilation, CompilationFacts> s_facts = new();

    private bool _hasUnresolvedTarget;
    private HashSet<SyntaxNode>? _guesses;
    private Dictionary<string, bool>? _childTypes;
    private PlanOperationInfo? _root;
    private Dictionary<int, string>? _linkedInputs;
    private ComputedPlanTypes? _computed;

    private Compilation Compilation => model.Compilation;

    public static SyntaxTree? FindUniqueTree(Compilation compilation, string path)
    {
        var files = s_facts.GetValue(compilation, static current => new(current)).Files;
        using var trees = files[path].GetEnumerator();
        return trees.MoveNext() && trees.Current is { } tree && !trees.MoveNext() ? tree : null;
    }

    public static PlanNodeSemanticRead Read(
        Compilation compilation,
        RecordGenerationInfo record,
        CancellationToken cancellationToken)
    {
        var source = record.Authored!;
        var span = new TextSpan(source.Start, source.Method.Length);
        var facts = s_facts.GetValue(compilation, static current => new(current));
        var trees = facts.Files[source.OriginalPath ?? source.Path];
        foreach (var tree in trees)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (tree.FilePath != source.OriginalPath
                || tree.Length < span.End
                || tree.GetRoot(cancellationToken).FindNode(span, getInnermostNodeForTie: true)
                    is not MethodDeclarationSyntax method
                || method.Span != span
                || method.ToString() != source.Method)
            {
                continue;
            }

            var inspector = new PlanNodeSemanticInspector(facts.GetModel(tree), cancellationToken);
            var semantics = inspector.Read(method, record.Plan!, record.BindingErrors);
            // Duplicate paths can change which matching method is found even on a body-only edit.
            return new(semantics) { IsReusable = !inspector._hasUnresolvedTarget && trees.Count() == 1 };
        }

        return new(new(record.Plan!, new(source.Line, source.Column)));
    }

    private PlanNodeSemanticsInfo Read(
        MethodDeclarationSyntax method,
        PlanOperationInfo root,
        EquatableArray<DiagnosticInfo> bindingErrors)
    {
        var calls = new List<PlanNodeCallTargetInfo>();
        Dictionary<TextSpan, string>? boundArguments = null;
        HashSet<TextSpan>? captures = null;
        Dictionary<TextSpan, ITypeSymbol>? defaults = null;
        List<(int Index, TextSpan Span)>? rejectedCalls = null;
        var names = GeneratedTypeNames.For(Compilation);
        SortedSet<string>? aliases = null;
        var fileLocal = FileLocalReferences.ReadCandidates(method.SyntaxTree, cancellationToken);
        var omittedStaticImports = FileLocalReferences.ReadOmittedStaticImports(
            model,
            method,
            fileLocal,
            cancellationToken);
        var capture =
            fileLocal.ExtensionMethods is not null || !omittedStaticImports.IsEmpty
                ? new ComputedPlanTypes.WithLinkedInputs(model, method, cancellationToken)
                : null;
        _computed = capture ?? new ComputedPlanTypes(model, method, cancellationToken);
        var computedTypes = _computed.Read(root);
        _root = root;
        FindGuesses(root, method);
        Visit(root);
        if (rejectedCalls is { Count: > 1 })
        {
            foreach (var (index, span) in rejectedCalls)
            {
                if (calls[index].Rejection == "verified factory type arguments"
                    && rejectedCalls.Any(other => !other.Span.OverlapsWith(span)))
                {
                    // The speculative factory chain cannot clear a separate rejection.
                    calls[index] = calls[index] with
                    {
                        Rejection = "unverified imported wrapper construction",
                        TypeArgumentsExample = null
                    };
                }
            }
        }
        var types = new List<PlanNodeTypedExpressionInfo>();
        List<TextSpan>? delegateMethodGroups = null;
        foreach (var expression in method.DescendantNodes().OfType<ExpressionSyntax>())
        {
            if (expression.Parent is not (ArgumentSyntax or SwitchExpressionSyntax or IsPatternExpressionSyntax))
            {
                continue;
            }
            var span = new TextSpan(expression.SpanStart - method.SpanStart, expression.Span.Length);
            var typeInfo = model.GetTypeInfo(expression, cancellationToken);
            var type = _computed.FindChangedType(expression) ?? typeInfo.Type;
            // An argument before the child can read the value of an earlier step, whose type only the plan knows. While
            // a generated factory is missing, C# can also know the type but not that the value may be null. A method
            // group takes the type of its target, so its own type says nothing here.
            if (type is not null
                && captures?.Contains(span) == true
                && (IsOpenValue(type) || _computed.ReadsNullableValue(expression))
                && _computed.FindPlannedType(expression) is { TypeKind: not TypeKind.Delegate } planned
                && (IsOpenValue(type) || SymbolEqualityComparer.Default.Equals(planned, type)))
            {
                type = planned;
            }
            if (type is null or { TypeKind: TypeKind.Error }
                && defaults?.TryGetValue(span, out var target) == true)
            {
                type = target;
            }
            if (type is null
                && typeInfo.ConvertedType?.TypeKind == TypeKind.Delegate
                && SymbolExtensions.Unwrap(expression) is SimpleNameSyntax or MemberAccessExpressionSyntax)
            {
                (delegateMethodGroups ??= []).Add(span);
            }

            if (boundArguments is not null
                && boundArguments.TryGetValue(span, out var boundType)
                && UnwrapArgument(expression) is InvocationExpressionSyntax
                && (captures?.Contains(span) != true || !IsUnboundFactoryCapture(expression, type, method.SpanStart)))
            {
                ReadAlias(boundType);
                types.Add(new(span, boundType));
            }
            else if (type is { TypeKind: not TypeKind.Error }
                && (expression.Parent is ArgumentSyntax || !ValueExpressionInspector.IsUnbound(type)))
            {
                var typed = new PlanNodeTypedExpressionInfo(span, names.Format(type))
                {
                    IsDynamic = type.TypeKind == TypeKind.Dynamic
                };
                ReadAlias(typed.Type);
                if (captures?.Contains(span) == true
                    && (names.FindUnavailable(type) is { } || !CanNameHere(model, type, method.SpanStart)))
                {
                    var value = UnwrapArgument(expression);

                    var invalid = new TextSpan(value.SpanStart - method.SpanStart, value.Span.Length);
                    typed = typed with
                    {
                        UnwritableSpan = invalid,
                        // Only the call of a step has type arguments that could supply a missing part.
                        TypeRejection =
                            names.FindUnavailable(type) is { } unavailable
                                ? (TypeNameDiagnostic.Reason(unavailable), unavailable.TypeName())
                            : ValueExpressionInspector.HasUnboundPart(type)
                            && !type.HasAttribute(_symbols.StepContractAttribute)
                                ? ("unnameable computed value", type.TypeName()) : null,
                        TypeArgumentsExample =
                            value is InvocationExpressionSyntax invocation
                            && type is INamedTypeSymbol named
                            && named.HasAttribute(_symbols.StepContractAttribute)
                            && rejectedCalls?.Any(other => !other.Span.OverlapsWith(value.Span)) != true
                                ? ImportedStepContracts
                                    .For(Compilation)
                                    .VerifyExplicitTypeArguments(model, invocation, cancellationToken)
                                : null
                    };
                    _hasUnresolvedTarget = true;
                }
                types.Add(typed);
            }
            else if (type is not null
                && (expression.Parent is not ArgumentSyntax || expression.ContainsDiagnostics))
            {
                // A generated factory can leave its callback arguments untyped in the input
                // compilation. The linked plan, not this error type, supplies those types. A matched call
                // that C# cannot infer yet has the type parameter of its method, which has no meaning here.
                _hasUnresolvedTarget = true;
            }
        }
        if (rejectedCalls is null
            && !HasComputedRejection(computedTypes)
            && FileLocalReferences.Find(
                model,
                method,
                bindingErrors,
                cancellationToken,
                fileLocal,
                capture?.LinkedInputs,
                omittedStaticImports)
                is { } reference)
        {
            var span = new TextSpan(reference.Site.SpanStart - method.SpanStart, reference.Site.Span.Length);
            computedTypes = new([
                new(root.Address, null, TypeNameDiagnostic.FileLocal)
                {
                    RejectionSite = (span, reference.Type.TypeName())
                }
            ]);
        }
        if (names.HasReferenceAliases)
        {
            foreach (var item in computedTypes)
            {
                ReadAlias(item.Type);
            }
        }
        var attachment = new PlanSemanticAttachment(
            calls,
            computedTypes,
            types,
            delegateMethodGroups,
            _computed.DynamicConditions);
        return new(attachment.Attach(root), method.GetLocation().GetLineSpan().StartLinePosition)
        {
            Captures = new(types.Where(static item => item.UnwritableSpan is not null)),
            DynamicVariables = _computed.DynamicVariables,
            RejectedVariables = _computed.RejectedVariables,
            UnreachedCode = _computed.UnreachedCode,
            UnassignedVariables = _computed.UnassignedVariables,
            ExternAliases = aliases is null ? default : new(aliases),
            Rejection = FindRejection(root, computedTypes, calls)
        };

        void ReadAlias(string? text)
        {
            if (names.HasReferenceAliases)
            {
                GeneratedAliasMap.Collect(text, ref aliases);
            }
        }

        void ReadAliases(EquatableArray<string> types)
        {
            foreach (var type in types)
            {
                ReadAlias(type);
            }
        }

        void Visit(PlanOperationInfo node)
        {
            if (names.HasReferenceAliases)
            {
                ReadAlias(node.ValueType);
                ReadAlias(node.OperationType);
                foreach (var error in node.DeclaredErrors)
                {
                    ReadAlias(error);
                }
                if (node.Call is { Dependencies: var deps })
                {
                    ReadAliases(deps.Services);
                    ReadAliases(deps.RequiresResources);
                    ReadAliases(deps.OptionalResources);
                    ReadAliases(deps.ProvidesResources);
                    ReadAliases(deps.RequiresScope);
                    ReadAliases(deps.EnsuresResult);
                    ReadAliases(deps.RequiresResult);
                    foreach (var condition in deps.InputConditions)
                    {
                        ReadAliases(condition.Requires);
                        ReadAliases(condition.Ensures);
                    }
                }
            }
            foreach (var argument in node.BoundArgumentTypes)
            {
                (boundArguments ??= [])[argument.Span] = argument.Type;
            }

            if (node.FlowKind is Call or Wrapper or Unknown
                && node.Site is { Start: >= 0, Length: > 0 } site)
            {
                var span = new TextSpan(method.SpanStart + site.Start, site.Length);
                var expression = method
                    .FindNode(span, getInnermostNodeForTie: true)
                    .AncestorsAndSelf()
                    .OfType<ExpressionSyntax>()
                    .FirstOrDefault(expression => expression.Span == span);
                if (expression is not null)
                {
                    if (node.FlowKind == Wrapper
                        && node.FlowChildren is { Count: 1 }
                        && node.FlowChildren[0].Site is { } child)
                    {
                        var arguments = expression switch
                        {
                            InvocationExpressionSyntax call => call.ArgumentList.Arguments,
                            ObjectCreationExpressionSyntax creation => creation.ArgumentList?.Arguments ?? default,
                            _ => default
                        };
                        for (var i = 0; i < arguments.Count; i++)
                        {
                            if (arguments[i].Span.End <= method.SpanStart + child.Start)
                            {
                                var value = arguments[i].Expression;
                                var capture = new TextSpan(value.SpanStart - method.SpanStart, value.Span.Length);
                                (captures ??= []).Add(capture);
                                if (UnwrapArgument(value).IsKind(SyntaxKind.DefaultLiteralExpression)
                                    && FindDefaultType(node, arguments[i], i, computedTypes) is { } parameter)
                                {
                                    (defaults ??= [])[capture] = parameter;
                                }
                            }
                        }
                    }
                    var target = ReadTarget(node, expression, method, computedTypes);
                    if (target.Rejection == AuthoredBindingError
                        || TypeNameDiagnostic.IsRejection(target.Rejection))
                    {
                        target = target with { RejectionSpan = new TextSpan(site.Start, site.Length) };
                    }
                    if (target.Rejection is not null)
                    {
                        (rejectedCalls ??= []).Add((calls.Count, span));
                    }
                    if (names.HasReferenceAliases)
                    {
                        ReadAlias(target.StepType);
                        ReadAlias(target.FactoryResult);
                        ReadAlias(target.ContractStepType);
                    }
                    calls.Add(target);
                }
                else
                {
                    _hasUnresolvedTarget = true;
                }
            }
            foreach (var child in node.FlowChildren)
            {
                Visit(child);
            }
        }
    }

    // The first reason that is already known, in the order that the read found it: a computed type before a call.
    private static PlanNodeSemanticRejection? FindRejection(
        PlanOperationInfo root,
        EquatableArray<ComputedPlanTypeInfo> computedTypes,
        List<PlanNodeCallTargetInfo> calls)
    {
        foreach (var computed in computedTypes)
        {
            if (computed.RejectionSite is { } authored && computed.Rejection is { } reason)
            {
                return new(reason, authored.Span) { Detail = authored.Name };
            }
            if (computed.Rejection is "projection contains yield" or "projection binding error")
            {
                return new(
                    computed.Rejection,
                    FindNode(root, computed.Address)?.Site is { Start: >= 0, Length: > 0 } site ? site : null);
            }
        }
        foreach (var call in calls)
        {
            if (call.RejectionSpan is { } span && call.Rejection is { } reason)
            {
                return new(reason, span) { Detail = call.RejectedType };
            }
        }

        return null;
    }

    private static PlanOperationInfo? FindNode(PlanOperationInfo node, string address)
    {
        if (node.Address == address)
        {
            return node;
        }
        foreach (var child in node.FlowChildren)
        {
            if (FindNode(child, address) is { } found)
            {
                return found;
            }
        }
        return null;
    }

    private static bool HasComputedRejection(EquatableArray<ComputedPlanTypeInfo> types)
    {
        foreach (var type in types)
        {
            if (type.Rejection is not null)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsUnboundFactoryCapture(ExpressionSyntax expression, ITypeSymbol? type, int position)
    {
        if (type is not INamedTypeSymbol step
            || !step.HasAttribute(_symbols.StepContractAttribute)
            || CanNameHere(model, step, position)
            || expression.Parent is not ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax receiving })
        {
            return false;
        }

        // A receiving factory with fixed type arguments does not bind a factory copied as a separate argument.
        if (FindWrittenTypeArguments(receiving) is not null)
        {
            return true;
        }
        var binding = model.GetSymbolInfo(receiving, cancellationToken);
        return (binding.Symbol ?? (binding.CandidateSymbols.Length == 1 ? binding.CandidateSymbols[0] : null))
            is IMethodSymbol { IsGenericMethod: false };
    }

    private static ExpressionSyntax UnwrapArgument(ExpressionSyntax expression)
    {
        // Only parentheses and null forgiveness preserve the argument's type.
        while (
            SymbolExtensions.Unwrap(expression) is PostfixUnaryExpressionSyntax suppression
            && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression)
        )
        {
            expression = suppression.Operand;
        }
        return SymbolExtensions.Unwrap(expression);
    }

    // C# leaves out the type of a value from an earlier step, or a part of a tuple that reads one. The call of a step
    // has open type arguments instead.
    private bool IsOpenValue(ITypeSymbol type)
        => ValueExpressionInspector.IsUnbound(type)
        || ValueExpressionInspector.HasUnboundPart(type) && !type.HasAttribute(_symbols.StepContractAttribute);

    // Until the factories exist, C# can bind a call to another step than the one in the plan.
    private void FindGuesses(PlanOperationInfo node, MethodDeclarationSyntax method)
    {
        if (node.Call is { } call
            && node.Site is { Start: >= 0, Length: > 0 } site
            && method.FindNode(new TextSpan(method.SpanStart + site.Start, site.Length), getInnermostNodeForTie: true)
                is InvocationExpressionSyntax invocation
            && model.GetTypeInfo(invocation, cancellationToken).Type is INamedTypeSymbol bound
            && bound.HasAttribute(_symbols.StepContractAttribute)
            && bound.GetStepIdentity() != call.Step)
        {
            (_guesses ??= []).Add(
                (invocation.Expression as MemberAccessExpressionSyntax)?.Name ?? invocation.Expression);
        }
        foreach (var child in node.FlowChildren)
        {
            FindGuesses(child, method);
        }
    }

    private bool IsGuess(ExpressionSyntax expression)
        => _guesses is not null && UnboundValues.ReadsCall(model, expression, _guesses, cancellationToken);

    private PlanNodeCallTargetInfo ReadTarget(
        PlanOperationInfo node,
        ExpressionSyntax expression,
        MethodDeclarationSyntax owner,
        EquatableArray<ComputedPlanTypeInfo> computedTypes)
    {
        var ownerPosition = owner.SpanStart;
        if (node is CallOperationInfo { HasAuthoredBindingError: true })
        {
            return RejectedTarget(node, AuthoredBindingError);
        }
        if (node.Call is not { } call)
        {
            if (expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax access } invocation
                && invocation.ArgumentList.Arguments.Any(static item =>
                    item.Expression
                        is CastExpressionSyntax { Type: IdentifierNameSyntax { Identifier.ValueText: "dynamic" } }
                )
                && FindLocalGenericFactory(access) is not null)
            {
                return RejectedTarget(node, TypeNameDiagnostic.Dynamic);
            }
            // The logical plan has already applied the same factory resolution as the
            // default generator. Only unresolved calls can be authored helpers.
            var method =
                expression is InvocationExpressionSyntax
                    ? model.GetSymbolInfo(expression, cancellationToken).Symbol as IMethodSymbol
                    : null;
            _hasUnresolvedTarget |= method is null;
            var rejection =
                method?.HasAttribute(_symbols.StepFactoryAttribute) == false
                && method.ReturnType.IsDefinition(_symbols.Step)
                    ? "step-returning helper"
                    : null;
            return RejectedTarget(node, rejection);
        }
        var identity = call.Step;
        if (identity.PrivateOwnerArity is not null)
        {
            var type = PrivateCompositionNames.Type(identity.Name);
            var callee = expression is InvocationExpressionSyntax invocation ? invocation.Expression : expression;
            var arguments = (node as CallOperationInfo)?.PrivateTypeArguments;
            type += arguments;
            return new(node.Address, type)
            {
                ContractStepType = type,
                LocalLink = identity,
                SharedPlan = type,
                PrivateCallName = new(callee.SpanStart - ownerPosition, callee.Span.Length)
            };
        }
        var isFactory = expression is not ObjectCreationExpressionSyntax;
        var childType =
            node.FlowKind == Wrapper
                ? FindSharedChildType(node, computedTypes) ?? PlanNodeCallTargetInfo.ChildType
                : null;
        var symbol = FindStepSymbol(call);
        if (identity.Arity != 0
            && FindUnavailableCallType(expression, symbol, childType) is { } unavailable)
        {
            return RejectedTarget(node, TypeNameDiagnostic.Reason(unavailable)) with
            {
                RejectedType = unavailable.TypeName()
            };
        }
        if (identity.Arity != 0
            && symbol is not null
            && expression is InvocationExpressionSyntax generated
            && FindWrittenTypeArguments(generated) is null
            && ChangesTypeArguments(symbol, generated, FindChildType(node, computedTypes, generated.SpanStart)))
        {
            return RejectedTarget(node, "unresolved factory construction") with
            {
                TypeArgumentsExample = ShowExplicitTypeArguments(expression, symbol)
            };
        }
        var external =
            symbol is not null
            && !SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, Compilation.Assembly);
        // The plan was built with a type for the child that generated code cannot write.
        var hasOpenChild =
            external
            && node.FlowKind == Wrapper
            && node.FlowChildren is { Count: 1 }
            && node.FlowChildren[0] is { Site: not null, ValueType: not null } child
            && !CanWriteValueType(owner, child);
        var needsBinding = call.HasUnresolvedFactoryType || hasOpenChild;
        var importedName = needsBinding ? null : call.ImportedTypeName;
        if (node.FlowKind == Wrapper
            && expression is InvocationExpressionSyntax wrapper
            && node.FlowChildren is { Count: 1 }
            && node.FlowChildren[0] is { Site: { } childSite } wrapped
            && symbol is not null)
        {
            var computedValue = computedTypes.LastOrDefault(computed => computed.Address == wrapped.Address).Type;
            if (needsBinding)
            {
                // The plan has no computed type for a child whose type did not change.
                var wrappedValue = computedValue ?? (CanWriteValueType(owner, wrapped) ? wrapped.ValueType : null);
                importedName = wrappedValue is null
                    ? null
                    : BindImportedCall(wrapper, call, symbol, (ownerPosition + childSite.Start, wrappedValue));
            }
            // The type was bound before the plan knew which parts of the child's value can be null.
            else if (!call.OmitTypeArgumentsExample
                && importedName is not null
                && computedValue is not null
                && wrapped.ValueType is { } boundValue
                && computedValue != boundValue
                && ComputedPlanTypes.WithoutNullability(computedValue)
                    == ComputedPlanTypes.WithoutNullability(boundValue))
            {
                importedName =
                    BindImportedCall(wrapper, call, symbol, (ownerPosition + childSite.Start, computedValue))
                    ?? importedName;
            }
            // The conditions of the wrapper were read with the type argument that C# guessed, so another one cannot
            // replace it here.
            else if (importedName is not null
                && computedValue is not null
                && BindImportedCall(wrapper, call, symbol, (ownerPosition + childSite.Start, computedValue))
                    is { } rebound
                && NamesOtherType(importedName, rebound, wrapper.SpanStart))
            {
                return RejectedTarget(node, "unresolved factory construction") with
                {
                    TypeArgumentsExample = ShowExplicitTypeArguments(expression, symbol)
                };
            }
        }
        if (needsBinding
            && node.FlowKind == Call
            && symbol is not null
            && expression is InvocationExpressionSyntax importedCall)
        {
            importedName = BindImportedCall(importedCall, call, symbol);
        }
        if (needsBinding && importedName is null)
        {
            _hasUnresolvedTarget |= !call.HasUnresolvedFactoryType;
            return ImportedRejection(node, expression);
        }
        var methods = symbol?.GetMembers("Execute").OfType<IMethodSymbol>().ToArray() ?? [];
        // A step can expose an additional authored result interface. Use the async dispatch
        // path for such calls, but still retain the factory's constructed return type.
        var hasAlternateInterface =
            symbol is not null
            && !external
            && node.FlowKind == Call
            && symbol.AllInterfaces.Any(candidate => candidate.IsDefinition(_symbols.Step));
        var hasSharedPlan = symbol?.GetMembers("__FoamSharedPlan").Length > 0;
        var composition = hasSharedPlan || methods.Any(method => method.ReturnType.IsDefinition(_symbols.Step));
        if (external && composition && !hasSharedPlan)
        {
            return RejectedTarget(node, "referenced composition has no shared plan");
        }
        var synchronous = external ? IsSynchronousContract(symbol!) : call.IsSynchronous;
        var hasLocalServices = symbol is not null && !external && !composition && call.Dependencies.Services.Count != 0;
        var prefix = (call.ExternAlias ?? "global") + "::";
        var name =
            importedName is null
                ? prefix + (identity with { Name = CSharpIdentifier.Escape(identity.Name) }).DisplayName
            : importedName.StartsWith("global::", StringComparison.Ordinal)
                ? prefix + importedName.Substring("global::".Length) : importedName;
        string? openResult = null;
        string? openExample = null;
        if (importedName is null && identity.Arity != 0)
        {
            var generic = expression switch
            {
                InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax member }
                } => member,
                InvocationExpressionSyntax { Expression: GenericNameSyntax invocation } => invocation,
                ObjectCreationExpressionSyntax { Type: QualifiedNameSyntax { Right: GenericNameSyntax qualified } } =>
                    qualified,
                ObjectCreationExpressionSyntax { Type: AliasQualifiedNameSyntax { Name: GenericNameSyntax aliased } } =>
                    aliased,
                ObjectCreationExpressionSyntax { Type: GenericNameSyntax creation } => creation,
                MemberAccessExpressionSyntax { Name: GenericNameSyntax methodGroup } => methodGroup,
                _ => expression as GenericNameSyntax
            };
            var binding = model.GetSymbolInfo(expression, cancellationToken);
            var selected = binding.Symbol as IMethodSymbol;
            var contradicted =
                node.FlowKind == Call
                && generic is null
                && symbol is not null
                && binding is { Symbol: null, CandidateSymbols.IsEmpty: true }
                && expression is InvocationExpressionSyntax authored
                // The linked plan has inferred the type arguments from every argument.
                && !computedTypes.Any(computed => computed.Address == node.Address && computed.Type is not null)
                && ContradictsArgumentTypes(symbol, authored, owner);
            // A using alias creates a step without written type arguments. Its constructor
            // arguments can convert, so only the bound type names them.
            var bound = !isFactory
                ? generic is null
                    ? model.GetTypeInfo(expression, cancellationToken).Type
                    : null
                : selected is not null && (selected.ReducedFrom ?? selected).HasAttribute(_symbols.StepFactoryAttribute)
                    ? selected.ReturnType
                    : null;
            if (bound is INamedTypeSymbol returned
                && SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, symbol)
                && returned.TypeArguments.All(argument =>
                    CanNameHere(model, argument, ownerPosition)
                    && !GuessedLoopTypes.Contains(model, _symbols, expression, argument, cancellationToken)
                )
                // The types of the plain arguments are already checked. Only a wrapper takes one from its child.
                && !(
                    childType is null
                        ? UnboundValues.ReadsHelper(model, expression, cancellationToken)
                        : UnboundValues.IsGuessed(model, expression, cancellationToken))
                && !IsGuess(expression))
            {
                name +=
                    $"<{string.Join(", ", returned.TypeArguments.Select(argument => GeneratedTypeNames.For(Compilation).Format(argument)))}>";
            }
            else if (generic is not null && generic.Arity == identity.Arity)
            {
                if (node.FlowKind == Call
                    && symbol is not null
                    && FindUnknownValueType(symbol, methods, generic) is { } unknown)
                {
                    return RejectedTarget(node, "unknown type argument") with { RejectedType = unknown };
                }

                name += generic.TypeArgumentList.ToString();
            }
            else if (!contradicted
                && identity.Arity == 1
                && (
                    childType is not null
                    || methods.Any(method => IsResultParameter(method, symbol?.TypeParameters[0]))))
            {
                name += $"<{childType ?? PlanNodeCallTargetInfo.ResultType}>";
                if (childType is null
                    && symbol?.TypeParameters[0] is { } parameter
                    && !CanUseResultParameter(parameter, expression, ownerPosition))
                {
                    openResult =
                        node is { ValueType: { } type, OpenValueType: { } value } && ContainsParameter(value, parameter)
                            ? type
                            : CSharpIdentifier.Escape(parameter.Name);
                    openExample = ShowExplicitTypeArguments(expression, symbol);
                }
            }
            else if (!contradicted
                && symbol is not null
                && InferTypeArguments(symbol, expression, childType, out _) is { } known
                && LinkTypeArguments(
                    known,
                    symbol,
                    expression,
                    FindChildType(node, computedTypes, expression.SpanStart))
                    is { } arguments)
            {
                name += $"<{string.Join(", ", arguments)}>";
                if (HasOpenValue(node, symbol, arguments, expression, ownerPosition))
                {
                    openResult = node.ValueType;
                    openExample = ShowExplicitTypeArguments(expression, symbol);
                }
            }
            else
            {
                // A missing generated local factory cannot appear in the input compilation
                // without a declaration change. This rejection is stable on the same surface.
                _hasUnresolvedTarget |= !isFactory || external || symbol is null;
                if (isFactory)
                {
                    if (external)
                    {
                        return ImportedRejection(node, expression);
                    }
                    return RejectedTarget(node, "unresolved factory construction") with
                    {
                        TypeArgumentsExample = symbol is null ? null : ShowExplicitTypeArguments(expression, symbol)
                    };
                }
                if (composition)
                {
                    return RejectedTarget(node, "unresolved generic composition target");
                }
                return new(node.Address, null);
            }
        }
        var local = composition && !external ? (StepIdentityInfo?)identity : null;
        var linked = composition || synchronous && !hasAlternateInterface;
        return WithContractTarget(
            new(node.Address, linked ? name : null)
            {
                LocalLink = local,
                OpenResult = openResult,
                TypeArgumentsExample = openExample,
                SharedPlan = composition ? name : null,
                LeafPlan = external && !composition && HasPublicPlan(symbol!) ? name : null,
                FactoryResult = isFactory ? name : null
            },
            name,
            hasLocalServices);
    }

    // Whether the plan has the value of the step with a type parameter of the step, although the call has another type
    // for it. The plan does not take a type that an argument converts to.
    private bool HasOpenValue(
        PlanOperationInfo node,
        INamedTypeSymbol step,
        string?[] arguments,
        ExpressionSyntax expression,
        int position)
        => node.OpenValueType is { } value
        && step.TypeParameters.Any(parameter =>
            ContainsParameter(value, parameter)
            && (
                arguments[parameter.Ordinal] is PlanNodeCallTargetInfo.ResultType
                    ? !CanUseResultParameter(parameter, expression, position)
                    : ComputedPlanTypes.WithoutNullability(arguments[parameter.Ordinal]!)
                        != CSharpIdentifier.Escape(parameter.Name))
        );

    private bool ContainsParameter(FlowTypeInfo value, ITypeParameterSymbol parameter)
        => FlowTypeInspector.Read(Compilation, parameter) is { } open && value.Contains(open);

    private bool CanUseResultParameter(ITypeParameterSymbol parameter, ExpressionSyntax expression, int position)
    {
        if (CanNameHere(model, parameter, position))
        {
            return true;
        }

        // The placeholder can have the same spelling before and after inference. Only the call can show that it
        // means the owner's type parameter rather than the callee's unresolved one.
        if (FindTypeParameter(parameter.Name, position) is not { } ownerParameter
            || expression is not InvocationExpressionSyntax call
            || parameter.DeclaringType is not { } step
            || FindStepConstructor(step) is not { } constructor)
        {
            return false;
        }

        var arguments = call.ArgumentList.Arguments;
        var inputs = FindOpenInputs(_symbols, constructor, arguments, FindArgumentOffset(constructor, arguments));
        var parameters = FindReadParameters(step, inputs);
        var index = Array.IndexOf(parameters, parameter);
        return index >= 0
            && _computed!.InferTypeArguments(parameters, inputs) is { } inferred
            && SymbolEqualityComparer.Default.Equals(inferred[index], ownerParameter);
    }

    private bool HasPublicPlan(INamedTypeSymbol step)
        => step.GetMembers("Plan")
            .Any(member =>
                member is IPropertySymbol { IsStatic: true, DeclaredAccessibility: Accessibility.Public } plan
                && plan.Type.IsDefinition(_symbols.Plan)
            );

    private bool IsSynchronousContract(INamedTypeSymbol step)
        => step.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(_symbols.StepContractAttribute)
                && attribute.NamedArguments.Any(static argument =>
                    argument is { Key: "IsSynchronous", Value.Value: true }
                )
            );

    private string? BindImportedCall(
        InvocationExpressionSyntax call,
        PlanCallInfo target,
        INamedTypeSymbol step,
        (int Position, string Value)? child = null)
    {
        var arguments = call.ArgumentList.Arguments;
        // The receiver of an extension call is the first argument of the constructor.
        var receiver =
            child is { Position: var childPosition }
            && call.Expression is MemberAccessExpressionSyntax access
            && access.Expression.Span.Contains(childPosition)
                ? access.Expression
                : null;
        var offset = receiver is null ? 0 : 1;
        if (child is { Position: var position } && receiver is null && !arguments.Span.Contains(position)
            || FindStepConstructor(step) is not { } constructor
            || FindOpenInputs(_symbols, constructor, arguments, offset).Any(input => IsGuess(input.Argument)))
        {
            return null;
        }

        var names = GeneratedTypeNames.For(Compilation);
        var childStep = child is { } wrapped ? $"global::Foam.IStep<{wrapped.Value}>" : null;
        var typed = receiver is null ? call : call.ReplaceNode(receiver, TypedPlaceholder.Create(childStep!));
        var probe = typed.WithArgumentList(
            call.ArgumentList.ReplaceNodes(
                arguments,
                (argument, _) =>
                    ReadArgumentType(argument) is { } type
                        // C# infers a nullable type argument from a value that can be null.
                        ? argument.WithExpression(TypedPlaceholder.Create(type, canBeNull: type.EndsWith("?")))
                        : argument));
        var authored = model.GetSymbolInfo(call, cancellationToken);
        var bound = model.GetSpeculativeSymbolInfo(call.SpanStart, probe, SpeculativeBindingOption.BindAsExpression);
        // The constraint of a factory can reject the type of the child, so there only a bound call counts.
        if (child is { } wrapper
            && !target.OmitTypeArgumentsExample
            && bound is { Symbol: null, CandidateSymbols.Length: 1 }
            && bound.CandidateSymbols[0] is IMethodSymbol rejected
            && rejected.HasAttribute(_symbols.StepFactoryAttribute)
            && SymbolEqualityComparer.Default.Equals(rejected.ReturnType.OriginalDefinition, step.OriginalDefinition)
            && step.Arity == 1
            && FindChildParameter(constructor.OriginalDefinition) is not null
            && model
                .GetSpeculativeTypeInfo(
                    call.SpanStart,
                    SyntaxFactory.ParseTypeName(wrapper.Value),
                    SpeculativeBindingOption.BindAsTypeOrNamespace)
                .Type is { TypeKind: not TypeKind.Error } childType)
        {
            // C# rejects the authored call as well. With the type of the child, the copy repeats that error and adds none.
            return names.Format(step.OriginalDefinition.Construct(childType));
        }
        if (bound.Symbol is not IMethodSymbol candidate
            || !candidate.HasAttribute(_symbols.StepFactoryAttribute)
            || candidate.ReturnType is not INamedTypeSymbol returned
            || !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, step.OriginalDefinition)
            || !returned.TypeArguments.All(type => CanNameHere(model, type, call.SpanStart)))
        {
            return null;
        }

        // Do not substitute into a different overload or relax the imported binder's choice. C# finds no extension at
        // all while the receiver has no type.
        var isUnbound = authored is { Symbol: null, CandidateSymbols.IsEmpty: true };
        return receiver is not null && isUnbound
            || Matches(authored.Symbol)
            || authored.CandidateSymbols.Any(Matches)
                ? names.Format(returned)
                : null;

        // Without a type, the value of an earlier step keeps C# from binding the call.
        string? ReadArgumentType(ArgumentSyntax argument)
        {
            if (child is { Position: var childStart } && argument.Span.Contains(childStart))
            {
                return childStep;
            }
            if (model.GetTypeInfo(argument.Expression, cancellationToken).Type is { } known && !IsOpenValue(known)
                || FindParameter(constructor, argument, arguments.IndexOf(argument) + offset)
                    is not { Type: var parameter })
            {
                return null;
            }

            var type = child is null || SymbolExtensions.HasOpenType(parameter)
                ? _computed!.FindPlannedType(argument.Expression)
                : parameter;
            return type is null ? null : names.Format(type);
        }

        bool Matches(ISymbol? symbol)
            => symbol is IMethodSymbol factory
            && SymbolEqualityComparer.Default.Equals(candidate.OriginalDefinition, factory.OriginalDefinition);
    }

    private static PlanNodeCallTargetInfo WithContractTarget(
        PlanNodeCallTargetInfo target,
        string name,
        bool hasLocalServices)
        => target with
        {
            // The call node only shows IStep<T> without a generated step type.
            ContractStepType = hasLocalServices || target.StepType is null ? name : null,
            HasLocalServices = hasLocalServices
        };

    private INamedTypeSymbol? FindLocalGenericFactory(MemberAccessExpressionSyntax access)
        => FactoryNameResolver
            .FindQualifiedSourceScope(model, access, _symbols, cancellationToken)
            ?.FindSteps(_symbols.StepAttribute, access.Name.Identifier.ValueText)
            .FirstOrDefault(static type => type.Arity != 0);

    private INamedTypeSymbol? FindStepSymbol(PlanCallInfo call)
    {
        var symbol = FindStepSymbol(Compilation, call);
        _hasUnresolvedTarget |= symbol is null;
        return symbol;
    }

    internal static INamedTypeSymbol? FindStepSymbol(Compilation compilation, PlanCallInfo call)
    {
        if (call.ImportedMetadataName is null
            && call.ExternAlias is null
            && compilation.FindSourceStep(call.Step) is { } local)
        {
            return local;
        }

        return s_facts
            .GetValue(compilation, static current => new(current))
            .GetType(call.ImportedMetadataName ?? call.Step.GetMetadataName(), call.ExternAlias);
    }

    private static string? ShowExplicitTypeArguments(ExpressionSyntax expression, INamedTypeSymbol step)
    {
        if (expression is not InvocationExpressionSyntax call
            || call.Expression
                is not (IdentifierNameSyntax or MemberAccessExpressionSyntax { Name: IdentifierNameSyntax }))
        {
            return null;
        }
        var arguments = string.Join(
            ", ",
            step.TypeParameters.Select(static type => CSharpIdentifier.Escape(type.Name)));
        return $"{call.Expression}<{arguments}>{call.ArgumentList}";
    }

    private static PlanNodeCallTargetInfo RejectedTarget(PlanOperationInfo node, string? reason)
        => new(node.Address, null) { Rejection = reason };

    private ITypeSymbol? FindUnavailableCallType(ExpressionSyntax expression, INamedTypeSymbol? step, string? childType)
    {
        var names = GeneratedTypeNames.For(Compilation);
        var generic = expression switch
        {
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: GenericNameSyntax name } } =>
                name,
            InvocationExpressionSyntax { Expression: GenericNameSyntax name } => name,
            ObjectCreationExpressionSyntax { Type: GenericNameSyntax name } => name,
            ObjectCreationExpressionSyntax { Type: QualifiedNameSyntax { Right: GenericNameSyntax name } } => name,
            MemberAccessExpressionSyntax { Name: GenericNameSyntax name } => name,
            _ => expression as GenericNameSyntax
        };
        if (generic is not null)
        {
            foreach (var type in generic.TypeArgumentList.Arguments)
            {
                if (model.GetTypeInfo(type, cancellationToken).Type is { } bound
                    && names.FindUnavailable(bound) is { } unavailable)
                {
                    return unavailable;
                }
            }
            return null;
        }

        if (model.GetSymbolInfo(expression, cancellationToken).Symbol is IMethodSymbol selected)
        {
            var constructed =
                selected.MethodKind == MethodKind.Constructor ? selected.ContainingType : selected.ReturnType;
            if (constructed is INamedTypeSymbol named
                && SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, step?.OriginalDefinition))
            {
                return names.FindUnavailable(named)
                    ?? (
                        SymbolExtensions.ContainsDynamic(named)
                        && PatternVariableTypes.CanMistakeDynamic(model, expression, cancellationToken)
                            ? Compilation.DynamicType
                            : null);
            }
        }
        if (step is not null)
        {
            InferTypeArguments(step, expression, childType, out var unavailable);
            return unavailable;
        }
        return null;
    }

    // The type arguments that C# infers from what it knows before generation. An entry without one is null.
    private string?[]? InferTypeArguments(
        INamedTypeSymbol step,
        ExpressionSyntax expression,
        string? childType,
        out ITypeSymbol? unavailable)
    {
        var arguments = expression switch
        {
            InvocationExpressionSyntax invocation => invocation.ArgumentList.Arguments,
            ObjectCreationExpressionSyntax creation => creation.ArgumentList?.Arguments ?? default,
            _ => default
        };
        unavailable = null;
        ITypeSymbol? rejectedType = null;
        if (FindStepConstructor(step) is not { } constructor)
        {
            return null;
        }
        var inferred = new string?[step.Arity];
        var candidates = new List<ITypeSymbol>?[step.Arity];
        if (step.GetMembers("Execute").OfType<IMethodSymbol>().FirstOrDefault() is { } execute
            && step.TypeParameters.FirstOrDefault(parameter => IsResultParameter(execute, parameter))
                is { } resultParameter)
        {
            inferred[resultParameter.Ordinal] = PlanNodeCallTargetInfo.ResultType;
        }
        var offset =
            childType is not null
            && constructor.Parameters.Length == arguments.Count + 1
            && expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax }
                ? 1
                : 0;
        if (offset == 1
            && constructor.Parameters[0].Type is INamedTypeSymbol { TypeArguments.Length: 1 } child
            && child.TypeArguments[0] is ITypeParameterSymbol childParameter)
        {
            inferred[childParameter.Ordinal] = childType;
        }
        for (var i = 0; i < arguments.Count; i++)
        {
            var arg = arguments[i];
            if (FindParameter(constructor, arg, i + offset) is not { } parameter)
            {
                continue;
            }
            if (parameter.Type is INamedTypeSymbol { TypeArguments.Length: 1 } stepInput
                && stepInput.IsDefinition(_symbols.Step)
                && stepInput.TypeArguments[0] is ITypeParameterSymbol input)
            {
                inferred[input.Ordinal] = childType ?? PlanNodeCallTargetInfo.ResultType;
                candidates[input.Ordinal] = null;
            }
            else if (model.GetTypeInfo(arg.Expression, cancellationToken).Type
                    is { TypeKind: not TypeKind.Error } actual
                && !GuessedLoopTypes.Contains(model, _symbols, arg.Expression, actual, cancellationToken))
            {
                if (SymbolExtensions.ContainsDynamic(actual)
                    && PatternVariableTypes.CanMistakeDynamic(model, arg.Expression, cancellationToken))
                {
                    rejectedType ??= Compilation.DynamicType;
                }
                CollectArgumentTypes(parameter.Type, actual, expression.SpanStart, candidates, ref rejectedType);
            }
        }
        unavailable = rejectedType;
        for (var i = 0; i < candidates.Length; i++)
        {
            if (candidates[i] is not { } types)
            {
                continue;
            }
            if (LocalExtensionInference.FindCommonType(Compilation, types) is not { } common)
            {
                return null;
            }
            inferred[i] = GeneratedTypeNames.For(Compilation).Format(common);
        }
        return inferred;
    }

    private void CollectArgumentTypes(
        ITypeSymbol parameter,
        ITypeSymbol actual,
        int position,
        List<ITypeSymbol>?[] candidates,
        ref ITypeSymbol? rejectedType)
    {
        if (parameter is ITypeParameterSymbol typeParameter)
        {
            var names = GeneratedTypeNames.For(Compilation);
            if ((actual.TypeKind == TypeKind.Dynamic ? actual : names.FindUnavailable(actual)) is { } rejected)
            {
                rejectedType ??= rejected;
            }
            else if (CanNameHere(model, actual, position))
            {
                (candidates[typeParameter.Ordinal] ??= []).Add(actual);
            }
        }
        else if (parameter is INamedTypeSymbol template
            && actual is INamedTypeSymbol instance
            && SymbolEqualityComparer.Default.Equals(template.OriginalDefinition, instance.OriginalDefinition))
        {
            for (var i = 0; i < template.TypeArguments.Length; i++)
            {
                CollectArgumentTypes(
                    template.TypeArguments[i],
                    instance.TypeArguments[i],
                    position,
                    candidates,
                    ref rejectedType);
            }
        }
    }

    // An argument without a type before generation takes no part in Foam's inference. C# counts it in
    // the emitted call, so it cannot compile when its type does not convert to the inferred one.
    private bool ContradictsArgumentTypes(
        INamedTypeSymbol step,
        InvocationExpressionSyntax call,
        MethodDeclarationSyntax owner)
    {
        if (FindStepConstructor(step) is not { } constructor)
        {
            return false;
        }

        var direct = new List<ITypeSymbol>?[step.Arity];
        var nested = new List<ITypeSymbol>?[step.Arity];
        var untyped = new List<(int Ordinal, ExpressionSyntax Argument)>();
        ITypeSymbol? rejectedType = null;
        var arguments = call.ArgumentList.Arguments;
        for (var i = 0; i < arguments.Count; i++)
        {
            var argument = arguments[i].Expression;
            if (FindParameter(constructor, arguments[i], i) is not { } parameter)
            {
                continue;
            }
            if (model.GetTypeInfo(argument, cancellationToken).Type is { TypeKind: not TypeKind.Error } actual
                && !ValueExpressionInspector.HasUnboundPart(actual))
            {
                CollectArgumentTypes(
                    parameter.Type,
                    actual,
                    call.SpanStart,
                    parameter.Type is ITypeParameterSymbol ? direct : nested,
                    ref rejectedType);
            }
            else if (parameter.Type is ITypeParameterSymbol variable)
            {
                untyped.Add((variable.Ordinal, argument));
            }
        }

        foreach (var (ordinal, argument) in untyped)
        {
            // A nested position, such as List<T>, usually fixes T exactly. C# then reports the call itself.
            if (nested[ordinal] is not null)
            {
                continue;
            }

            // Without a typed argument the plan names the step's type parameter. That compiles only
            // when the owner declares the same name and C# infers the owner's parameter.
            var inferred = direct[ordinal] is { } types
                ? LocalExtensionInference.FindCommonType(Compilation, types)
                : FindTypeParameter(step.TypeParameters[ordinal].Name, owner.SpanStart);
            if (inferred is null)
            {
                continue;
            }

            if (ReadLinkedType(argument, owner) is { } linked
                    ? !Compilation.ClassifyCommonConversion(linked, inferred).IsImplicit
                    : direct[ordinal] is null && IsStepCall(argument))
            {
                return true;
            }
        }
        return false;
    }

    // The names of tuple elements and '?' make no other type. C# cannot compare a type that it does not know yet.
    private bool NamesOtherType(string first, string second, int position)
        => first != second
        && _computed!.ReadLinkedType(first, position) is { } left
        && _computed.ReadLinkedType(second, position) is { } right
        && !SymbolExtensions.HasTypePart(left, static part => part.TypeKind == TypeKind.Error)
        && !SymbolExtensions.HasTypePart(right, static part => part.TypeKind == TypeKind.Error)
        && !Compilation.ClassifyCommonConversion(left, right).IsIdentity;

    // The plan takes the type arguments from what C# binds before generation. An extension method can hide the member
    // that an argument calls until then, so C# can infer other ones from the generated call.
    private bool ChangesTypeArguments(INamedTypeSymbol step, InvocationExpressionSyntax call, ITypeSymbol? childType)
    {
        if (FindStepConstructor(step) is not { } constructor)
        {
            return false;
        }

        var arguments = call.ArgumentList.Arguments;
        var offset = FindArgumentOffset(constructor, arguments);
        var inputs = FindOpenInputs(_symbols, constructor, arguments, offset);
        var hasChangedType = inputs.Any(input => _computed!.FindChangedType(input.Argument) is not null);
        // C# leaves an argument without a type out of the inference, although it can change the type argument.
        if (!hasChangedType && !inputs.Any(input => UnboundValues.IsGuessed(model, input.Argument, cancellationToken)))
        {
            return false;
        }

        var candidates = new List<ITypeSymbol>?[step.Arity];
        ITypeSymbol? rejectedType = null;
        foreach (var (type, argument) in inputs)
        {
            if (model.GetTypeInfo(argument, cancellationToken).Type is { TypeKind: not TypeKind.Error } authored)
            {
                CollectArgumentTypes(type, authored, call.SpanStart, candidates, ref rejectedType);
            }
        }

        // 'IStep<T>' is invariant, so C# takes this type argument from the child step alone.
        if (childType is not null && FindChildParameter(constructor) is { } childParameter)
        {
            // An extension call with one type parameter is planned with the type of its receiver. Any other call is
            // planned with the types of the plain arguments.
            if (hasChangedType
                && (offset == 0 || step.Arity != 1)
                && candidates[childParameter.Ordinal] is { } others
                && !SymbolEqualityComparer.Default.Equals(
                    LocalExtensionInference.FindCommonType(Compilation, others),
                    childType))
            {
                return true;
            }

            inputs = FindOpenInputs(_symbols, CloseChildType(step, childParameter, childType), arguments, offset);
            if (inputs.Count == 0)
            {
                return false;
            }
        }

        var typeParameters = FindReadParameters(step, inputs);
        // C# has already bound the factory of a referenced step.
        var bound =
            model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol { ReturnType: INamedTypeSymbol result }
            && SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, step)
                ? result
                : null;
        if (_computed!.InferTypeArguments(typeParameters, inputs) is not { } linked)
        {
            // C# reports arguments that do not agree at the call. The conditions of a referenced step already count for
            // the type argument that C# inferred, so that one needs a proof.
            return hasChangedType
                || !SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, Compilation.Assembly);
        }

        for (var i = 0; i < typeParameters.Length; i++)
        {
            var ordinal = typeParameters[i].Ordinal;
            // Without candidates, only a lambda gives the type argument, and the plan has no guess for it.
            var guessed =
                bound is not null ? bound.TypeArguments[ordinal]
                : candidates[ordinal] is { } types ? LocalExtensionInference.FindCommonType(Compilation, types)
                : linked[i];
            // The names of tuple elements do not make another type for an argument that only had no type.
            var isSame = hasChangedType
                ? SymbolEqualityComparer.Default.Equals(guessed, linked[i])
                : guessed is not null && Compilation.ClassifyCommonConversion(guessed, linked[i]).IsIdentity;
            if (!isSame)
            {
                return true;
            }
        }
        return false;
    }

    // Supplies the type arguments that only the linked plan knows, because the arguments for them read the value of an
    // earlier step. Null when one of them stays unknown or generated code cannot name it.
    private string?[]? LinkTypeArguments(
        string?[] arguments,
        INamedTypeSymbol step,
        ExpressionSyntax expression,
        ITypeSymbol? childType)
    {
        if (arguments.All(static type => type is not null))
        {
            return arguments;
        }
        if (expression is not InvocationExpressionSyntax call || FindStepConstructor(step) is not { } constructor)
        {
            return null;
        }

        var offset = FindArgumentOffset(constructor, call.ArgumentList.Arguments);
        if (childType is not null && FindChildParameter(constructor) is { } childParameter)
        {
            constructor = CloseChildType(step, childParameter, childType);
        }
        var inputs = FindOpenInputs(_symbols, constructor, call.ArgumentList.Arguments, offset);
        var typeParameters = FindReadParameters(step, inputs);
        if (typeParameters.Length == 0 || _computed!.LinkTypeArguments(typeParameters, inputs) is not { } linked)
        {
            return null;
        }

        var names = GeneratedTypeNames.For(Compilation);
        for (var i = 0; i < typeParameters.Length; i++)
        {
            if (names.FindUnavailable(linked[i]) is null && CanNameHere(model, linked[i], call.SpanStart))
            {
                arguments[typeParameters[i].Ordinal] ??= names.Format(linked[i]);
            }
        }
        return arguments.Any(static type => type is null) ? null : arguments;
    }

    // The receiver of an extension call is the first argument of the constructor.
    private int FindArgumentOffset(IMethodSymbol constructor, SeparatedSyntaxList<ArgumentSyntax> arguments)
        => constructor.Parameters.Length == arguments.Count + 1
        && constructor.Parameters[0].Type.IsDefinition(_symbols.Step)
            ? 1
            : 0;

    private static IMethodSymbol CloseChildType(
        INamedTypeSymbol step,
        ITypeParameterSymbol childParameter,
        ITypeSymbol childType)
        => FindStepConstructor(
            step.OriginalDefinition.Construct([
                .. step.TypeParameters.Select(parameter =>
                    SymbolEqualityComparer.Default.Equals(parameter, childParameter) ? childType : parameter
                )
            ]))!;

    // The type parameters of the step that C# infers from these arguments.
    private static ITypeParameterSymbol[] FindReadParameters(
        INamedTypeSymbol step,
        List<(ITypeSymbol Type, ExpressionSyntax Argument)> inputs)
        => step
            .TypeParameters.Where(parameter =>
                inputs.Any(input =>
                    SymbolExtensions.HasTypePart(
                        input.Type,
                        part => SymbolEqualityComparer.Default.Equals(part, parameter))
                )
            )
            .ToArray();

    // The plain arguments whose parameter still has an open type. A child step is no plain argument.
    internal static List<(ITypeSymbol Type, ExpressionSyntax Argument)> FindOpenInputs(
        KnownTypeSymbols symbols,
        IMethodSymbol constructor,
        SeparatedSyntaxList<ArgumentSyntax> arguments,
        int offset)
    {
        var inputs = new List<(ITypeSymbol Type, ExpressionSyntax Argument)>();
        for (var i = 0; i < arguments.Count; i++)
        {
            if (FindParameter(constructor, arguments[i], i + offset) is { } parameter
                && !parameter.Type.IsDefinition(symbols.Step)
                && SymbolExtensions.HasOpenType(parameter.Type))
            {
                inputs.Add((parameter.Type, arguments[i].Expression));
            }
        }
        return inputs;
    }

    private ITypeParameterSymbol? FindChildParameter(IMethodSymbol constructor)
        => constructor
            .Parameters.Select(static parameter => parameter.Type)
            .OfType<INamedTypeSymbol>()
            .FirstOrDefault(type => type.IsDefinition(_symbols.Step))
            ?.TypeArguments[0] as ITypeParameterSymbol;

    private ITypeSymbol? FindChildType(
        PlanOperationInfo node,
        EquatableArray<ComputedPlanTypeInfo> computedTypes,
        int position)
    {
        if (node.FlowKind != Wrapper || node.FlowChildren.Count != 1)
        {
            return null;
        }

        var child = node.FlowChildren[0];
        var type =
            FindSharedChildType(node, computedTypes)
            ?? computedTypes.LastOrDefault(computed => computed.Address == child.Address).Type
            ?? child.ValueType;
        return type is not null && _computed!.ReadLinkedType(type, position) is { TypeKind: not TypeKind.Error } linked
            ? linked
            : null;
    }

    private static string? FindSharedChildType(
        PlanOperationInfo wrapper,
        EquatableArray<ComputedPlanTypeInfo> computedTypes)
        => computedTypes
            .LastOrDefault(computed => computed.Address == wrapper.Address + ComputedPlanTypes.ChildSuffix)
            .Type;

    // 'default' has the type of its parameter, which C# does not know before the factory of the wrapper is generated.
    private ITypeSymbol? FindDefaultType(
        PlanOperationInfo wrapper,
        ArgumentSyntax argument,
        int index,
        EquatableArray<ComputedPlanTypeInfo> computedTypes)
    {
        if (wrapper.Call is not { } call
            || FindStepSymbol(call) is not { } step
            || FindStepConstructor(step) is not { } constructor
            || FindParameter(constructor, argument, index) is not { } parameter)
        {
            return null;
        }

        if (!SymbolExtensions.HasOpenType(parameter.Type))
        {
            return parameter.Type;
        }
        return SymbolEqualityComparer.Default.Equals(parameter.Type, FindChildParameter(constructor))
            ? FindChildType(wrapper, computedTypes, argument.SpanStart)
            : null;
    }

    private static GenericNameSyntax? FindWrittenTypeArguments(InvocationExpressionSyntax call)
        => (call.Expression is MemberAccessExpressionSyntax member ? member.Name : call.Expression)
        as GenericNameSyntax;

    // A generated factory does not exist yet. Its call returns a step, never a type parameter.
    private bool IsStepCall(ExpressionSyntax expression)
    {
        if (SymbolExtensions.Unwrap(expression) is not InvocationExpressionSyntax call
            || model.GetSymbolInfo(call, cancellationToken) is not { Symbol: null } info)
        {
            return false;
        }
        return call.Expression switch
        {
            SimpleNameSyntax name when info.CandidateSymbols.IsEmpty => model
                .LookupNamespacesAndTypes(call.SpanStart, name: name.Identifier.ValueText)
                .Any(type => type.HasAttribute(_symbols.StepAttribute)),
            MemberAccessExpressionSyntax member => FactoryNameResolver
                .FindQualifiedSourceScope(model, member, _symbols, cancellationToken)
                ?.FindSteps(_symbols.StepAttribute, member.Name.Identifier.ValueText)
                .Any()
                is true,
            _ => false
        };
    }

    // The type an expression over lambda inputs or range variables has once the plan types them.
    private ITypeSymbol? ReadLinkedType(ExpressionSyntax expression, MethodDeclarationSyntax owner)
    {
        if (_linkedInputs is null)
        {
            var computed = new ComputedPlanTypes.WithLinkedInputs(model, owner, cancellationToken);
            computed.Read(_root!);
            _linkedInputs = computed.LinkedInputs ?? [];
        }

        var type = ForEachSourceBinding.Bind(
            model,
            expression,
            name =>
                VariableReferences.Find(model, name, cancellationToken) is { } reference
                && _linkedInputs.TryGetValue(reference.Declaration, out var linked)
                    ? linked
                    : null,
            cancellationToken);
        if (type is { TypeKind: not TypeKind.Error })
        {
            return type;
        }

        // The linked inputs leave out the pattern variables and the resources. The planned types have them. A lambda or
        // a method group takes the type of its target, so its own type says nothing here.
        return _computed!.FindPlannedType(expression) is { TypeKind: not TypeKind.Delegate } planned ? planned : null;
    }

    private static IMethodSymbol? FindStepConstructor(INamedTypeSymbol step)
        => step
            .InstanceConstructors.OrderByDescending(static candidate => candidate.Parameters.Length)
            .FirstOrDefault();

    private static IParameterSymbol? FindParameter(IMethodSymbol constructor, ArgumentSyntax argument, int index)
        => argument.NameColon is { } named
            ? constructor.Parameters.FirstOrDefault(parameter =>
                string.Equals(parameter.Name, named.Name.Identifier.ValueText, StringComparison.OrdinalIgnoreCase)
            )
            : constructor.Parameters.ElementAtOrDefault(index);

    // Execute carries the parameter as its value, as in IStep<T> or ValueTask<T>. A List<T> does not.
    private bool IsResultParameter(IMethodSymbol execute, ITypeParameterSymbol? parameter)
        => execute.ReturnType is INamedTypeSymbol { TypeArguments.Length: 1 } result
        && (
            result.IsDefinition(_symbols.Step)
            || result.IsDefinition(_symbols.Result)
            || ExecutionMethod.TaskKind(result) != ExecutionMethodKind.Sync)
        && SymbolEqualityComparer.Default.Equals(result.TypeArguments[0], parameter);

    // Another generator supplies the written type argument, so the plan cannot name the type of the step's value.
    private string? FindUnknownValueType(INamedTypeSymbol step, IMethodSymbol[] methods, GenericNameSyntax written)
        => step
            .TypeParameters.Where(parameter =>
                methods.Any(method =>
                    IsResultParameter(method, parameter)
                    || SymbolEqualityComparer.Default.Equals(method.ReturnType, parameter)
                )
            )
            .Select(parameter => written.TypeArgumentList.Arguments[parameter.Ordinal])
            .FirstOrDefault(argument =>
                model.GetTypeInfo(argument, cancellationToken).Type is null or { TypeKind: TypeKind.Error }
            )
            ?.ToString();

    private ITypeParameterSymbol? FindTypeParameter(string name, int position)
        => model.LookupSymbols(position, name: name).OfType<ITypeParameterSymbol>().FirstOrDefault();

    private PlanNodeCallTargetInfo ImportedRejection(PlanOperationInfo node, ExpressionSyntax expression)
    {
        var example = expression is InvocationExpressionSyntax call && !IsGuess(call)
            ? ImportedStepContracts.For(Compilation).VerifyExplicitTypeArguments(model, call, cancellationToken)
            : null;
        return example is null
            ? RejectedTarget(node, "unverified imported wrapper construction")
            : RejectedTarget(node, "verified factory type arguments") with { TypeArgumentsExample = example };
    }

    private bool CanWriteValueType(MethodDeclarationSyntax owner, PlanOperationInfo child)
        => child.ValueType is { } value
        && CanWriteChildType(owner, value)
        && (child.OpenValueType is not { } open || HasOwnedTypeParameters(open, owner.SpanStart));

    private bool CanWriteChildType(MethodDeclarationSyntax owner, string value)
    {
        _childTypes ??= [with(StringComparer.Ordinal)];
        if (!_childTypes.TryGetValue(value, out var writable))
        {
            var syntax = SyntaxFactory.ParseTypeName(value);
            // ValueType spells named types with their qualification. A bare identifier
            // must not rebind a callee's type parameter to an unrelated named type.
            writable = !syntax
                .DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(name =>
                    name.Parent is not (QualifiedNameSyntax or AliasQualifiedNameSyntax)
                    && name.Identifier.ValueText is not ("dynamic" or "nint" or "nuint")
                    && !owner
                        .Ancestors()
                        .OfType<TypeDeclarationSyntax>()
                        .Any(type =>
                            type.TypeParameterList?.Parameters.Any(parameter =>
                                parameter.Identifier.ValueText == name.Identifier.ValueText
                            )
                                is true
                        )
                );
            if (writable
                && !syntax
                    .DescendantNodesAndSelf()
                    .OfType<AliasQualifiedNameSyntax>()
                    .Any(static name => name.Alias.Identifier.Text != "global"))
            {
                var type = model
                    .GetSpeculativeTypeInfo(owner.SpanStart, syntax, SpeculativeBindingOption.BindAsTypeOrNamespace)
                    .Type;
                writable = type is { TypeKind: not TypeKind.Error } && CanNameHere(model, type, owner.SpanStart);
            }
            _childTypes.Add(value, writable);
        }
        return writable;
    }

    private bool HasOwnedTypeParameters(FlowTypeInfo type, int position)
    {
        if (type.IsTypeParameter)
        {
            return model
                .LookupSymbols(position, name: type.DisplayName.TrimStart('@').TrimEnd('?'))
                .OfType<ITypeParameterSymbol>()
                .Any(parameter =>
                    parameter.DeclaringMethod is null
                    && Equals(parameter.ContainingAssembly.Identity, type.Assembly)
                    && FlowTypeInspector.TypeParameterName(parameter) == type.Name
                );
        }
        return type.Arguments.All(argument =>
            !argument.ContainsTypeParameter || HasOwnedTypeParameters(argument, position)
        );
    }

    internal static bool CanNameHere(SemanticModel model, ITypeSymbol type, int position)
        => type switch
        {
            ITypeParameterSymbol parameter => model
                .LookupSymbols(position, name: parameter.Name)
                .Any(symbol => SymbolEqualityComparer.Default.Equals(symbol, parameter)),
            // Syntax such as Leaf.Error may refer to a symbol Foam will generate.
            INamedTypeSymbol named => !named.IsAnonymousType
                && !ValueExpressionInspector.IsUninferred(named)
                && (named.ContainingType is null || CanNameHere(model, named.ContainingType, position))
                && named.TypeArguments.All(argument => CanNameHere(model, argument, position)),
            IArrayTypeSymbol array => CanNameHere(model, array.ElementType, position),
            _ => type.TypeKind != TypeKind.Error
        };

    private sealed class CompilationFacts(Compilation compilation)
    {
        private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();
        private readonly ConcurrentDictionary<(string Name, string? Alias), INamedTypeSymbol?> _types = new();

        public ILookup<string, SyntaxTree> Files { get; } =
            compilation.SyntaxTrees.ToLookup(static tree => tree.FilePath, StringComparer.Ordinal);

        public SemanticModel GetModel(SyntaxTree tree)
            => _models.GetOrAdd(tree, file => compilation.GetSemanticModel(file));

        public INamedTypeSymbol? GetType(string name, string? alias) => _types.GetOrAdd((name, alias), FindType);

        private INamedTypeSymbol? FindType((string Name, string? Alias) key)
        {
            var names = GeneratedTypeNames.For(compilation);
            var candidates = compilation.GetTypesByMetadataName(key.Name);
            if (key.Alias is { } alias)
            {
                return candidates.FirstOrDefault(candidate => names.HasAlias(candidate.ContainingAssembly, alias));
            }

            INamedTypeSymbol? found = null;
            foreach (var candidate in candidates)
            {
                if (!compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly)
                    || names.HasReferenceAliases && names.AliasFor(candidate.ContainingAssembly) is not null)
                {
                    continue;
                }
                if (found is not null)
                {
                    return null;
                }
                found = candidate;
            }
            return found;
        }
    }
}
