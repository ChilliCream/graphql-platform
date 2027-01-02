using System.Collections.Immutable;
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
/// Supplies missing scalar types using the linked plan's lexical bindings.
/// </summary>
internal partial class ComputedPlanTypes(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    public const string ChildValueRejection = "child value type";
    public const string OkValueRejection = "unsupported Ok value";
    public const string RefStructRejection = "ref struct in a branch";

    // Follows the address of a wrapper that takes its child with other tuple element names than the child has.
    public const string ChildSuffix = ".child";

    private readonly GeneratedTypeNames _names = GeneratedTypeNames.For(model.Compilation);
    private readonly VariableWrites _writes = new(model, method, cancellationToken);
    private Dictionary<string, List<ProjectionNames.Declaration>>? _declaredNames;

    // The types of the pattern variables and resources, by declaration. Their copies receive them as slots.
    private readonly Dictionary<int, string> _variableTypes = [];
    private readonly SortedDictionary<int, (string Reason, string Type)> _rejectedVariables = [];
    private List<ComputedPlanTypeInfo>? _types;
    private (TextSpan Span, string Name)? _copiedWrite;
    private PlanOperationInfo? _root;

    // The copies of the authored code that FindWrite has bound with the types of the plan, or null for code that cannot
    // be bound on its own.
    private readonly Dictionary<SyntaxNode, (SemanticModel Model, SyntaxNode Code)?> _linkedCode = [];

    /// <summary>
    /// Receives each piece of code that is bound again with the types of the plan. Tests count them.
    /// </summary>
    internal static AsyncLocal<Action<SyntaxNode>?> LinkHook { get; } = new();

    // Put the optional capture state on the gated path, not on every composition.
    internal sealed class WithLinkedInputs(
        SemanticModel model,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken) : ComputedPlanTypes(model, method, cancellationToken)
    {
        public Dictionary<int, string>? LinkedInputs { get; private set; }

        public void Capture(SyntaxToken identifier, string? type)
        {
            if (type is not null)
            {
                (LinkedInputs ??= [])[identifier.SpanStart] = type;
            }
        }
    }

    /// <summary>
    /// The pattern and out variables of a type that no value of the plan can have, with the reason and the name of the
    /// type. Read fills them.
    /// </summary>
    public EquatableArray<(int Declaration, string Reason, string Type)> RejectedVariables
        => new(_rejectedVariables.Select(static item => (item.Key, item.Value.Reason, item.Value.Type)));

    public EquatableArray<ComputedPlanTypeInfo> Read(PlanOperationInfo root)
    {
        _root = root;
        Visit(root, [], needsType: false);
        CheckConditionVariables(root);
        ReadUnreachedCode();
        if (method.ParameterList.Parameters.Count != 0)
        {
            _copiedWrite ??= FindParameterWrite();
        }
        return _copiedWrite is { } write
                ? new([new(root.Address, null, "expression writes slot") { RejectionSite = write }])
            : _types is null ? default : new(_types);
    }

    private (string? Type, bool IsRebound) Visit(
        PlanOperationInfo node,
        IReadOnlyList<Slot> scope,
        bool needsType = true,
        bool recoverySource = false,
        IReadOnlyList<Slot>? writeScope = null,
        bool discardsValue = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CheckCopiedExpressions(node, writeScope ?? scope);
        return node.Accept(Walker, new(scope, needsType, recoverySource, writeScope) { DiscardsValue = discardsValue });
    }

    private (string? Type, bool IsRebound) VisitChildren(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        var known = node.ValueType;
        foreach (var child in node.FlowChildren)
        {
            Visit(child, scope, writeScope: writeScope);
        }

        return (known, false);
    }

    private (string? Type, bool IsRebound) ReadScope(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        string? body = null;
        for (var i = 0; i < node.FlowChildren.Count; i++)
        {
            var type = Visit(node.FlowChildren[i], scope, writeScope: writeScope).Type;
            body = i == 0 ? type : body;
        }
        return (node.FlowChildren.Count == 0 ? null : ReadCorrection(node, 0)) ?? PassOn(node, body);
    }

    private (string? Type, bool IsRebound) ReadIfNull(IfNullOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        var source = Visit(node.FlowChildren[0], scope, writeScope: writeScope).Type;
        Visit(node.FlowChildren[1], scope, writeScope: writeScope);
        var type =
            source?.EndsWith("?", StringComparison.Ordinal) == true ? source.Substring(0, source.Length - 1) : source;
        return type is null || type == node.ValueType ? (node.ValueType, false)
            : IsCorrected(node.FlowChildren[0]) ? SaveCorrection(node, type) : SaveResult(node, type);
    }

    private (string? Type, bool IsRebound) ReadChoice(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        CheckCondition(node);
        ReadCondition(node, scope);
        var types = new string?[node.FlowChildren.Count];
        for (var i = 0; i < types.Length; i++)
        {
            types[i] = Visit(node.FlowChildren[i], scope, writeScope: writeScope).Type;
        }
        if (InferSharedNullability(node, types) is { } shared)
        {
            return shared == node.ValueType ? (shared, false) : SaveCorrection(node, shared);
        }

        for (var i = 0; i < node.FlowChildren.Count; i++)
        {
            if (ReadCorrection(node, i) is { } corrected)
            {
                return corrected;
            }
        }
        return PassOn(node, types.FirstOrDefault(static type => type is not null));
    }

    // An operation whose value is the one of a child has no type of its own while the child's was not known.
    private (string? Type, bool IsRebound) PassOn(PlanOperationInfo node, string? child)
        => node.ValueType is null && child is not null ? SaveResult(node, child) : (node.ValueType, false);

    private (string? Type, bool IsRebound) ReadContinuation(PlanOperationInfo node, TypeSite context)
    {
        var (scope, needsType, recoverySource, writeScope) = context;
        var known = node.ValueType;
        var input = Visit(
            node.FlowChildren[0],
            scope,
            recoverySource: recoverySource && node.FlowKind == Do,
            writeScope: writeScope);
        var tupleItems =
            node.LocalNames.Count > 1 && input.Type is { } tuple
                ? TupleItems.Types(tuple, node.LocalNames.Count)
                : null;
        var inner = BindContinuation(scope, node, input.Type, tupleItems);
        var innerWrites = writeScope is null ? null : BindContinuation(writeScope, node, input.Type, tupleItems);
        if (node.Form == PlanForm.Map
            && node.FlowChildren[1] is { Site: { } projectionSite } projection)
        {
            var site = FindSite(projectionSite);
            if (this is WithLinkedInputs capture && site is not null)
            {
                CaptureInputs(capture, site, input.Type, tupleItems);
            }

            return (
                ReadProjection(
                    node,
                    site,
                    inner,
                    needsType,
                    projection.ValueType,
                    writeScope: innerWrites,
                    discardsValue: context.DiscardsValue),
                IsCorrected(node));
        }

        if (this is WithLinkedInputs continuation
            && node.Form == PlanForm.Lambda
            && input.Type is not null
            && node.Site is { } callSite
            && FindSite(callSite) is InvocationExpressionSyntax call
            && SymbolExtensions.Unwrap(call.ArgumentList.Arguments[0].Expression) is LambdaExpressionSyntax lambda)
        {
            CaptureInputs(continuation, lambda.Body, input.Type, tupleItems);
        }

        var output = Visit(
            node.FlowChildren[1],
            inner,
            needsType || node.FlowKind == Do,
            recoverySource && node.FlowKind == Bind,
            innerWrites,
            discardsValue: node is { FlowKind: Do, Form: PlanForm.Lambda });
        var result = node.FlowKind == Do ? input : output;
        if (result.IsRebound || tupleItems is not null && known is null && result.Type is not null)
        {
            return SaveResult(node, result.Type);
        }

        if (known is null && result.Type is not null)
        {
            // An operation that takes this one as its input reads the type here.
            (_types ??= []).Add(new(node.Address, result.Type, null));
        }
        return (known ?? result.Type, false);
    }

    private (string? Type, bool IsRebound) ReadGroup(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        var known = node.ValueType;
        var types = new string?[node.FlowChildren.Count];
        var rebound = false;
        for (var i = 0; i < types.Length; i++)
        {
            var branch = Visit(node.FlowChildren[i], scope, writeScope: writeScope);
            types[i] = branch.Type;
            rebound |= branch.IsRebound;
        }
        return (known is null || rebound) && TupleItems.Format(types) is { } inferred
            ? SaveResult(node, inferred)
            : (known, false);
    }

    private (string? Type, bool IsRebound) ReadUsing(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        var resource = Visit(node.FlowChildren[0], scope, writeScope: writeScope).Type;
        string? body = null;
        for (var i = 1; i < node.FlowChildren.Count; i++)
        {
            if (ReadAuthoredType(resource, node.LocalDeclarations[i - 1]) is { } authored)
            {
                _variableTypes[node.LocalDeclarations[i - 1]] = authored;
            }
            var type = Visit(
                node.FlowChildren[i],
                scope,
                writeScope: BindSlot(
                    writeScope ?? scope,
                    node.LocalNames[i - 1],
                    resource,
                    node.LocalDeclarations[i - 1])).Type;
            body = i == 1 ? type : body;
        }
        return ReadCorrection(node, 1) ?? PassOn(node, body);
    }

    private (string? Type, bool IsRebound) ReadPattern(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        string? branch = null;
        foreach (var child in node.FlowChildren)
        {
            branch = Visit(child, scope, writeScope: writeScope).Type;
            if (child.FlowKind == Let)
            {
                writeScope = BindSlot(writeScope ?? scope, child, ReadPatternType(child, scope));
            }
        }
        return ReadCorrection(node, node.FlowChildren.Count - 1) ?? PassOn(node, branch);
    }

    private (string? Type, bool IsRebound) ReadRecovery(PlanOperationInfo node, TypeSite context)
    {
        var (scope, _, _, writeScope) = context;
        var known = node.ValueType;
        var sourceNode = node.FlowChildren[0];
        var source = Visit(sourceNode, scope, recoverySource: true, writeScope: writeScope);
        if (_types?.Find(type => type.Address == sourceNode.Address).Rejection is { } rejection)
        {
            // A rejected source cannot reach the recovery callback.
            _types.Add(new(node.Address, null, rejection));
            return default;
        }
        var handlerWrites = BindSlot(writeScope ?? scope, node, FailureType);
        if (node.Form == PlanForm.OrElse && source.Type is { } expected)
        {
            VisitRecoveryArm(node.FlowChildren[1], expected, scope, handlerWrites);
        }
        else
        {
            Visit(node.FlowChildren[1], scope, writeScope: handlerWrites);
        }
        // Recovery preserves the source value. Its authored TResult can still be unbound.
        return source.Type is not null ? SaveResult(node, source.Type) : (known, false);
    }

    // A condition variable is in scope for the whole composition, so a copy anywhere outside the choice can
    // carry it, but a copy has its own parameter for it: a write there would be lost. So would a write in a
    // lambda of the condition, which can run after the copies are made. The branches have their own checks.
    private void CheckConditionVariables(PlanOperationInfo node)
    {
        if (_copiedWrite is not null)
        {
            return;
        }

        if (node.FlowKind == Choice && node.Site is { } site)
        {
            switch (FindSite(site))
            {
                case ConditionalExpressionSyntax conditional
                    when ReadConditionVariables(node.FlowChildren) is { } variables:
                    _copiedWrite = FindWrite(
                        method,
                        variables,
                        includes: name =>
                            !conditional.Span.Contains(name.Span)
                            || conditional.Condition.Span.Contains(name.Span)
                                && RunsLater(name, conditional.Condition));
                    break;
                case SwitchExpressionSyntax match:
                    for (var i = 0; i < node.FlowChildren.Count; i++)
                    {
                        var arm = match.Arms[i];
                        if (arm.WhenClause is { } guard
                            && ReadConditionVariables([node.FlowChildren[i]]) is { } captured)
                        {
                            var reads = ReadOuterVariables(arm.Expression);
                            _copiedWrite ??= FindWrite(
                                guard,
                                [
                                    .. captured.Where(variable =>
                                        reads.Any(read => read.Declaration == variable.Declaration)
                                    )
                                ],
                                includes: name => RunsLater(name, guard));
                        }
                    }
                    break;
            }
        }

        foreach (var child in node.FlowChildren)
        {
            CheckConditionVariables(child);
        }

        static bool RunsLater(SyntaxNode name, SyntaxNode condition)
        {
            for (var part = name; part != condition; part = part.Parent!)
            {
                // A query runs its clauses when it is enumerated. Only its first source is evaluated at once.
                if (part is AnonymousFunctionExpressionSyntax or QueryBodySyntax)
                {
                    return true;
                }
            }
            return false;
        }
    }

    private List<Slot>? ReadConditionVariables(IEnumerable<PlanOperationInfo> branches)
    {
        List<Slot>? variables = null;
        foreach (var branch in branches)
        {
            if (branch is not { FlowKind: Sequence, Form: PlanForm.Pattern })
            {
                continue;
            }

            foreach (var binding in branch.FlowChildren.Take(branch.FlowChildren.Count - 1))
            {
                if (binding.LocalNames.Count == 1
                    && variables?.Any(variable => variable.Declaration == binding.LocalDeclarations[0]) != true)
                {
                    var declaration = binding.LocalDeclarations[0];
                    _variableTypes.TryGetValue(declaration, out var type);
                    (variables ??= []).Add(new(binding.LocalNames[0], type, declaration));
                }
            }
        }
        return variables;
    }

    private void VisitRecoveryArm(
        PlanOperationInfo node,
        string expected,
        IReadOnlyList<Slot> scope,
        IReadOnlyList<Slot> writeScope)
    {
        if (node.FlowKind == Choice)
        {
            CheckCopiedExpressions(node, writeScope);
            CheckCondition(node);
            ReadCondition(node, writeScope);
            foreach (var child in node.FlowChildren)
            {
                VisitRecoveryArm(child, expected, scope, writeScope);
            }
            return;
        }
        if (node.Form == PlanForm.Pattern)
        {
            for (var i = 0; i < node.FlowChildren.Count - 1; i++)
            {
                var binding = node.FlowChildren[i];
                Visit(binding, scope, writeScope: writeScope);
                writeScope = BindSlot(writeScope, binding, ReadPatternType(binding, scope));
            }
            VisitRecoveryArm(node.FlowChildren[node.FlowChildren.Count - 1], expected, scope, writeScope);
            return;
        }

        var result = Visit(node, scope, writeScope: writeScope);
        if (result.Type is not { } actual
            || actual == expected
            || node.FlowKind is Fail or FailureRead
            || node.Site is not { } expression
            || FindSite(expression) is not ExpressionSyntax site)
        {
            return;
        }

        var sourceType = BindType(expected);
        var armType = BindType(actual);
        if (sourceType is null
            || FlowTypeInspector.Read(model.Compilation, sourceType) is not { HasIncompleteIdentity: false } source
            || FlowTypeInspector.Read(model.Compilation, armType) is not { HasIncompleteIdentity: false } arm
            || source.IsSameType(arm))
        {
            return;
        }

        var rejection = new ComputedPlanTypeInfo(node.Address, null, Errors.ErrorFromOrElse.Id)
        {
            RejectionSite = (
                Relative(site.Span),
                sourceType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
        };
        var index = _types?.FindIndex(entry => entry.Address == node.Address) ?? -1;
        if (index < 0)
        {
            (_types ??= []).Add(rejection);
        }
        else if (_types![index].Rejection is null)
        {
            _types[index] = rejection;
        }

        ITypeSymbol? BindType(string type)
            => model
                .GetSpeculativeTypeInfo(
                    site.SpanStart,
                    SyntaxFactory.ParseTypeName(type),
                    SpeculativeBindingOption.BindAsTypeOrNamespace)
                .Type;
    }

    private (string? Type, bool IsRebound) ReadForEach(
        PlanOperationInfo node,
        string? known,
        IReadOnlyList<Slot> scope,
        IReadOnlyList<Slot>? writeScope)
    {
        if (node.Site is not { } site || FindSite(site) is not InvocationExpressionSyntax call)
        {
            return (known, false);
        }

        var source = SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 0, "source");
        _copiedWrite ??= FindWrite(source, writeScope ?? scope);
        if (ForEachTypes.FindLimit(call) is { } limit)
        {
            _copiedWrite ??= FindWrite(limit, writeScope ?? scope);
        }

        var item = node.OperationType;
        if (item is null)
        {
            var inferred = ForEachSourceBinding.ReadItem(
                model,
                method,
                source,
                name => FindVariableType(name, scope),
                cancellationToken);
            if (inferred is null)
            {
                RejectItem(node, call, source, scope);
                return (known, false);
            }

            item = _names.Format(inferred);
            (_types ??= []).Add(new(node.Address + ForEachTypes.ItemSuffix, item, null));
        }
        else if (InfersItem(call)
            && FindChangedType(source, ForEachTypes.Enumerable(item), preserveNullability: true, out _)
                is { } sourceType)
        {
            var changed = ReadLinkedType(sourceType, source.SpanStart)!;
            var linked = ForEachTypes.ElementType(model.Compilation, changed);
            if (linked is null
                || _names.FindUnavailable(linked) is not null
                || !IsWritableSlotType(linked))
            {
                AddTypeRejection(
                    node,
                    source,
                    GuessedTypeRejection,
                    changed.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
                return (known, false);
            }

            if (_names.Format(linked) != item)
            {
                item = _names.Format(linked);
                (_types ??= []).Add(new(node.Address + ForEachTypes.ItemSuffix, item, null));
                (_corrected ??= [with(StringComparer.Ordinal)]).Add(node.Address + ForEachTypes.ItemSuffix);
            }
        }

        if (this is WithLinkedInputs capture
            && SymbolExtensions.Unwrap(SymbolExtensions.ArgumentFor(call.ArgumentList.Arguments, 1, "body"))
                is LambdaExpressionSyntax lambda)
        {
            CaptureInputs(capture, lambda.Body, item, items: null);
        }

        var inner = BindSlot(scope, node, item);
        var body = node.FlowChildren[0];
        var output = Visit(body, inner, writeScope: writeScope is null ? null : BindSlot(writeScope, node, item));
        if (RejectDynamicBody(node, call))
        {
            return (known, false);
        }
        if (known is not null
            && (!output.IsRebound || node.Form is PlanForm.ForEachUnit or PlanForm.ForEachArray))
        {
            return (known, false);
        }

        var bodyType = output.Type;
        if (bodyType is null
            && body.FlowKind == Ok
            && body.Site is { } ok
            && FindSite(ok) is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } invocation
            && ForEachSourceBinding.Bind(
                model,
                invocation.ArgumentList.Arguments[0].Expression,
                name => FindVariableType(name, inner),
                cancellationToken)
                is { } value
            && IsWritableSlotType(value))
        {
            bodyType = _names.Format(value);
        }

        var type =
            node.Form == PlanForm.ForEachUnit
                ? ForEachTypes.Unit
                : ForEachTypes.Result(bodyType, node.Form == PlanForm.ForEachArray);
        return type is not null && type != known ? SaveResult(node, type) : (known, false);

        static bool InfersItem(InvocationExpressionSyntax call)
            => FindGenericName(call.Expression) is null && FindItem(call) is { Type: null };
    }

    private static ParameterSyntax? FindItem(InvocationExpressionSyntax loop)
        => SymbolExtensions
            .ArgumentFor(loop.ArgumentList.Arguments, 1, "body")
            .DescendantNodesAndSelf()
            .OfType<ParameterSyntax>()
            .FirstOrDefault();

    private (string? Type, bool IsRebound) ReadOk(
        PlanOperationInfo node,
        InvocationExpressionSyntax invocation,
        string? known,
        IReadOnlyList<Slot> scope,
        bool needsType)
    {
        if (invocation.ArgumentList.Arguments is not { Count: 1 } arguments)
        {
            return (known, false);
        }

        var site = arguments[0].Expression;
        if (FindGenericName(invocation.Expression) is null
            && FindChangedType(site, known, preserveNullability: true, out _) is { } changed)
        {
            return SaveCorrection(node, changed);
        }

        var result = model.GetTypeInfo(invocation, cancellationToken).Type as INamedTypeSymbol;
        if (result is { TypeArguments.Length: 1 }
            && !GuessedLoopTypes.Contains(
                model,
                KnownTypeSymbols.GetOrCreate(model.Compilation),
                site,
                result.TypeArguments[0],
                cancellationToken))
        {
            var value = result.TypeArguments[0].WithNullableAnnotation(result.TypeArgumentNullableAnnotations[0]);
            if (_names.FindUnavailable(value) is { } unavailable)
            {
                RejectType(node, site, unavailable);
                return default;
            }
            if (!IsWritableSlotType(value))
            {
                if (needsType
                    && known is not null
                    && value
                        is IArrayTypeSymbol
                            or INamedTypeSymbol { IsTupleType: false, TypeKind: not TypeKind.Error })
                {
                    if (InferOk(node, site, known, scope) is { } linked)
                    {
                        return linked;
                    }

                    // The flow model already recorded the compound shape, including its unbound element.
                    AddTypeRejection(
                        node,
                        invocation,
                        "unresolved Ok argument",
                        $"{invocation.Expression}<T>{invocation.ArgumentList}");
                    return default;
                }
            }
            else if (_names.WriteAlias(value, out _) is { } named)
            {
                return SaveResult(node, named);
            }
            else if (value is INamedTypeSymbol { IsTupleType: true })
            {
                return known == value.TypeName() ? (known, false) : SaveResult(node, value.TypeName());
            }
            else if (known is null && needsType && ReadOuterVariables(site).Count == 0)
            {
                // The flow model takes a bare name for a variable. This one is a member, so C# has its type.
                return SaveResult(node, value.TypeName());
            }
        }
        if (known?.IndexOf("<anonymous type:", StringComparison.Ordinal) >= 0)
        {
            // Roslyn can preserve the anonymous shape even when a field uses an unbound lambda parameter.
            AddTypeRejection(node, site, TypeNameDiagnostic.Anonymous, "");
            return default;
        }

        var infers =
            SymbolExtensions.Unwrap(site) is TupleExpressionSyntax
            // The planned type of a value does not say that a condition around Ok proves that it is not null.
            // The planned type of a `var` variable does not say that it can be null.
            || needsType
                && (known?.IndexOf('?') >= 0 || known is not null && ReadsNullableValue(site))
                && FindGenericName(invocation.Expression) is null
            || known is null
                && (
                    needsType
                    || SymbolExtensions.Unwrap(site) is IdentifierNameSyntax
                    || scope.Any(static slot => slot.IsTupleItem)
                    || site.DescendantNodesAndSelf()
                        .Any(static item => item is AnonymousObjectCreationExpressionSyntax));
        return (infers ? InferOk(node, site, known, scope) : null) ?? (known, false);
    }

    // The type that C# infers for Ok from the argument, with the types of the plan. Null when the plan learns nothing.
    private (string? Type, bool IsRebound)? InferOk(
        PlanOperationInfo node,
        ExpressionSyntax value,
        string? known,
        IReadOnlyList<Slot> scope)
    {
        // The scope lacks a resource and the variables of a condition. The plan has the types of those too.
        var slots = ReadSlots(value) is { Count: > 0 } reads ? reads : scope;
        var inferred = Infer(value, slots, out var rejection, out _, requireWritableTuple: true);
        if (rejection is
            {
                Reason: TypeNameDiagnostic.FileLocal or TypeNameDiagnostic.Anonymous or TypeNameDiagnostic.Dynamic
            } issue)
        {
            AddTypeRejection(node, value, issue.Reason, issue.Type ?? "");
            return (null, false);
        }
        if (inferred?.IndexOf('?') >= 0)
        {
            inferred = InferInBranch(value, requireWritableTuple: true) ?? inferred;
        }
        if (inferred is null || inferred == known)
        {
            return null;
        }

        if (ReadLinkedType(inferred, value.SpanStart) is { } type
            && (type.IsRefLikeType || type.SpecialType == SpecialType.System_Void))
        {
            // C# has a type for the argument, but not as the type argument of Ok.
            AddTypeRejection(
                node,
                value,
                OkValueRejection,
                type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            return (null, false);
        }

        // An operation that passes the value on can hold the same incomplete type, so it takes the correction.
        return known is null ? SaveResult(node, inferred) : SaveCorrection(node, inferred);
    }

    private void CheckCopiedExpressions(PlanOperationInfo node, IReadOnlyList<Slot> scope)
    {
        if (_copiedWrite is not null || scope.Count == 0 || node.Site is not { } site)
        {
            return;
        }

        switch (node.FlowKind)
        {
            case Call or Wrapper or Variable or Ok or Fail or ResultCall:
                var syntax = FindSite(site);
                if (syntax is InvocationExpressionSyntax invocation
                    && node.FlowKind is Call or Wrapper)
                {
                    // The linked child is visited separately, with its own plan scopes.
                    var childSite =
                        node.FlowKind == Wrapper && node.FlowChildren.Count == 1 ? node.FlowChildren[0].Site : null;
                    foreach (var argument in invocation.ArgumentList.Arguments)
                    {
                        if (childSite is not { } child
                            || !argument.Expression.Span.Contains(
                                new TextSpan(method.SpanStart + child.Start, child.Length)))
                        {
                            Check(argument);
                        }
                    }
                }
                else if (syntax is ExpressionSyntax expression)
                {
                    Check(expression);
                }
                break;
            case Choice:
                switch (FindSite(site))
                {
                    case ConditionalExpressionSyntax conditional:
                        Check(conditional.Condition);
                        break;
                    case SwitchExpressionSyntax match:
                        Check(match.GoverningExpression);
                        foreach (var arm in match.Arms)
                        {
                            if (arm.WhenClause is { } guard)
                            {
                                Check(guard.Condition);
                            }
                        }
                        break;
                }
                break;
            case Provide or When when FindSite(site) is InvocationExpressionSyntax call:
                var arguments = call.ArgumentList.Arguments;
                if (node.FlowKind == Provide && arguments.Count is 2 or 3)
                {
                    Check(SymbolExtensions.ArgumentFor(arguments, 1, "resource"));
                }
                else if (node.FlowKind == When && arguments.Count == 2)
                {
                    Check(SymbolExtensions.ArgumentFor(arguments, 0, "condition"));
                }
                break;
        }

        void Check(SyntaxNode syntax) => _copiedWrite ??= FindWrite(syntax, scope);
    }

    private (string? Type, bool IsRebound) ReadWrapper(
        PlanOperationInfo wrapper,
        PlanOperationInfo child,
        IReadOnlyList<Slot> scope,
        IReadOnlyList<Slot>? writeScope)
    {
        var (known, rebound) = Visit(child, scope, writeScope: writeScope);
        if (known is not null
            && child.Site is { } childSite
            && FindSite(childSite) is { } argument
            && FindChildParameter(wrapper, out _) is { HasReferenceTypeConstraint: true }
            && ReadLinkedType(known, argument.SpanStart)
                is { IsReferenceType: false, TypeKind: not TypeKind.Error } valueType)
        {
            // C# reports the constraint at the call, and again in the code that Foam would generate for it.
            AddTypeRejection(
                wrapper,
                argument,
                ChildValueRejection,
                valueType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
            return (null, false);
        }

        if (known is not null && InferSharedType(wrapper, child, known) is { } shared)
        {
            if (shared.ChildType != known)
            {
                // The step that the wrapper receives can return null too.
                SaveChildType(child, shared.ChildType);
            }
            if (shared.ChildType != shared.Type)
            {
                // The child converts and keeps its names. C# would warn in its copy about a name that the type drops.
                (_types ??= []).Add(new(wrapper.Address + ChildSuffix, shared.Type, null));
            }
            return ReturnsChildType(wrapper, out _, out var canReturnNull)
                ? SaveResult(wrapper, AddNull(shared.Type, canReturnNull))
                : (wrapper.ValueType, false);
        }

        if (known is not null && (wrapper.ValueType is null || IsCorrected(child)))
        {
            // Some child types, such as a Map over a generated factory, become known only here.
            // A written type argument can only differ from the child's type in nullability.
            var written = ReturnsChildType(wrapper, out var position, out var addsNull)
                ? ReadWrittenTypeArgument(wrapper, position)
                : null;
            if (written is not null || wrapper.ValueType is null)
            {
                return SaveResult(wrapper, AddNull(written ?? known, addsNull));
            }
        }
        if (known is not null
            && known != wrapper.ValueType
            && (
                rebound
                || child.FlowKind != Ok && wrapper.Call?.HasUnresolvedFactoryType == true
                || known.EndsWith("?", StringComparison.Ordinal) && child is { FlowKind: Bind, Form: PlanForm.Map }
                || child is { FlowKind: Call, Call.Step.Arity: > 0 } && ReadWrapperTypeArguments(child) is not null)
            && ReturnsChildType(wrapper, out _, out var isNullable)
            && ReadWrapperTypeArguments(wrapper) is null)
        {
            return SaveResult(wrapper, AddNull(known, isNullable));
        }
        if (scope.Count == 0
            || child.FlowKind != Ok
            || _types?.Exists(item => item.Address == child.Address) == true
            || child.Site is not { } site
            || FindSite(site) is not InvocationExpressionSyntax { ArgumentList.Arguments.Count: 1 } ok)
        {
            return (wrapper.ValueType, false);
        }

        if ((ok.Expression is MemberAccessExpressionSyntax member ? member.Name : ok.Expression)
            is GenericNameSyntax generic)
        {
            // Carry the child's annotation only if the wrapper does not specify a different one.
            if (known is not null
                && generic.TypeArgumentList.Arguments is { Count: 1 } arguments
                && arguments[0] is NullableTypeSyntax nullable
                && HasNullableAnnotations(nullable.SpanStart)
                && ReturnsChildType(wrapper, out var ordinal, out _)
                && MatchesWrapperTypeArgument(wrapper, ordinal, nullable))
            {
                return SaveResult(wrapper, ReadExplicitOkType(known, IsExplicitNullableOk(ok)));
            }

            return (wrapper.ValueType, false);
        }

        var value = ok.ArgumentList.Arguments[0].Expression;
        // The linked slot is authoritative for a direct reference. Rebinding a
        // member access can pick a different tuple element while its receiver is open.
        var inferred = SymbolExtensions.Unwrap(value) is IdentifierNameSyntax read
            ? FindVariableType(read, scope)
            // 'value!' can have another type than the variable, because it is never null.
            : ValueExpressionInspector.UnwrapRead(value) is IdentifierNameSyntax ? InferArgument(value) : null;
        if (known is not null
            && model.GetTypeInfo(value, cancellationToken).Type is { } authored
            && !ContainsErrorType(authored, value.SpanStart))
        {
            // The flow type of a generic value can be T? even when C# has bound
            // Ok<T>. Use the bound annotation when it agrees with the linked slot.
            if (authored is not ITypeParameterSymbol
                || inferred is null
                || inferred == known
                || model.GetSymbolInfo(ok, cancellationToken).Symbol
                    is not IMethodSymbol { TypeArguments.Length: 1 } outcome
                || outcome
                    .TypeArguments[0]
                    .WithNullableAnnotation(outcome.TypeArgumentNullableAnnotations[0])
                    .TypeName() != inferred)
            {
                return (wrapper.ValueType, false);
            }
        }
        if (inferred is not null)
        {
            (_types ??= []).Add(new(child.Address, inferred, null));
        }
        else if (known is not null || SymbolExtensions.Unwrap(value) is not IdentifierNameSyntax)
        {
            // The operations around the wrapper have no type either, so the rejection names its own site.
            AddTypeRejection(
                child,
                wrapper.Site is { } call && FindSite(call) is { } wrapping ? wrapping : ok,
                "unresolved Ok argument",
                $"Flow.Ok<T>({value})");
        }

        if (inferred is not null && ReturnsChildType(wrapper, out _, out var canBeNull))
        {
            return SaveResult(wrapper, AddNull(inferred, canBeNull));
        }

        return (wrapper.ValueType, false);
    }

    // The type argument of the wrapper when another argument gives the same type parameter a value that may be null, or
    // a tuple with other element names, as in Lead<T>(T Value, IStep<T> Next). C# infers one type from both. The child
    // has the same type with its own names. Null when the child alone decides.
    private (string Type, string ChildType)? InferSharedType(
        PlanOperationInfo wrapper,
        PlanOperationInfo child,
        string known)
    {
        var canAddNull = ConvertsWithoutNullCheck(child);
        var hasTuple = known.IndexOf('(') >= 0;
        if (!canAddNull && !hasTuple
            || wrapper.ChildInputIndex < 0
            || ReadWrapperTypeArguments(wrapper) is not null
            || wrapper.Site is not { } site
            || FindSite(site) is not InvocationExpressionSyntax call
            || child.Site is not { } childSite
            || FindSite(childSite) is not { } childArgument
            || FindChildParameter(wrapper, out var step) is not { } parameter
            || !SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, step)
            || FindConstructor(wrapper.Call!) is not { } constructor)
        {
            return null;
        }

        var inputs = constructor.Parameters.Where((_, i) => i != wrapper.ChildInputIndex).ToArray();
        var arguments = call.ArgumentList.Arguments.Where(item => !item.Span.Contains(childArgument.Span)).ToArray();
        var signature = new List<string>();
        var values = new List<string>();
        var types = new List<string>();
        var variables = new List<string>();
        for (var i = 0; i < arguments.Length; i++)
        {
            var argument = SymbolExtensions.Unwrap(arguments[i].Expression);
            var input = arguments[i].NameColon is { Name.Identifier.ValueText: var name }
                ? inputs.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                : inputs.ElementAtOrDefault(i);
            if (input is null
                || !SymbolExtensions.HasOpenType(input.Type, TypeParameterKind.Type)
                || argument.IsKind(SyntaxKind.DefaultLiteralExpression))
            {
                continue;
            }
            if (InferArgument(argument) is not { } type)
            {
                return null;
            }
            var value = $"__foamValue{i}";
            signature.Add($"{_names.Format(input.Type)} {value}");
            types.Add(type);
            // C# drops the names of a tuple literal when an element converts, but not those of a variable.
            if (argument is TupleExpressionSyntax && ReadSlots(argument) is { } slots)
            {
                values.Add(argument.ToString());
                variables.AddRange(slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}"));
            }
            else
            {
                values.Add(value);
                variables.Add($"{type} {value}");
            }
        }
        var addsNull = canAddNull && types.Any(static type => type.IndexOf('?') >= 0);
        if (!addsNull && (!hasTuple || types.Count == 0))
        {
            return null;
        }

        var typeParameters = step!.TypeParameters.Select(static type => CSharpIdentifier.Escape(type.Name));
        signature.Add($"global::Foam.IStep<{CSharpIdentifier.Escape(parameter.Name)}> __foamChild");
        values.Add("__foamChild");
        variables.Add($"global::Foam.IStep<{known}> __foamChild");
        var inferred = BindProbe(
            $"<{string.Join(", ", typeParameters)}>({string.Join(", ", signature)})",
            string.Join(", ", values),
            variables.Distinct());
        if (inferred is null)
        {
            return null;
        }

        var result = inferred
            .TypeArguments[parameter.Ordinal]
            .WithNullableAnnotation(inferred.TypeArgumentNullableAnnotations[parameter.Ordinal]);
        if (ReadLinkedType(known, call.SpanStart) is not { } childType
            || !model.Compilation.ClassifyConversion(result, childType).IsIdentity)
        {
            return null;
        }

        var dropsNames = !SymbolEqualityComparer.Default.Equals(result, childType);
        if (!dropsNames && !addsNull
            || ReadName(result) is not { } shared
            || shared == known)
        {
            return null;
        }

        var named = !dropsNames ? shared : addsNull ? ReadName(WithTupleNames(result, childType)) : known;
        return named is null ? null : (shared, named);

        string? ReadName(ITypeSymbol type)
            => ComposedReceiverType.ReadTypeName(model, call.SpanStart, type)?.ToString();
    }

    // The two types differ only in nullability and in the names of tuple elements.
    private ITypeSymbol WithTupleNames(ITypeSymbol type, ITypeSymbol named)
    {
        if (type is IArrayTypeSymbol array && named is IArrayTypeSymbol namedArray)
        {
            var element = WithTupleNames(array.ElementType, namedArray.ElementType);
            return model
                .Compilation.CreateArrayTypeSymbol(element, array.Rank, element.NullableAnnotation)
                .WithNullableAnnotation(type.NullableAnnotation);
        }
        if (type is not INamedTypeSymbol { IsGenericType: true } generic
            || named is not INamedTypeSymbol { IsGenericType: true } namedGeneric)
        {
            return type;
        }

        if (generic.IsTupleType && namedGeneric.IsTupleType)
        {
            var elements = generic
                .TupleElements.Select((element, i) => WithTupleNames(element.Type, namedGeneric.TupleElements[i].Type))
                .ToImmutableArray();
            return model.Compilation.CreateTupleTypeSymbol(
                elements,
                [
                    .. namedGeneric.TupleElements.Select(static element =>
                        element.IsExplicitlyNamedTupleElement ? element.Name : null)
                ],
                elementNullableAnnotations: [.. elements.Select(static element => element.NullableAnnotation)]);
        }

        var arguments = generic
            .TypeArguments.Select((argument, i) => WithTupleNames(argument, namedGeneric.TypeArguments[i]))
            .ToImmutableArray();
        return generic
            .ConstructedFrom.Construct(arguments, [.. arguments.Select(static argument => argument.NullableAnnotation)])
            .WithNullableAnnotation(type.NullableAnnotation);
    }

    // C# compares the nullability of the type arguments when the child is a generic step or an operation on a step. It
    // warns there, and so must the copy. It does not compare them for a result or for a step without type parameters.
    private static bool ConvertsWithoutNullCheck(PlanOperationInfo child)
        => child.FlowKind switch
        {
            Ok or Fail => true,
            Call => child.Call?.Step.Arity == 0,
            Choice => child.FlowChildren.All(ConvertsWithoutNullCheck),
            _ => false
        };

    private string? InferArgument(ExpressionSyntax argument)
    {
        if (InferInBranch(argument) is { } narrowed)
        {
            return narrowed;
        }
        if (ReadSlots(argument) is not { } slots)
        {
            return null;
        }
        if (slots.Count > 0)
        {
            return Infer(argument, slots, out _, out _);
        }
        return InferExpression(StateSteps(argument) ?? argument.ToString(), []) is { } type
            ? ReadInferredType(type, argument.SpanStart, out _, requireWritableTuple: false)
            : null;
    }

    private void SaveChildType(PlanOperationInfo child, string type)
    {
        var index = _types?.FindIndex(entry => entry.Address == child.Address) ?? -1;
        if (index < 0)
        {
            SaveResult(child, type);
        }
        else
        {
            _types![index] = _types[index] with { Type = type };
        }
    }

    // The scalar type may omit the nullable annotation of an explicit Ok<T?>.
    internal static string ReadExplicitOkType(string type, bool isExplicitNullable)
        => AddNull(type, isExplicitNullable);

    private static string AddNull(string type, bool isNullable)
        => isNullable && !type.EndsWith("?", StringComparison.Ordinal) ? type + "?" : type;

    internal static bool IsExplicitNullableOk(InvocationExpressionSyntax invocation)
        => (invocation.Expression is MemberAccessExpressionSyntax member ? member.Name : invocation.Expression)
            is GenericNameSyntax { TypeArgumentList.Arguments: { Count: 1 } arguments }
        && arguments[0] is NullableTypeSyntax;

    private bool MatchesWrapperTypeArgument(PlanOperationInfo wrapper, int ordinal, TypeSyntax okArgument)
    {
        var generic = ReadWrapperTypeArguments(wrapper);
        if (generic is null)
        {
            return true;
        }

        // Source factories do not exist yet. Bind their written type arguments, not the call.
        return ordinal >= 0
            && generic.Arity == wrapper.Call!.Step.Arity
            && generic.TypeArgumentList.Arguments[ordinal] is NullableTypeSyntax argument
            && HasNullableAnnotations(argument.SpanStart)
            && model.GetTypeInfo(argument, cancellationToken).Type is { TypeKind: not TypeKind.Error } wrapperType
            && SymbolEqualityComparer.IncludeNullability.Equals(
                wrapperType,
                model.GetTypeInfo(okArgument, cancellationToken).Type);
    }

    private GenericNameSyntax? ReadWrapperTypeArguments(PlanOperationInfo wrapper)
        => (wrapper.Site is { } site ? FindSite(site) : null) switch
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

    private string? ReadWrittenTypeArgument(PlanOperationInfo wrapper, int ordinal)
    {
        if (ordinal < 0
            || ReadWrapperTypeArguments(wrapper)?.TypeArgumentList.Arguments[ordinal] is not { } argument
            || model.GetTypeInfo(argument, cancellationToken).Type is not { TypeKind: not TypeKind.Error } type)
        {
            return null;
        }

        if (argument is NullableTypeSyntax)
        {
            type = type.WithNullableAnnotation(NullableAnnotation.Annotated);
        }
        return ComposedReceiverType.ReadTypeName(model, argument.SpanStart, type)?.ToString();
    }

    // The type parameter that is the value of the wrapper's child.
    private ITypeParameterSymbol? FindChildParameter(PlanOperationInfo wrapper, out INamedTypeSymbol? step)
    {
        step = null;
        if (wrapper.Call is not { Step.Arity: > 0 } call
            || FindConstructor(call) is not { } constructor)
        {
            return null;
        }

        step = constructor.ContainingType;
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        var children = constructor.Parameters.Where(input => input.Type.IsDefinition(symbols.Step)).ToArray();
        // The order of the inputs of a referenced step can be unknown. A single step among them is the child anyway.
        var child = wrapper.ChildInputIndex >= 0
            ? constructor.Parameters.ElementAtOrDefault(wrapper.ChildInputIndex)
            : children.Length == 1 ? children[0] : null;
        return child is not null && children.Contains(child, SymbolEqualityComparer.Default)
            ? ((INamedTypeSymbol)child.Type).TypeArguments[0] as ITypeParameterSymbol
            : null;
    }

    private bool ReturnsChildType(PlanOperationInfo wrapper, out int ordinal, out bool addsNull)
    {
        ordinal = -1;
        addsNull = false;
        if (FindChildParameter(wrapper, out var step) is not { } parameter)
        {
            return false;
        }

        // A factory with another order of inputs can also have another order of type parameters.
        if (wrapper.ChildInputIndex >= 0 && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, step))
        {
            ordinal = parameter.Ordinal;
        }
        // The generated result interface is visible even through a reference assembly.
        var results = SymbolEqualityComparer.Default.Equals(step!.ContainingAssembly, model.Compilation.Assembly)
            ? step.GetMembers("Execute").OfType<IMethodSymbol>().Select(static method => method.ReturnType)
            : step.AllInterfaces;
        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        var value = results
            .OfType<INamedTypeSymbol>()
            .Where(result => result.TypeArguments.Length == 1 && result.IsDefinition(symbols.Step))
            .Select(static result => result.TypeArguments[0])
            .FirstOrDefault(value => SymbolEqualityComparer.Default.Equals(value, parameter));
        addsNull = value?.NullableAnnotation == NullableAnnotation.Annotated;
        return value is not null;
    }

    private (string? Type, bool IsRebound) SaveResult(PlanOperationInfo node, string? type)
    {
        (_types ??= []).Add(new(node.Address, type, null));
        if (type != node.ValueType && node.FlowChildren.Any(IsCorrected))
        {
            _corrected!.Add(node.Address);
        }
        return (type, true);
    }

    private string? Query(
        PlanOperationInfo node,
        IReadOnlyList<Slot> scope,
        bool needsType,
        bool recoverySource,
        IReadOnlyList<Slot>? writeScope)
    {
        for (var i = 0; i < node.FlowChildren.Count; i++)
        {
            var clause = node.FlowChildren[i];
            switch (clause.FlowKind)
            {
                case From when clause.FlowChildren.Count == 1 && clause.RangeVariable is null:
                    // A select that holds a step gives the query the result of that step.
                    return SaveResult(node, Visit(clause.FlowChildren[0], scope, writeScope: writeScope).Type).Type;
                case From when clause.FlowChildren.Count == 1:
                    var input = Visit(clause.FlowChildren[0], scope, writeScope: writeScope).Type;
                    if (this is WithLinkedInputs range
                        && input is not null
                        && clause.Site is { } fromSite
                        && FindSite(fromSite) is FromClauseSyntax { Type: null } from)
                    {
                        range.Capture(from.Identifier, input);
                    }
                    scope = BindSlot(scope, clause, input);
                    if (writeScope is not null)
                    {
                        writeScope = BindSlot(writeScope, clause, input);
                    }
                    break;
                case Let when clause.Site is { } site:
                    var let = FindSite(site) as LetClauseSyntax;
                    var type = ReadProjection(
                        clause,
                        let?.Expression,
                        scope,
                        preserveNullability: false,
                        writeScope: writeScope);
                    if (this is WithLinkedInputs binding && let is not null)
                    {
                        binding.Capture(let.Identifier, type);
                    }
                    scope = BindSlot(scope, clause, type);
                    if (writeScope is not null)
                    {
                        writeScope = BindSlot(writeScope, clause, type);
                    }
                    break;
                case Where when clause.FlowChildren.Count == 1:
                    Visit(clause.FlowChildren[0], scope, writeScope: writeScope);
                    break;
                case Select when clause.Site is { } projection:
                    var selection = (FindSite(projection) as SelectClauseSyntax)?.Expression;
                    // The query's compiler-inferred type can still contain an unbound range variable.
                    // Reuse the type already recovered for the final let that lowering folds into select.
                    if (needsType
                        && i > 0
                        && node.FlowChildren[i - 1].FlowKind == Let
                        && selection is IdentifierNameSyntax read
                        && node.FlowChildren[i - 1].LocalNames is { Count: 1 } names
                        && read.Identifier.ValueText == names[0]
                        && scope.LastOrDefault(slot => slot.Name == names[0])?.Type is { } letType)
                    {
                        return SaveResult(node, letType).Type;
                    }
                    if (recoverySource && RejectBrokenSelect(node))
                    {
                        return null;
                    }
                    return ReadProjection(
                        node,
                        selection,
                        scope,
                        needsType: needsType,
                        preserveNullability: false,
                        writeScope: writeScope);
            }
        }

        return node.ValueType;
    }

    private bool RejectBrokenSelect(PlanOperationInfo node)
    {
        if (node.Site is { } querySite
            && FindSite(querySite)
                is QueryExpressionSyntax
            {
                Body: { Continuation: null, SelectOrGroup: SelectClauseSyntax select } body
            })
        {
            // Lowering folds a final let/select pair into one projection.
            var projection =
                body.Clauses.LastOrDefault() is LetClauseSyntax let
                && select.Expression is IdentifierNameSyntax name
                && name.Identifier.ValueText == let.Identifier.ValueText
                    ? let.Expression
                    : select.Expression;
            var rejection = model.GetTypeInfo(projection, cancellationToken).Type switch
            {
                { } type when ValueExpressionInspector.IsUnbound(type) => null,
                { } type when ContainsAnonymousType(type) => TypeNameDiagnostic.Anonymous,
                { } type when ContainsErrorType(type, projection.SpanStart) => "unnameable computed value",
                _ => null
            };
            if (rejection is not null)
            {
                (_types ??= []).Add(new(node.Address, null, rejection));
                return true;
            }
        }

        return false;
    }

    private string? ReadProjection(
        PlanOperationInfo node,
        SyntaxNode? expression,
        IReadOnlyList<Slot> scope,
        bool needsType = true,
        string? projectionType = null,
        bool preserveNullability = true,
        IReadOnlyList<Slot>? writeScope = null,
        bool discardsValue = false)
    {
        var known = node.ValueType ?? projectionType;
        if (expression is null)
        {
            return known;
        }

        // A direct read of an unannotated slot needs neither a projection check
        // nor a conversion at the query boundary.
        if (!preserveNullability
            && known?.EndsWith("?", StringComparison.Ordinal) == false
            && expression is ExpressionSyntax valueRead
            && SymbolExtensions.Unwrap(valueRead) is IdentifierNameSyntax read
            && FindVariableType(read, scope) == known)
        {
            return known;
        }

        if (FindWrite(expression, writeScope ?? scope, isMap: preserveNullability) is { } write)
        {
            (_types ??= []).Add(new(node.Address, null, "projection writes slot") { RejectionSite = write });
            return null;
        }

        if (FindHiddenSlot(expression, scope) is { } hidden)
        {
            (_types ??= []).Add(new(node.Address, null, "projection hides slot") { RejectionSite = hidden });
            return null;
        }

        if (expression is BlockSyntax block && ReadBlockRejection(node, block) is { } reason)
        {
            (_types ??= []).Add(new(node.Address, null, reason));
            return null;
        }

        var target = ReadExplicitMapResult(node, expression);
        if (target is not null
            && model.GetTypeInfo(target, cancellationToken).Type is { TypeKind: not TypeKind.Error } explicitType)
        {
            if (_names.FindUnavailable(explicitType) is { } unavailableTarget)
            {
                RejectType(node, expression, unavailableTarget);
                return null;
            }

            if (target is NullableTypeSyntax)
            {
                explicitType = explicitType.WithNullableAnnotation(NullableAnnotation.Annotated);
            }

            if (ComposedReceiverType.ReadTypeName(model, target.SpanStart, explicitType) is { } explicitName)
            {
                var resultName = explicitName.ToString();
                if (resultName != node.ValueType)
                {
                    (_types ??= []).Add(new(node.Address, resultName, null));
                }

                return resultName;
            }
        }

        var typeInfo = expression is ExpressionSyntax value ? model.GetTypeInfo(value, cancellationToken) : default;
        var authored = typeInfo.Type;
        var queryWarnings =
            !preserveNullability
            && (model.GetNullableContext(expression.SpanStart) & NullableContext.WarningsEnabled) != 0;
        if (target is null
            && expression is ExpressionSyntax guessed
            && FindChangedType(guessed, known, preserveNullability, out var mayBeNull) is { } changed)
        {
            if (changed == "dynamic")
            {
                AddTypeRejection(node, expression, TypeNameDiagnostic.Dynamic, "");
                return null;
            }

            SaveCorrection(node, changed);
            if (queryWarnings && mayBeNull)
            {
                _types![_types.Count - 1] = _types[_types.Count - 1] with { ForgivesNull = true };
            }
            return changed;
        }

        if (needsType && target is null && InferNarrowerType(expression, known) is { } narrowed)
        {
            SaveCorrection(node, narrowed);
            return narrowed;
        }

        var queryType = queryWarnings ? ReadQueryType(expression, authored, known) : null;
        var forgivesNull = queryType is not null && CanContainNullability(queryType);
        if (queryType is not null && CanBeNull(queryType))
        {
            known = known?.TrimEnd('?');
        }
        if (preserveNullability
            && !needsType
            && (
                expression is BlockSyntax
                    && target is null
                    && HasNullableAnnotations(expression.SpanStart)
                    && (model.GetNullableContext(expression.SpanStart) & NullableContext.WarningsEnabled) != 0
                || expression is ExpressionSyntax valueExpression
                    && (
                        ReadNullableMapReturn(valueExpression, typeInfo)
                        || HasNullableAnnotations(expression.SpanStart)
                            && SymbolExtensions.Unwrap(valueExpression)
                                is MemberAccessExpressionSyntax
                                    or ElementAccessExpressionSyntax))
            && HasNarrowerReturn())
        {
            (_types ??= []).Add(new(node.Address, known, null) { ForgivesNull = true });
            return known;
        }
        if (!preserveNullability && !needsType)
        {
            if (forgivesNull)
            {
                (_types ??= []).Add(new(node.Address, known, null) { ForgivesNull = true });
            }
            return known;
        }

        // An authored target type controls the conversion, not the projection body's natural type.
        var hasErrors =
            target is null
            && authored is { TypeKind: not TypeKind.Error }
            && ContainsErrorType(authored, expression.SpanStart);
        if (target is null && authored is { TypeKind: not TypeKind.Error } && !hasErrors)
        {
            var aliased = _names.WriteAlias(authored, out var unavailable);
            // A different nullability annotation is not a conversion to a nameable type.
            if (unavailable is not null
                && (
                    !unavailable.IsAnonymousType
                    || known is null
                    || WithoutNullability(known) == WithoutNullability(authored.TypeName())))
            {
                RejectType(node, expression, unavailable, discardsValue);
                return null;
            }
            if (needsType && aliased is not null)
            {
                return SaveResult(node, aliased).Type;
            }
        }

        var invalidKnown = hasErrors && (known is not null || !ValueExpressionInspector.IsUnbound(authored));
        if (known is not null && !invalidKnown)
        {
            if (needsType
                && preserveNullability
                && target is null
                && authored is not null
                && CanContainNullability(authored)
                && HasNullableAnnotations(expression.SpanStart)
                && (ReadAnnotatedType(node, typeInfo, known, expression) ?? Infer(expression, scope, out _, out _))
                    is { } annotated
                && annotated != known)
            {
                (_types ??= []).Add(new(node.Address, annotated, null));
                return annotated;
            }

            if (forgivesNull)
            {
                (_types ??= []).Add(new(node.Address, known, null) { ForgivesNull = true });
            }
            return known;
        }

        var result = Infer(expression, scope, out var rejection, out var mayContainNull, preserveNullability);
        if (rejection is { Reason: TypeNameDiagnostic.Dynamic or TypeNameDiagnostic.Anonymous } unnameable)
        {
            AddTypeRejection(node, expression, unnameable.Reason, "", discardsValue);
            return null;
        }
        if (rejection is { Type: { } rejected })
        {
            AddTypeRejection(node, expression, rejection.Value.Reason, rejected);
            return null;
        }
        if (needsType && target is null)
        {
            result = InferNarrowerType(expression, result) ?? result;
        }

        if (result is not null || rejection is not null || invalidKnown)
        {
            (_types ??= []).Add(
                new(node.Address, result, result is null ? rejection?.Reason ?? "unnameable computed value" : null)
                {
                    ForgivesNull = queryWarnings && (forgivesNull || mayContainNull)
                });
        }

        return result;
    }

    private void RejectType(
        PlanOperationInfo node,
        SyntaxNode expression,
        ITypeSymbol unavailable,
        bool discardsValue = false)
        => AddTypeRejection(
            node,
            expression,
            TypeNameDiagnostic.Reason(unavailable),
            unavailable.IsAnonymousType ? "" : unavailable.TypeName(),
            discardsValue);

    private void RejectItem(
        PlanOperationInfo loop,
        InvocationExpressionSyntax call,
        ExpressionSyntax source,
        IReadOnlyList<Slot> scope)
    {
        var type =
            ForEachSourceBinding.Bind(model, source, name => FindVariableType(name, scope), cancellationToken)
            ?? model.GetTypeInfo(source, cancellationToken).Type;
        var item = ForEachTypes.ElementType(model.Compilation, type);
        if (item is not null && _names.FindUnavailable(item) is { } unavailable)
        {
            AddTypeRejection(loop, source, TypeNameDiagnostic.Reason(unavailable), unavailable.TypeName());
            return;
        }

        var isDynamic =
            item is { TypeKind: TypeKind.Dynamic }
            || FindItem(call) is { } parameter
                && model.GetDeclaredSymbol(parameter, cancellationToken) is { Type.TypeKind: TypeKind.Dynamic };
        AddTypeRejection(
            loop,
            source,
            isDynamic ? ForEachTypes.DynamicItem : ForEachTypes.MissingItem,
            loop.FlowKind == ParallelForEach ? "ParallelForEach" : "ForEach");
    }

    private void AddTypeRejection(
        PlanOperationInfo node,
        SyntaxNode expression,
        string reason,
        string detail,
        bool discardsValue = false)
    {
        var rejection = new ComputedPlanTypeInfo(node.Address, null, reason);
        // A discarded Map result can be boxed by lowering without changing its authored type.
        if (!discardsValue || reason != TypeNameDiagnostic.Anonymous)
        {
            rejection = rejection with
            {
                RejectionSite = (new(expression.SpanStart - method.SpanStart, expression.Span.Length), detail)
            };
        }

        (_types ??= []).Add(rejection);
    }

    private (TextSpan Span, string Name)? FindHiddenSlot(SyntaxNode projection, IReadOnlyList<Slot> scope)
    {
        if (scope.Count == 0
            || ProjectionNames.ReadDeclarations(projection) is not { } declarations)
        {
            return null;
        }
        foreach (var slot in scope)
        {
            if (!declarations.TryGetValue(slot.Name, out var locals))
            {
                continue;
            }
            foreach (var local in locals)
            {
                if (local.ConflictsWithParameter
                    && projection
                        .DescendantNodesAndSelf()
                        .OfType<IdentifierNameSyntax>()
                        .Any(name =>
                            name.Identifier.ValueText == slot.Name
                            && ProjectionNames.IsUnqualifiedName(name)
                            && !locals.Any(declaration => declaration.Scope.Contains(name.Span))
                        ))
                {
                    return (Relative(local.Name), slot.Name);
                }
            }
        }
        return null;
    }

    private (TextSpan Span, string Name)? FindParameterWrite()
    {
        foreach (var (name, uses) in _writes.Variables)
        {
            if (model.GetSymbolInfo(name, cancellationToken).Symbol is not IParameterSymbol parameter
                || parameter.DeclaringSyntaxReferences is not { Length: 1 } declarations
                || declarations[0].SyntaxTree != method.SyntaxTree
                || !method.ParameterList.Span.Contains(declarations[0].Span))
            {
                continue;
            }
            foreach (var use in uses)
            {
                if (_writes.IsWrite(use, parameter.Type))
                {
                    return (Relative(use.Node.Span), parameter.Name);
                }
            }
        }
        return null;
    }

    private TextSpan Relative(TextSpan span) => new(span.Start - method.SpanStart, span.Length);

    private (TextSpan Span, string Name)? FindWrite(
        SyntaxNode projection,
        IReadOnlyList<Slot> scope,
        bool isMap = false,
        Func<IdentifierNameSyntax, bool>? includes = null)
    {
        if (scope.Count == 0 || isMap && scope.Count == 1)
        {
            return null;
        }

        var ownInput = isMap ? ReadMapInput(projection)?.Identifier.ValueText : null;
        var ownTuple =
            isMap
            && projection.Parent is ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters.Count: > 1 } tuple
                ? tuple.ParameterList.Parameters
                : default;
        // The plan can have learned types since the last search.
        _linkedCode.Clear();
        foreach (var (name, uses) in _writes.Variables)
        {
            var slotName = name.Identifier.ValueText;
            if (!projection.Span.Contains(name.Span)
                || slotName == ownInput
                || IsParameter(ownTuple, slotName)
                || !scope.Any(slot => slot.Name == slotName)
                || includes?.Invoke(name) == false
                // Another variable can have the name of the slot.
                || VariableReferences.Find(model, name, cancellationToken) is not { } reference
                || scope.FirstOrDefault(slot => slot.Declaration == reference.Declaration - method.SpanStart)
                    is not { } slot)
            {
                continue;
            }

            foreach (var use in uses)
            {
                // Code that never runs uses no member.
                if (use.Path.Length == 0
                    || (use.IsAssignment || reference.IsRequired)
                        && slot.Type is { } typeName
                        && ReadSlotType(slot, typeName, name) is { } type
                        && _writes.IsWrite(use, type, item => LinkUse(item, projection)))
                {
                    return (Relative(use.Node.Span), slotName);
                }
            }
        }
        return null;
    }

    // C# gives a step value no type before the factories exist, and binds a call on it to any extension method of that
    // name. Binds the code around a use again, in a lambda whose parameters have the types of the plan.
    private (SemanticModel Model, SyntaxNode Node)? LinkUse(VariableUse use, SyntaxNode projection)
    {
        var context = FindContext(use.Node, model);
        if (context is ArgumentSyntax argument)
        {
            return FindLinked(argument, LinkInput);
        }

        var surroundings = context.AncestorsAndSelf();
        if (FindExpression(context) is { } expression)
        {
            surroundings = surroundings.Prepend(expression);
        }
        foreach (var code in surroundings)
        {
            // The code around a lambda gives its parameters their types.
            if (code is not (ExpressionSyntax or BlockSyntax) or LambdaExpressionSyntax)
            {
                continue;
            }

            // Wider code declares the variables that the plan does not know, and has the receiver of '?.'. It can also
            // give the parameters of a lambda their types.
            if (FindLinked(code, LinkBody) is var (linked, node) && !HasGuess(linked, FindContext(node, linked)))
            {
                return (linked, node);
            }
        }
        return null;

        // The uses in a block, or in an expression, are bound together. One binding for each use would bind the code
        // around them again and again.
        (SemanticModel Model, SyntaxNode Node)? FindLinked<T>(
            T code,
            Func<T, (SemanticModel Model, SyntaxNode Code)?> bind) where T : SyntaxNode
        {
            if (!_linkedCode.TryGetValue(code, out var found))
            {
                found = bind(code);
                _linkedCode.Add(code, found);
            }
            return found is var (linked, copy) ? (linked, FindCopy(use.Node, code, copy)) : null;
        }

        // The whole copied expression around a call that takes a reference. The calls of a chain contain each other, so
        // each of them would be bound on its own otherwise.
        ExpressionSyntax? FindExpression(SyntaxNode code)
            => use.Member != VariableUse.Reference || projection is MethodDeclarationSyntax
                ? null
                : code.AncestorsAndSelf()
                    .TakeWhile(node =>
                        node is not (StatementSyntax or AnonymousFunctionExpressionSyntax)
                        && projection.Span.Contains(node.Span)
                    )
                    .OfType<ExpressionSyntax>()
                    .LastOrDefault();

        // The code around a value decides whether C# converts it, and a pattern has the type of the properties that it
        // names.
        SyntaxNode FindContext(SyntaxNode node, SemanticModel bound)
            => node switch
            {
                ExpressionSyntax place when use.Member == VariableUse.Span => SpanConversion.FindContext(
                    place,
                    bound,
                    cancellationToken),
                ExpressionSyntax place when use.Member == VariableUse.Reference => ReferenceFlow.FindContext(
                    place,
                    bound,
                    cancellationToken),
                IdentifierNameSyntax => node.FirstAncestorOrSelf<PatternSyntax>() ?? node,
                _ => node
            };

        // The wider code can declare a value of the plan that has no planned type.
        bool HasGuess(SemanticModel linked, SyntaxNode code)
            => code.DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(name =>
                    VariableReferences.IsVariableName(name) && UnboundValues.DecideType(linked, name, cancellationToken)
                );
    }

    private (SemanticModel Model, SyntaxNode Code)? LinkBody(SyntaxNode code)
    {
        return IsBehindConditionalAccess() || ReadSlots(code) is not { } slots
            ? null
            : LinkCode(slots, (CSharpSyntaxNode)code, code.SpanStart);

        // C# cannot bind '.Member' or '[index]' without the '?' before it.
        bool IsBehindConditionalAccess()
            => code.DescendantNodesAndSelf()
                .Where(static node => node is MemberBindingExpressionSyntax or ElementBindingExpressionSyntax)
                .Select(static binding =>
                    binding.Ancestors()
                        .OfType<ConditionalAccessExpressionSyntax>()
                        .First(access => access.WhenNotNull.Span.Contains(binding.Span))
                )
                .Any(access => !code.Span.Contains(access.Span));
    }

    // Binds the argument of a generated factory as the result of a lambda that returns the type of the input. C# converts
    // both implicitly, while a cast could use an explicit operator.
    private (SemanticModel Model, SyntaxNode Code)? LinkInput(ArgumentSyntax argument)
    {
        if (ReadInputType(argument) is not { } type || ReadSlots(argument.Expression) is not { } slots)
        {
            return null;
        }

        // C# takes the type of a generic input from the value.
        var result = type is ITypeParameterSymbol ? null : SyntaxFactory.ParseTypeName(_names.Format(type));
        var value = SyntaxFactory.ParenthesizedExpression(argument.Expression);
        return LinkCode(slots, value, argument.SpanStart, result) is var (linked, copy)
            ? (linked, ((ParenthesizedExpressionSyntax)copy).Expression)
            : null;
    }

    private (SemanticModel Model, SyntaxNode Code)? LinkCode(
        IEnumerable<Slot> slots,
        CSharpSyntaxNode code,
        int position,
        TypeSyntax? result = null)
    {
        LinkHook.Value?.Invoke(code);
        var parameters = slots.Select(static slot => $"{slot.Type} {CSharpIdentifier.Escape(slot.Name)}");
        var lambda = SyntaxFactory
            .ParenthesizedLambdaExpression(
                SyntaxFactory.ParseParameterList($"({string.Join(", ", parameters)})"),
                code)
            .WithReturnType(result);
        var statement = SyntaxFactory.ExpressionStatement(lambda);
        return model.TryGetSpeculativeSemanticModel(position, statement, out var linked)
            ? (linked, ((LambdaExpressionSyntax)statement.Expression).Body)
            : null;
    }

    // The copy has the same text, so the node has the same place in it.
    private static SyntaxNode FindCopy(SyntaxNode node, SyntaxNode code, SyntaxNode copy)
    {
        var start = code is ArgumentSyntax argument ? argument.Expression.SpanStart : code.SpanStart;
        var span = new TextSpan(copy.SpanStart + node.SpanStart - start, node.Span.Length);
        return copy
            .DescendantNodesAndSelf(item => item.Span.Contains(span))
            .First(item => item.Span == span && item.RawKind == node.RawKind);
    }

    // The type of the input that the argument of a generated factory supplies, or a type parameter of the step when C#
    // infers it.
    private ITypeSymbol? ReadInputType(ArgumentSyntax argument)
    {
        if (argument.Parent?.Parent is not InvocationExpressionSyntax invocation
            || FindCall(_root!) is not { } call
            || FindConstructor(call) is not { ContainingType: var step } constructor)
        {
            return null;
        }

        var name = (invocation.Expression as MemberAccessExpressionSyntax)?.Name ?? invocation.Expression;
        var input =
            argument.NameColon is { } named
                ? constructor.Parameters.FirstOrDefault(item =>
                    string.Equals(item.Name, named.Name.Identifier.ValueText, StringComparison.OrdinalIgnoreCase)
                )
                : constructor.Parameters.ElementAtOrDefault(invocation.ArgumentList.Arguments.IndexOf(argument));
        if (input is null || !SymbolExtensions.HasOpenType(input.Type, TypeParameterKind.Type))
        {
            return input?.Type;
        }
        if (name is not GenericNameSyntax { TypeArgumentList.Arguments: var written })
        {
            return input.Type as ITypeParameterSymbol;
        }

        var types = written
            .Select(item => model.GetTypeInfo(item, cancellationToken).Type)
            .OfType<ITypeSymbol>()
            .ToArray();
        return types.Length == step.Arity
            ? step.Construct(types)
                .InstanceConstructors[step.InstanceConstructors.IndexOf(constructor)]
                .Parameters[input.Ordinal]
                .Type
            : null;

        PlanCallInfo? FindCall(PlanOperationInfo node)
            => node.Call is { } found && node.Site == Relative(invocation.Span)
                ? found
                : node.FlowChildren.Select(FindCall).FirstOrDefault(static child => child is not null);
    }

    private IMethodSymbol? FindConstructor(PlanCallInfo call)
        => PlanNodeSemanticInspector
            .FindStepSymbol(model.Compilation, call)
            ?.InstanceConstructors.OrderByDescending(static candidate => candidate.Parameters.Length)
            .FirstOrDefault();

    private ITypeSymbol? ReadSlotType(Slot slot, string typeName, IdentifierNameSyntax use)
    {
        // A generic local function can shadow a type parameter in the linked spelling.
        for (var ancestor = use.Parent; ancestor is not null && ancestor != method; ancestor = ancestor.Parent)
        {
            if (ancestor is LocalFunctionStatementSyntax { TypeParameterList: not null })
            {
                return ReadLinkedType(typeName, use.SpanStart);
            }
        }
        if (!slot.HasBoundType)
        {
            slot.BoundType = ReadLinkedType(typeName, use.SpanStart);
            slot.HasBoundType = true;
        }
        return slot.BoundType;
    }

    private bool HasNarrowerReturn()
        => model.GetDeclaredSymbol(method, cancellationToken)?.ReturnType
            is INamedTypeSymbol { TypeArguments.Length: 1 } step
        && step.TypeArgumentNullableAnnotations[0] == NullableAnnotation.NotAnnotated
        && CanBeNull(step.TypeArguments[0]);

    private bool ReadNullableMapReturn(ExpressionSyntax value, TypeInfo info)
    {
        if (info.Nullability.FlowState == NullableFlowState.MaybeNull)
        {
            return true;
        }
        if (SymbolExtensions.Unwrap(value) is not InvocationExpressionSyntax call)
        {
            return false;
        }
        var binding = model.GetSymbolInfo(call, cancellationToken);
        var symbol = binding.Symbol ?? (binding.CandidateSymbols.Length == 1 ? binding.CandidateSymbols[0] : null);
        return symbol is IMethodSymbol { ReturnNullableAnnotation: NullableAnnotation.Annotated };
    }

    private ITypeSymbol? ReadQueryType(SyntaxNode expression, ITypeSymbol? authored, string? known)
    {
        // Query range variables don't expose the projection's top-level nullability.
        // The linked type remains usable even when the authored callback was unbound. An authored type
        // that is only partly bound still tells whether the value can contain null.
        return authored is not null && !ContainsErrorType(authored, expression.SpanStart) ? authored
            : known is not null ? ReadLinkedType(known, expression.SpanStart)
            : ValueExpressionInspector.IsUnbound(authored) ? null : authored;
    }

    public ITypeSymbol? ReadLinkedType(string type, int position)
        => model
            .GetSpeculativeTypeInfo(
                position,
                SyntaxFactory.ParseTypeName(type),
                SpeculativeBindingOption.BindAsTypeOrNamespace)
            .Type;

    private static bool CanBeNull(ITypeSymbol type)
        => type.IsReferenceType || type is ITypeParameterSymbol { IsValueType: false };

    private string? ReadAnnotatedType(PlanOperationInfo node, TypeInfo info, string known, SyntaxNode expression)
    {
        // A bound Map has already inferred its continuation type. A generic body
        // can be MaybeNull even when the bound type argument is unannotated.
        if (info.Type is ITypeParameterSymbol
            && node.Site is { } site
            && FindSite(site) is InvocationExpressionSyntax map
            && model.GetSymbolInfo(map, cancellationToken).Symbol
                is IMethodSymbol { ReturnType: INamedTypeSymbol { TypeArguments.Length: 1 } resultStep }
            && resultStep.IsDefinition(KnownTypeSymbols.GetOrCreate(model.Compilation).Step)
            && resultStep.TypeArguments[0] is ITypeParameterSymbol parameter)
        {
            return parameter.WithNullableAnnotation(resultStep.TypeArgumentNullableAnnotations[0]).TypeName();
        }

        if (info.Type is not { } type
            || info.Nullability.FlowState == NullableFlowState.None
            || ContainsErrorType(type, expression.SpanStart)
            || !HasBoundMapInput(expression)
            || type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).TypeName() != known.TrimEnd('?'))
        {
            return null;
        }

        // Roslyn's flow state supplies the outer annotation; the symbol keeps nested annotations.
        return type.WithNullableAnnotation(
                info.Nullability.FlowState == NullableFlowState.MaybeNull
                    ? NullableAnnotation.Annotated
                    : NullableAnnotation.NotAnnotated)
            .TypeName();
    }

    private bool HasBoundMapInput(SyntaxNode body)
    {
        var parameter = ReadMapInput(body);
        return parameter is not null
            && model.GetDeclaredSymbol(parameter, cancellationToken) is IParameterSymbol input
            && !ContainsErrorType(input.Type, parameter.SpanStart);
    }

    private static ParameterSyntax? ReadMapInput(SyntaxNode body)
        => body.Parent switch
        {
            SimpleLambdaExpressionSyntax lambda => lambda.Parameter,
            ParenthesizedLambdaExpressionSyntax { ParameterList.Parameters: { Count: 1 } parameters } => parameters[0],
            _ => null
        };

    private string? ReadBlockRejection(PlanOperationInfo node, BlockSyntax block)
    {
        var hasValueReturn = false;
        var hasBareReturn = false;
        foreach (
            var statement in block.DescendantNodes(static node =>
                node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
            ))
        {
            switch (statement)
            {
                case YieldStatementSyntax:
                    return "projection contains yield";
                case ReturnStatementSyntax { Expression: null }:
                    hasBareReturn = true;
                    break;
                case ReturnStatementSyntax:
                    hasValueReturn = true;
                    break;
            }
        }

        var boundInput = HasBoundMapInput(block);
        foreach (var diagnostic in model.GetDiagnostics(block.Span, cancellationToken))
        {
            if (diagnostic.Severity != DiagnosticSeverity.Error || diagnostic.IsWarningAsError)
            {
                continue;
            }

            // Generated step factories do not exist in the input compilation. Leave
            // those references to Foam's separate step-usage and factory checks.
            if (diagnostic.Id is "CS0103" or "CS1955")
            {
                var site = block.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
                var member = site.FirstAncestorOrSelf<MemberAccessExpressionSyntax>();
                if (member?.Parent is InvocationExpressionSyntax call
                    && call.Expression == member
                    && FactoryNameResolver.FindQualifiedSourceScope(
                        model,
                        member,
                        KnownTypeSymbols.GetOrCreate(model.Compilation),
                        cancellationToken)
                        is not null)
                {
                    continue;
                }
                if (diagnostic.Id == "CS0103")
                {
                    return "projection binding error";
                }
            }
            if (boundInput)
            {
                return "projection binding error";
            }
        }

        if (!boundInput)
        {
            // These errors would otherwise surface on the generated helper signature
            // or plan plumbing, outside the mapped body.
            if (hasBareReturn || !hasValueReturn && ReadExplicitMapResult(node, block) is null)
            {
                return "projection binding error";
            }
            if (block.Statements.Count > 0
                && model.AnalyzeControlFlow(block.Statements[0], block.Statements.Last())
                    is { Succeeded: true, EndPointIsReachable: true })
            {
                return "projection binding error";
            }
        }
        return null;
    }

    private string? Infer(
        SyntaxNode expression,
        IReadOnlyList<Slot> scope,
        out InferenceRejection? rejection,
        out bool mayContainNull,
        bool preserveNullability = true,
        bool requireWritableTuple = false,
        string? text = null)
    {
        rejection = null;
        mayContainNull = false;
        if (scope.Count == 0 || scope.Any(static slot => slot.Type is null))
        {
            return null;
        }

        text ??= StateSteps(expression) ?? expression.ToString();
        // A naturally typed lambda supplies the earlier range and continuation variables.
        // Binding its return type needs only authored syntax and the linked result types.
        // Do not introduce a probe parameter for a name declared in the copied body.
        var declarations = expression is BlockSyntax ? ProjectionNames.ReadDeclarations(expression) : null;
        // A parameter stands for one variable of the authored code. Another variable of its name hides it, and
        // a variable without a planned type must be bound where the expression is written, not at the method
        // start, where its name can mean a member or another slot.
        var reads = ReadOuterVariables(expression);
        var others = reads.Where(read => !scope.Any(slot => slot.Declaration == read.Declaration)).ToArray();
        var readsOtherVariable = others.Any(read => !_variableTypes.ContainsKey(read.Declaration));
        var visible = scope
            .Where(slot => !reads.Any(read => read.Name == slot.Name && read.Declaration != slot.Declaration))
            .Select(static slot => (slot.Name, Type: slot.Type!))
            .Concat(
                others
                    .Where(read => _variableTypes.ContainsKey(read.Declaration))
                    .Select(read => (read.Name, Type: ReadVariableType(expression, read, scope))));
        var parameters = (
            declarations is null
                ? visible
                : visible.Where(variable =>
                    !declarations.TryGetValue(variable.Name, out var locals)
                    || !locals.Any(static local => local.ConflictsWithParameter)
                )).Select(static variable => $"{variable.Type} {CSharpIdentifier.Escape(variable.Name)}");
        // Read the expression's type and flow state together instead of inferring
        // its natural return type and then binding it again for nullability.
        const NullableContext nullable = NullableContext.AnnotationsEnabled | NullableContext.WarningsEnabled;
        if (preserveNullability
            && !readsOtherVariable
            && expression is ExpressionSyntax value
            && (model.GetNullableContext(value.SpanStart) & nullable) == nullable
            && InferExpression(text, parameters) is { } inferred)
        {
            return ReadInferredType(inferred, value.SpanStart, out rejection, requireWritableTuple);
        }

        var probe = SyntaxFactory.ParseExpression(
            $"new[] {{ ({string.Join(", ", parameters)}) => {text} }}");
        if (HasFailingPattern(SyntaxFactory.Block(SyntaxFactory.ExpressionStatement(probe))))
        {
            rejection = new(FailingPattern.Rejection);
            return null;
        }

        var type = model
            .GetSpeculativeTypeInfo(expression.SpanStart, probe, SpeculativeBindingOption.BindAsExpression)
            .Type;
        if (type is not IArrayTypeSymbol { ElementType: INamedTypeSymbol { DelegateInvokeMethod: { } invoke } })
        {
            return null;
        }

        var result = invoke.ReturnType.WithNullableAnnotation(invoke.ReturnNullableAnnotation);
        mayContainNull = !preserveNullability && CanContainNullability(result);
        if (preserveNullability
            && !readsOtherVariable
            && CanContainNullability(result)
            && HasNullableAnnotations(expression.SpanStart)
            && InferNullable(text, expression.SpanStart, parameters) is { } annotated)
        {
            return annotated;
        }
        if (!preserveNullability && !result.IsValueType)
        {
            result = result.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        }
        return ReadInferredType(result, expression.SpanStart, out rejection, requireWritableTuple);
    }

    internal readonly record struct InferenceRejection(string Reason, string? Type = null);

    // The linked type of a pattern variable. Flow analysis does not know the type of a computed value or of a
    // part of a value from a generated factory, so infer that one from the pattern.
    private string? ReadPatternType(PlanOperationInfo binding, IReadOnlyList<Slot> scope)
    {
        if (binding.Site is not { } site
            || FindSite(site) is not SingleVariableDesignationSyntax variable)
        {
            return null;
        }

        // A guessed type can be dynamic too, so the correction comes first.
        if (FindChangedPatternType(variable, binding.ValueType) is { } changed)
        {
            SaveCorrection(binding, changed);
            _variableTypes[binding.LocalDeclarations[0]] = changed;
            RecordRejection(binding, ReadLinkedType(changed, variable.SpanStart));
            return changed;
        }

        // C# gives the variable the type that its pattern states, whatever type the matched value has.
        if (!binding.NamesPart && ReadWrittenType(variable, binding.ValueType) is { } written)
        {
            SaveResult(binding, written);
            return null;
        }

        var declared = (model.GetDeclaredSymbol(variable, cancellationToken) as ILocalSymbol)?.Type;
        var dynamicType = declared is null ? null : ReadDynamicPatternType(variable, declared);
        var type = dynamicType is null ? binding.ValueType : null;
        // The planned type of a value from an earlier step does not say that a var pattern can match null.
        var mayBeNull =
            variable.Parent is VarPatternSyntax
            && declared is { TypeKind: TypeKind.Error } or { IsReferenceType: true };
        var inferred = dynamicType ?? (type is null || mayBeNull ? InferPatternType(variable, scope) : null);
        if (type is null)
        {
            type = inferred ?? InferDeclaredType(variable) ?? ReadAuthoredType(variable, declared);
            type = InferNullableArmVariable(binding, variable, type, scope) ?? type;
            if ((type ?? (binding.NamesPart ? ReadWrittenType(variable, known: null) : null)) is { } supplied)
            {
                SaveResult(binding, supplied);
            }
        }
        else if (InferNullableArmVariable(binding, variable, type, scope) is { } nullable)
        {
            type = nullable;
            SaveResult(binding, type);
        }
        else if (inferred == type + "?")
        {
            type = inferred;
        }
        if (type is not null)
        {
            _variableTypes[binding.LocalDeclarations[0]] = type;
        }
        RecordRejection(
            binding,
            declared is null or { TypeKind: TypeKind.Error } && type is not null
                ? ReadLinkedType(type, variable.SpanStart)
                : declared);
        return type;
    }

    // The type of a var variable that may be null where its switch arm gives the value. The generated switch passes the
    // variable on there, so a type without the '?' would warn.
    private string? InferNullableArmVariable(
        PlanOperationInfo binding,
        SingleVariableDesignationSyntax variable,
        string? type,
        IReadOnlyList<Slot> scope)
        => type?.EndsWith("?", StringComparison.Ordinal) == false
        && variable.Parent is VarPatternSyntax or ParenthesizedVariableDesignationSyntax
        && model.GetDeclaredSymbol(variable, cancellationToken) is not ILocalSymbol { Type.IsValueType: true }
        && variable.Ancestors().FirstOrDefault(DeclaresPattern) is SwitchExpressionArmSyntax arm
        && InferVariableType(arm.Expression, (binding.LocalNames[0], binding.LocalDeclarations[0]), scope)
            is { } inferred
        && inferred == type + "?"
            ? inferred
            : null;

    private void RecordRejection(PlanOperationInfo binding, ITypeSymbol? type)
    {
        var reason =
            type is null ? null
            : type.IsRefLikeType ? RefStructRejection
            : ContainsAnonymousType(type) ? TypeNameDiagnostic.Anonymous
            : null;
        if (reason is not null)
        {
            _rejectedVariables[binding.LocalDeclarations[0]] =
                (reason, type!.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat));
        }
    }

    private string? InferPatternType(SingleVariableDesignationSyntax variable, IReadOnlyList<Slot> scope)
    {
        var name = variable.Identifier.Text;
        return variable.Ancestors().FirstOrDefault(DeclaresPattern) switch
        {
            IsPatternExpressionSyntax pattern => InferOrDynamic(
                pattern,
                scope,
                out _,
                text: $"({pattern}) ? {name} : throw null!"),
            // Another part of an arm can declare the variable, where its pattern says nothing about the type.
            SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } arm
                when arm.Pattern.Span.Contains(variable.Span) => InferOrDynamic(
                match,
                scope,
                out _,
                text: $"({match.GoverningExpression}) switch {{ {arm.Pattern} => {name}, _ => throw null! }}"),
            _ => null
        };
    }

    private static bool DeclaresPattern(SyntaxNode node)
        => node is IsPatternExpressionSyntax or SwitchExpressionArmSyntax;

    // The planned type of a variable. Another variable or a member can have its name.
    private string? FindVariableType(IdentifierNameSyntax identifier, IReadOnlyList<Slot> scope)
    {
        if (FindDeclaration(identifier) is not { } declaration)
        {
            return null;
        }

        _variableTypes.TryGetValue(declaration, out var type);
        return scope.FirstOrDefault(slot => slot.Declaration == declaration)?.Type ?? type;
    }

    // The planned type does not say what the conditions around a copy prove about null, nor that a var pattern
    // or an out argument can give null. The copy keeps the null state that the variable has there.
    private string ReadVariableType(
        SyntaxNode expression,
        (string Name, int Declaration) variable,
        IReadOnlyList<Slot> scope)
    {
        var type = _variableTypes[variable.Declaration];
        return
            InferVariableType(expression, variable, scope) is { } inferred && inferred.TrimEnd('?') == type.TrimEnd('?')
            ? inferred
            : type;
    }

    // Generated factories can leave the null state of a variable unknown, so read it again from the conditions and the
    // switch arms that lead to the expression, with the types of the plan.
    private string? InferVariableType(
        SyntaxNode expression,
        (string Name, int Declaration) variable,
        IReadOnlyList<Slot> scope)
    {
        const NullableContext nullable = NullableContext.AnnotationsEnabled | NullableContext.WarningsEnabled;
        if ((model.GetNullableContext(expression.SpanStart) & nullable) != nullable)
        {
            return null;
        }

        var declaration = method.SpanStart + variable.Declaration;
        var name = CSharpIdentifier.Escape(variable.Name);
        var text = name;
        var conditions = new List<SyntaxNode>();
        for (var node = expression; !DeclaresVariable() && node != method; node = node.Parent!)
        {
            text = StateArm(node, StateCondition(node, text, conditions), conditions);
        }
        if (!DeclaresVariable())
        {
            // After the conditional, both of its outcomes count.
            var condition = method
                .FindToken(declaration)
                .Parent!.Ancestors()
                .OfType<ConditionalExpressionSyntax>()
                .FirstOrDefault(conditional => conditional.Condition.Span.Contains(declaration))
                ?.Condition;
            if (condition is null)
            {
                return null;
            }
            text = $"({condition}) ? {name} : {name}";
            conditions = [condition];
        }

        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var read in conditions.SelectMany(ReadOuterVariables))
        {
            if (!conditions.Any(condition => condition.Span.Contains(method.SpanStart + read.Declaration)))
            {
                _variableTypes.TryGetValue(read.Declaration, out var other);
                if ((scope.FirstOrDefault(slot => slot.Declaration == read.Declaration)?.Type ?? other) is not { } type)
                {
                    return null;
                }
                parameters[read.Name] = $"{type} {CSharpIdentifier.Escape(read.Name)}";
            }
        }
        return InferExpression(text, parameters.Values) is { } result
            ? ReadInferredType(result, expression.SpanStart, out _, requireWritableTuple: false)
            : null;

        bool DeclaresVariable() => conditions.Any(condition => condition.Span.Contains(declaration));
    }

    // Puts the text for a branch below the condition that leads to it.
    private static string StateCondition(SyntaxNode branch, string text, List<SyntaxNode> conditions)
    {
        if (branch.Parent is not ConditionalExpressionSyntax conditional || branch == conditional.Condition)
        {
            return text;
        }

        conditions.Add(conditional.Condition);
        return branch == conditional.WhenTrue
            ? $"({conditional.Condition}) ? ({text}) : throw null!"
            : $"({conditional.Condition}) ? throw null! : ({text})";
    }

    private int? FindDeclaration(IdentifierNameSyntax identifier)
        => VariableReferences.Find(model, identifier, cancellationToken)?.Declaration - method.SpanStart;

    // The variables that the expression reads and the method declares outside of it, by declaration.
    private List<(string Name, int Declaration)> ReadOuterVariables(SyntaxNode expression)
    {
        var reads = new List<(string Name, int Declaration)>();
        if ((_declaredNames ??= ProjectionNames.ReadDeclarations(method)) is not { } declared)
        {
            return reads;
        }

        foreach (var identifier in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            var name = identifier.Identifier.ValueText;
            if (declared.ContainsKey(name)
                && VariableReferences.Find(model, identifier, cancellationToken) is { } reference
                && !expression.Span.Contains(reference.Declaration)
                && method.Span.Contains(reference.Declaration))
            {
                var declaration = reference.Declaration - method.SpanStart;
                if (!reads.Contains((name, declaration)))
                {
                    reads.Add((name, declaration));
                }
            }
        }
        return reads;
    }

    internal string? ReadInferredType(
        ITypeSymbol result,
        int position,
        out InferenceRejection? rejection,
        bool requireWritableTuple)
    {
        if (result.TypeKind == TypeKind.Dynamic)
        {
            rejection = new(TypeNameDiagnostic.Dynamic);
            return null;
        }

        rejection = null;
        if (ContainsErrorType(result, position))
        {
            return null;
        }

        if (_names.FindUnavailable(result) is { } unavailable)
        {
            rejection = unavailable.IsAnonymousType
                ? new(TypeNameDiagnostic.Anonymous)
                : new(TypeNameDiagnostic.Reason(unavailable), unavailable.TypeName());
            return null;
        }

        if (requireWritableTuple && result is INamedTypeSymbol { IsTupleType: true })
        {
            return IsWritableSlotType(result) ? _names.Format(result) : null;
        }

        if (ComposedReceiverType.ReadTypeName(model, position, result) is { } name)
        {
            return name.ToString();
        }

        rejection = new(ContainsAnonymousType(result) ? TypeNameDiagnostic.Anonymous : "unnameable computed value");
        return null;
    }

    private ITypeSymbol? InferExpression(string expression, IEnumerable<string> parameters)
    {
        var probe = SyntaxFactory.ParseStatement(
            $"{{ _ = new[] {{ ({string.Join(", ", parameters)}) => {expression} }}; }}");
        if (probe is not BlockSyntax { ContainsDiagnostics: false } block
            || (method.Body?.OpenBraceToken.Span.End ?? method.ExpressionBody?.Expression.SpanStart)
                is not { } position
            || HasFailingPattern(block))
        {
            return null;
        }

        var replacement = method.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
        if (replacement.Body is not { Statements: { Count: 1 } statements }
            || statements[0]
                is not ExpressionStatementSyntax
                {
                    Expression: AssignmentExpressionSyntax
                    {
                        Right: ImplicitArrayCreationExpressionSyntax { Initializer.Expressions: { Count: 1 } items }
                    }
                }
            || items[0] is not LambdaExpressionSyntax { Body: ExpressionSyntax body }
            || !model.TryGetSpeculativeSemanticModelForMethodBody(position, replacement, out var rebound))
        {
            return null;
        }

        var info = rebound.GetTypeInfo(body, cancellationToken);
        if (info.Type is not { TypeKind: not TypeKind.Error } type
            || info.Nullability.FlowState == NullableFlowState.None)
        {
            return null;
        }

        if (type.TypeKind == TypeKind.Dynamic)
        {
            type = ReadProbedVariableType(rebound, body, type);
        }

        return CanBeNull(type)
            ? type.WithNullableAnnotation(
                info.Nullability.FlowState == NullableFlowState.MaybeNull
                    ? NullableAnnotation.Annotated
                    : NullableAnnotation.NotAnnotated)
            : type;
    }

    private string? InferNullable(string body, int bodyStart, IEnumerable<string> parameters)
    {
        // A natural lambda type omits nullable flow information. Generic method inference
        // incorporates it, including when several returns contribute to one result type.
        if (BindProbe("<TResult>(global::System.Func<TResult> projection)", $"() => {body}", parameters)
            is not { TypeArguments.Length: 1 } inferred)
        {
            return null;
        }

        var result = inferred.TypeArguments[0].WithNullableAnnotation(inferred.TypeArgumentNullableAnnotations[0]);
        return ComposedReceiverType.ReadTypeName(model, bodyStart, result)?.ToString();
    }

    // Binds a call of a generic local function with this signature, in a lambda with these parameters.
    private IMethodSymbol? BindProbe(string signature, string arguments, IEnumerable<string> parameters)
    {
        var probeName = "__foamProbe";
        var authored = method.ToString();
        while (authored.IndexOf(probeName, StringComparison.Ordinal) >= 0)
        {
            probeName += "_";
        }

        var block = (BlockSyntax)
            SyntaxFactory.ParseStatement(
                $$"""
                {
                    static void {{probeName}}{{signature}} { }
                    _ = new[] { ({{string.Join(", ", parameters)}}) => {{probeName}}({{arguments}}) };
                }
                """);
        if (HasFailingPattern(block))
        {
            return null;
        }

        var replacement = method.WithExpressionBody(null).WithSemicolonToken(default).WithBody(block);
        var position = method.Body?.OpenBraceToken.Span.End ?? method.ExpressionBody!.Expression.SpanStart;
        if (!model.TryGetSpeculativeSemanticModelForMethodBody(position, replacement, out var rebound))
        {
            return null;
        }

        var invocation = replacement.Body!.Statements[1].DescendantNodes().OfType<InvocationExpressionSyntax>().First();
        return rebound.GetSymbolInfo(invocation, cancellationToken).Symbol as IMethodSymbol;
    }

    // A probe binds the authored patterns with the types of the plan, which Roslyn does not know before.
    private bool HasFailingPattern(BlockSyntax probe)
        => FailingPattern.Find(model, method, probe, cancellationToken) is not null;

    private bool HasNullableAnnotations(int position)
        => (model.GetNullableContext(position) & NullableContext.AnnotationsEnabled) != 0;

    private static bool CanContainNullability(ITypeSymbol type)
        => type.IsReferenceType
        || type is ITypeParameterSymbol
        || type is INamedTypeSymbol named && named.TypeArguments.Any(CanContainNullability);

    private SyntaxNode? FindSite(TextSpan site)
        => site is { Start: >= 0, Length: > 0 }
            ? method.FindNode(new TextSpan(method.SpanStart + site.Start, site.Length), getInnermostNodeForTie: true)
            : null;

    private IReadOnlyList<Slot> BindContinuation(
        IReadOnlyList<Slot> scope,
        PlanOperationInfo node,
        string? input,
        string[]? items)
    {
        if (items is null)
        {
            return BindSlot(scope, node, input);
        }

        var names = node.LocalNames;
        var discard = names.Count(static name => name == "_") > 1;
        for (var i = 0; i < names.Count; i++)
        {
            if (!discard || names[i] != "_")
            {
                scope = BindSlot(scope, names[i], items[i], node.LocalDeclarations[i], isTupleItem: true);
            }
        }
        return scope;
    }

    private static void CaptureInputs(WithLinkedInputs capture, SyntaxNode body, string? input, string[]? items)
    {
        if (items is not null && body.Parent is ParenthesizedLambdaExpressionSyntax lambda)
        {
            for (var i = 0; i < items.Length; i++)
            {
                var parameter = lambda.ParameterList.Parameters[i];
                if (parameter.Type is null)
                {
                    capture.Capture(parameter.Identifier, items[i]);
                }
            }
        }
        else if (ReadMapInput(body) is { Type: null } parameter)
        {
            capture.Capture(parameter.Identifier, input);
        }
    }

    private IReadOnlyList<Slot> BindSlot(IReadOnlyList<Slot> scope, PlanOperationInfo node, string? type)
    {
        if (node.LocalNames.Count != 1)
        {
            return scope;
        }

        return BindSlot(scope, node.LocalNames[0], type, node.LocalDeclarations[0]);
    }

    private IReadOnlyList<Slot> BindSlot(
        IReadOnlyList<Slot> scope,
        string name,
        string? type,
        int declaration,
        bool isTupleItem = false)
    {
        var authored = ReadAuthoredType(type, declaration);
        if (authored is not null)
        {
            _slotTypes[declaration] = authored;
        }

        var slot = new Slot(name, authored, declaration) { IsTupleItem = isTupleItem };
        for (var i = 0; i < scope.Count; i++)
        {
            if (scope[i].Name == slot.Name)
            {
                // The probe declares only the names the authored projection can see.
                Slot[] visible = [.. scope];
                visible[i] = slot;
                return visible;
            }
        }

        return [.. scope, slot];
    }

    private TypeSyntax? ReadExplicitMapResult(PlanOperationInfo node, SyntaxNode expression)
    {
        if (node.Form != PlanForm.Map)
        {
            return null;
        }

        if (node.Site is { } site
            && FindSite(site) is InvocationExpressionSyntax call
            && call.Expression is MemberAccessExpressionSyntax { Name: GenericNameSyntax generic }
            && generic.Arity == node.LocalNames.Count + 1)
        {
            return generic.TypeArgumentList.Arguments[node.LocalNames.Count];
        }

        return (expression.Parent as ParenthesizedLambdaExpressionSyntax)?.ReturnType;
    }

    private static bool IsParameter(SeparatedSyntaxList<ParameterSyntax> parameters, string name)
    {
        foreach (var parameter in parameters)
        {
            if (parameter.Identifier.ValueText == name)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsWritableSlotType(ITypeSymbol type) => ForEachSourceBinding.CanWrite(model.Compilation, type, method);

    private bool ContainsErrorType(ITypeSymbol type, int position)
        => type.TypeKind == TypeKind.Error
            && !type.IsGeneratedUnion(KnownTypeSymbols.GetOrCreate(model.Compilation))
        || type switch
        {
            ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } parameter => !model
                .LookupSymbols(position, name: parameter.Name)
                .Any(symbol => SymbolEqualityComparer.Default.Equals(symbol, parameter)),
            INamedTypeSymbol named => named.TypeArguments.Any(argument => ContainsErrorType(argument, position))
                || named.ContainingType is { } container && ContainsErrorType(container, position),
            IArrayTypeSymbol array => ContainsErrorType(array.ElementType, position),
            _ => false
        };

    private static bool ContainsAnonymousType(ITypeSymbol type)
        => type switch
        {
            INamedTypeSymbol named => named.IsAnonymousType || named.TypeArguments.Any(ContainsAnonymousType),
            IArrayTypeSymbol array => ContainsAnonymousType(array.ElementType),
            _ => false
        };

    // Declaration is where the method declares the variable, relative to the method start.
    private sealed record Slot(string Name, string? Type, int Declaration)
    {
        public bool IsTupleItem { get; init; }
        public bool HasBoundType { get; set; }
        public ITypeSymbol? BoundType { get; set; }
    }
}
