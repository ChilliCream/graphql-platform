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
    private readonly KnownTypeSymbols _symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
    private static readonly ConditionalWeakTable<Compilation, CompilationFacts> s_facts = new();

    private bool _hasUnresolvedTarget;
    private Dictionary<string, bool>? _childTypes;
    private PlanOperationInfo? _root;
    private Dictionary<int, string>? _linkedInputs;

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
        Dictionary<TextSpan, string>? importedArguments = null;
        HashSet<TextSpan>? captures = null;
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
        var computedTypes = (capture ?? new ComputedPlanTypes(model, method, cancellationToken)).Read(root);
        _root = root;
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
            var type = typeInfo.Type;
            if (type is null
                && typeInfo.ConvertedType?.TypeKind == TypeKind.Delegate
                && SymbolExtensions.Unwrap(expression) is SimpleNameSyntax or MemberAccessExpressionSyntax)
            {
                (delegateMethodGroups ??= []).Add(span);
            }

            if (importedArguments is not null
                && importedArguments.TryGetValue(span, out var importedType)
                && UnwrapArgument(expression) is InvocationExpressionSyntax)
            {
                ReadAlias(importedType);
                types.Add(new(span, importedType));
            }
            else if (type is { TypeKind: not TypeKind.Error })
            {
                var typed = new PlanNodeTypedExpressionInfo(span, names.Format(type));
                ReadAlias(typed.Type);
                if (captures?.Contains(span) == true
                    && (names.FindUnavailable(type) is { } || !CanNameHere(model, type, method.SpanStart)))
                {
                    var value = UnwrapArgument(expression);

                    var invalid = new TextSpan(value.SpanStart - method.SpanStart, value.Span.Length);
                    typed = typed with
                    {
                        UnwritableSpan = invalid,
                        TypeRejection = names.FindUnavailable(type) is { } unavailable
                            ? (TypeNameDiagnostic.Reason(unavailable), unavailable.TypeName())
                            : null,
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
            else if (type is { TypeKind: TypeKind.Error }
                && (expression.Parent is not ArgumentSyntax || expression.ContainsDiagnostics))
            {
                // A generated factory can leave its callback arguments untyped in the input
                // compilation. The linked plan, not this error type, supplies those types.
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
        var attachment = new PlanSemanticAttachment(calls, computedTypes, types, delegateMethodGroups);
        return new(attachment.Attach(root), method.GetLocation().GetLineSpan().StartLinePosition)
        {
            Captures = new(types.Where(static item => item.UnwritableSpan is not null)),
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
                    foreach (var condition in deps.InputConditions)
                    {
                        ReadAliases(condition.Requires);
                        ReadAliases(condition.Ensures);
                    }
                }
            }
            foreach (var argument in node.ImportedArgumentTypes)
            {
                (importedArguments ??= [])[argument.Span] = argument.Type;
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
                        foreach (var argument in arguments)
                        {
                            if (argument.Span.End <= method.SpanStart + child.Start)
                            {
                                var value = argument.Expression;
                                (captures ??= []).Add(new(value.SpanStart - method.SpanStart, value.Span.Length));
                            }
                        }
                    }
                    var target = ReadTarget(node, expression, method, computedTypes);
                    if (TypeNameDiagnostic.IsRejection(target.Rejection))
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

    private PlanNodeCallTargetInfo ReadTarget(
        PlanOperationInfo node,
        ExpressionSyntax expression,
        MethodDeclarationSyntax owner,
        EquatableArray<ComputedPlanTypeInfo> computedTypes)
    {
        var ownerPosition = owner.SpanStart;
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
                method is not null
                && !method.HasAttribute(_symbols.StepFactoryAttribute)
                && method.ReturnType.IsDefinition(_symbols.Step)
                    ? "step-returning helper"
                    : null;
            return RejectedTarget(node, rejection);
        }
        var identity = call.Step;
        var isFactory = expression is not ObjectCreationExpressionSyntax;
        var childType = node.FlowKind == Wrapper ? PlanNodeCallTargetInfo.ChildType : null;
        var symbol = FindStepSymbol(call);
        if (identity.Arity != 0
            && FindUnavailableCallType(expression, symbol, childType) is { } unavailable)
        {
            return RejectedTarget(node, TypeNameDiagnostic.Reason(unavailable)) with
            {
                RejectedType = unavailable.TypeName()
            };
        }
        var external =
            symbol is not null
            && !SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, Compilation.Assembly);
        var importedName = call.HasUnresolvedFactoryType ? null : call.ImportedTypeName;
        if (call.HasUnresolvedFactoryType
            && !call.OmitTypeArgumentsExample
            && node.FlowKind == Wrapper
            && expression is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } wrapper
            && node.FlowChildren.Count == 1
            && symbol is not null)
        {
            foreach (var computed in computedTypes)
            {
                if (computed.Address == node.FlowChildren[0].Address
                    && computed.Type is { } computedValue)
                {
                    importedName = BindImportedWrapper(wrapper, symbol, computedValue);
                    break;
                }
            }
        }
        if (call.HasUnresolvedFactoryType && importedName is null)
        {
            return ImportedRejection(node, expression);
        }
        // A successful rebind uses the computed child type instead of the original flow type.
        if (external
            && !call.HasUnresolvedFactoryType
            && node.FlowKind == Wrapper
            && node.FlowChildren is { Count: 1 }
            && node.FlowChildren[0] is { Site: not null, ValueType: { } value } child
            && (
                !CanWriteChildType(owner, value)
                || child.OpenValueType is { } open && !HasOwnedTypeParameters(open, ownerPosition)))
        {
            _hasUnresolvedTarget = true;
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
        var name = importedName is not null
            ? prefix + importedName.Substring("global::".Length)
            : prefix + (identity with { Name = CSharpIdentifier.Escape(identity.Name) }).DisplayName;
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
                _ => null
            };
            var binding = model.GetSymbolInfo(expression, cancellationToken);
            var selected = binding.Symbol as IMethodSymbol;
            var contradicted =
                node.FlowKind == Call
                && generic is null
                && symbol is not null
                && binding is { Symbol: null, CandidateSymbols.IsEmpty: true }
                && expression is InvocationExpressionSyntax authored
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
                && returned.TypeArguments.All(argument => CanNameHere(model, argument, ownerPosition)))
            {
                name +=
                    $"<{string.Join(", ", returned.TypeArguments.Select(argument => GeneratedTypeNames.For(Compilation).Format(argument)))}>";
            }
            else if (generic is not null && generic.Arity == identity.Arity)
            {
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
                    && FindTypeParameter(symbol!.TypeParameters[0].Name, ownerPosition) is null)
                {
                    openResult = symbol.TypeParameters[0].Name;
                    openExample = ShowExplicitTypeArguments(expression, symbol);
                }
            }
            else if (!contradicted
                && symbol is not null
                && InferTypeArguments(symbol, expression, childType, out _) is { } arguments)
            {
                name += $"<{string.Join(", ", arguments)}>";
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
                FactoryResult = isFactory ? name : null
            },
            name,
            hasLocalServices);
    }

    private bool IsSynchronousContract(INamedTypeSymbol step)
        => step.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass.IsDefinition(_symbols.StepContractAttribute)
                && attribute.NamedArguments.Any(static argument =>
                    argument is { Key: "IsSynchronous", Value.Value: true }
                )
            );

    private string? BindImportedWrapper(InvocationExpressionSyntax call, INamedTypeSymbol step, string value)
    {
        var argument = call.ArgumentList.Arguments[0];
        var replacement = argument.WithExpression(
            SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName($"global::Foam.IStep<{value}>")));
        var probe = call.ReplaceNode(argument, replacement);
        var authored = model.GetSymbolInfo(call, cancellationToken);
        var bound = model.GetSpeculativeSymbolInfo(call.SpanStart, probe, SpeculativeBindingOption.BindAsExpression);
        if (bound.Symbol is not IMethodSymbol candidate
            || !candidate.HasAttribute(_symbols.StepFactoryAttribute)
            || candidate.ReturnType is not INamedTypeSymbol returned
            || !SymbolEqualityComparer.Default.Equals(returned.OriginalDefinition, step.OriginalDefinition)
            || !returned.TypeArguments.All(type => CanNameHere(model, type, call.SpanStart)))
        {
            return null;
        }

        // Do not substitute into a different overload or relax the imported binder's choice.
        return Matches(authored.Symbol) || authored.CandidateSymbols.Any(Matches)
            ? GeneratedTypeNames.For(Compilation).Format(returned)
            : null;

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
    {
        if (access.Expression is not IdentifierNameSyntax { Identifier.ValueText: "Steps" })
        {
            return null;
        }

        var scope = model.GetEnclosingSymbol(access.SpanStart, cancellationToken)?.ContainingNamespace;
        return scope
            ?.GetTypeMembers(access.Name.Identifier.ValueText)
            .FirstOrDefault(type => type.Arity != 0 && type.HasAttribute(_symbols.StepAttribute));
    }

    private INamedTypeSymbol? FindStepSymbol(PlanCallInfo call)
    {
        var identity = call.Step;
        var metadata =
            call.ImportedMetadataName
            ?? (identity.DisplayName.Replace("@", "") + (identity.Arity == 0 ? "" : "`" + identity.Arity));
        var symbol = s_facts
            .GetValue(Compilation, static current => new(current))
            .GetTypes(metadata)
            .FirstOrDefault(candidate =>
                call.ExternAlias is null
                || GeneratedTypeNames.For(Compilation).AliasFor(candidate.ContainingAssembly) == call.ExternAlias
                || Compilation
                    .GetMetadataReference(candidate.ContainingAssembly)
                    ?.Properties.Aliases.Contains(call.ExternAlias) == true
            );
        _hasUnresolvedTarget |= symbol is null;
        return symbol;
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
            _ => null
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
                return names.FindUnavailable(named);
            }
        }
        if (step is not null)
        {
            InferTypeArguments(step, expression, childType, out var unavailable);
            return unavailable;
        }
        return null;
    }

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
            else if (model.GetTypeInfo(arg.Expression, cancellationToken).Type is
                { TypeKind: not TypeKind.Error } actual)
            {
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
        return inferred.Any(static type => type is null) ? null : inferred;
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
            if (model.GetTypeInfo(argument, cancellationToken).Type is { TypeKind: not TypeKind.Error } actual)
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

    // A generated factory does not exist yet. Its call returns a step, never a type parameter.
    private bool IsStepCall(ExpressionSyntax expression)
        => SymbolExtensions.Unwrap(expression) is InvocationExpressionSyntax call
        && model.GetSymbolInfo(call, cancellationToken) is { Symbol: null, CandidateSymbols.IsEmpty: true }
        && call.Expression switch
        {
            SimpleNameSyntax simple => simple,
            MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax { Identifier.ValueText: "Steps" }
            } member => member.Name,
            _ => null
        }
            is { } name
        && model
            .LookupNamespacesAndTypes(call.SpanStart, name: name.Identifier.ValueText)
            .Any(type => type.HasAttribute(_symbols.StepAttribute));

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
        return type is { TypeKind: not TypeKind.Error } ? type : null;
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

    private ITypeParameterSymbol? FindTypeParameter(string name, int position)
        => model.LookupSymbols(position, name: name).OfType<ITypeParameterSymbol>().FirstOrDefault();

    private PlanNodeCallTargetInfo ImportedRejection(PlanOperationInfo node, ExpressionSyntax expression)
    {
        var example = expression is InvocationExpressionSyntax call
            ? ImportedStepContracts.For(Compilation).VerifyExplicitTypeArguments(model, call, cancellationToken)
            : null;
        return example is null
            ? RejectedTarget(node, "unverified imported wrapper construction")
            : RejectedTarget(node, "verified factory type arguments") with { TypeArgumentsExample = example };
    }

    private bool CanWriteChildType(MethodDeclarationSyntax owner, string value)
    {
        _childTypes ??= new(StringComparer.Ordinal);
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
                && (named.ContainingType is null || CanNameHere(model, named.ContainingType, position))
                && named.TypeArguments.All(argument => CanNameHere(model, argument, position)),
            IArrayTypeSymbol array => CanNameHere(model, array.ElementType, position),
            _ => type.TypeKind != TypeKind.Error
        };

    private sealed class CompilationFacts(Compilation compilation)
    {
        private readonly ConcurrentDictionary<SyntaxTree, SemanticModel> _models = new();
        private readonly ConcurrentDictionary<
            string,
            System.Collections.Immutable.ImmutableArray<INamedTypeSymbol>
        > _types = new(StringComparer.Ordinal);

        public ILookup<string, SyntaxTree> Files { get; } =
            compilation.SyntaxTrees.ToLookup(static tree => tree.FilePath, StringComparer.Ordinal);

        public SemanticModel GetModel(SyntaxTree tree)
            => _models.GetOrAdd(tree, file => compilation.GetSemanticModel(file));

        public System.Collections.Immutable.ImmutableArray<INamedTypeSymbol> GetTypes(string name)
            => _types.GetOrAdd(name, compilation.GetTypesByMetadataName);
    }
}
