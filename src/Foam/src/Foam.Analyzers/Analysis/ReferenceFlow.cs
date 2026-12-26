using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Follows a reference to a variable through the calls, spans and local variables that take it, and decides whether the
/// code writes the variable through it. C# only gives a readable reference to these, but a method such as
/// <c>Unsafe.AsRef</c> makes a writable one of it. The declaration of a method decides what its result can refer to,
/// not its body. Each answer is <c>null</c> when a call is not known before the plan gives its values their types.
/// </summary>
internal sealed class ReferenceFlow
{
    private readonly HashSet<ISymbol> _locals = [with(SymbolEqualityComparer.Default)];
    // A variable can hold the reference itself and also be a holder.
    private readonly HashSet<ISymbol> _holders = [with(SymbolEqualityComparer.Default)];
    // The local functions that get the reference as an argument.
    private readonly HashSet<ISymbol> _called = [with(SymbolEqualityComparer.Default)];
    private readonly ExpressionSyntax _place;
    private readonly SemanticModel _model;
    private readonly Func<VariableUse, ITypeSymbol, bool>? _isWrite;
    private readonly CancellationToken _cancellationToken;
    private SyntaxNode? _code;

    private ReferenceFlow(
        ExpressionSyntax place,
        SemanticModel model,
        Func<VariableUse, ITypeSymbol, bool>? isWrite,
        CancellationToken cancellationToken)
    {
        _place = place;
        _model = model;
        _isWrite = isWrite;
        _cancellationToken = cancellationToken;
    }

    /// <summary>
    /// Whether the code writes the variable, or a part of it, through a reference that a call or a span takes.
    /// </summary>
    /// <param name="place">The expression that names the variable or its part.</param>
    /// <param name="model">The model of the code around the expression.</param>
    /// <param name="isWrite">
    /// Decides whether a use of a reference writes a value of the type. Without it, each use can be a write.
    /// </param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static bool? Writes(
        ExpressionSyntax place,
        SemanticModel model,
        Func<VariableUse, ITypeSymbol, bool>? isWrite,
        CancellationToken cancellationToken)
        => new ReferenceFlow(place, model, isWrite, cancellationToken).FollowStorage(place, isVariable: true);

    /// <summary>
    /// Finds the code that the reference passes through.
    /// </summary>
    public static SyntaxNode FindContext(
        ExpressionSyntax place,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var flow = new ReferenceFlow(place, model, null, cancellationToken);
        flow.FollowStorage(place, isVariable: true);
        return flow._code!;
    }

    /// <summary>
    /// Whether the member gives a reference to the value of the type that it runs on, when the value itself is only
    /// readable.
    /// </summary>
    public static bool TakesReceiver(ISymbol member)
        => member switch
        {
            IMethodSymbol { ReducedFrom: { } extension } => TakesReference(extension.Parameters[0]),
            { ContainingType: { IsExtension: true, ExtensionParameter: { } receiver } } => TakesReference(receiver),
            _ => HasUnscopedReference(member)
                || member is IPropertySymbol { GetMethod: { } getter } && HasUnscopedReference(getter)
        };

    // Follows an expression that names storage which C# only lets the code read. The variable itself counts as one,
    // because VariableUse reads each direct write of it.
    private bool? FollowStorage(ExpressionSyntax place, bool isVariable)
    {
        var value = VariableUse.Unwrap(place);
        Include(value);
        var types = _model.GetTypeInfo(value, _cancellationToken);
        // Roslyn also calls a type that is not known yet a reference type.
        var isObject = types.Type is { IsReferenceType: true, TypeKind: not TypeKind.Error };
        if (IsSpan(types.ConvertedType) && !IsSpan(types.Type))
        {
            return !isObject && TakesOperand(_model.GetConversion(value, _cancellationToken).MethodSymbol)
                ? FollowSpan(value)
                : false;
        }

        switch (value.Parent)
        {
            case RefExpressionSyntax reference:
                return FollowRef(reference, isReadOnly: true);
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.AddressOfExpression } address:
                return FollowAddress(address);
            case ArgumentSyntax argument:
                return FollowArgument(argument, value, isSpan: false);
            case MemberAccessExpressionSyntax or ElementAccessExpressionSyntax
                when !isObject && IsReceiver(value):
                return FollowMember((ExpressionSyntax)value.Parent, types.Type, isVariable);
            case CommonForEachStatementSyntax loop when loop.Expression == value:
                return loop is ForEachStatementSyntax { Type: RefTypeSyntax } each ? FollowLoop(each) : false;
            case CastExpressionSyntax cast
                when !isObject && IsSpan(ReadType(cast)):
                return TakesOperand(_model.GetSymbolInfo(cast, _cancellationToken).Symbol as IMethodSymbol)
                    ? FollowSpan(cast)
                    : false;
        }
        // The code around a value without a type decides whether it becomes a span.
        if (!ValueExpressionInspector.IsUnbound(types.Type))
        {
            return false;
        }
        return value.Parent switch
        {
            ConditionalExpressionSyntax choice when choice.Condition != value => FollowBranch(choice),
            SwitchExpressionArmSyntax { Parent: ExpressionSyntax match } => FollowBranch(match),
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax local } => FollowSpanLocal(
                _model.GetDeclaredSymbol(local, _cancellationToken)),
            AssignmentExpressionSyntax assignment when assignment.Right == value => FollowSpanLocal(
                _model.GetSymbolInfo(assignment.Left, _cancellationToken).Symbol),
            _ => false
        };

        bool? FollowBranch(ExpressionSyntax whole)
            => IsSpan(ReadType(whole)) ? FollowSpan(whole) : FollowStorage(whole, isVariable);

        bool? FollowSpanLocal(ISymbol? local)
            => local is ILocalSymbol { Type: var type } && (IsSpan(type) || type is IPointerTypeSymbol)
                ? FollowLocal(local)
                : false;
    }

    // Follows a reference that can write what it refers to.
    private bool? FollowReference(ExpressionSyntax reference)
    {
        var value = VariableUse.Unwrap(reference);
        var end = value;
        while (IsReceiver(end) || end.Parent is InvocationExpressionSyntax call && call.Expression == end)
        {
            end = VariableUse.Unwrap((ExpressionSyntax)end.Parent!);
        }
        Include(end);
        Include(VariableUse.FindAssignment(end) ?? SpanConversion.FindContext(end, _model, _cancellationToken));
        switch (value.Parent)
        {
            case RefExpressionSyntax part:
                return FollowRef(part, isReadOnly: false);
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.AddressOfExpression } address:
                return FollowAddress(address);
            case ForEachStatementSyntax loop:
                Include(loop);
                break;
        }

        var uses = VariableUse.Read(value, _model, includeGuesses: false, _cancellationToken, includeReferences: false);
        var type = ReadType(value);
        bool? isWritten =
            uses is null ? false
            : uses.Any(static use => use.Path.Length == 0) ? true
            : _isWrite is null || ValueExpressionInspector.IsUnbound(type) ? null
            : uses.Any(use => _isWrite(use, type!));
        return Either(isWritten, FollowStorage(value, isVariable: false));
    }

    // Follows a span, or another ref struct, that can hold the reference. A holder is a ref struct that got it from a
    // call of one of its methods. C# gives that method a reference that it can only read, so what the holder can write
    // is storage of its own, and only what it gives back as readonly can be the variable.
    private bool? FollowSpan(ExpressionSyntax span, bool isHolder = false)
    {
        var value = VariableUse.Unwrap(span);
        Include(value);
        var types = _model.GetTypeInfo(value, _cancellationToken);
        var type = IsSpan(types.ConvertedType) ? types.ConvertedType : types.Type;
        if (isHolder && type.IsSystemType("Span", arity: 1))
        {
            return false;
        }
        isHolder &= !type.IsSystemType("ReadOnlySpan", arity: 1);
        if (isHolder && value.Parent is RefExpressionSyntax alias)
        {
            value = alias;
        }

        var isWritable = !isHolder && type is not null && CanWrite(type);
        switch (value.Parent)
        {
            case ArgumentSyntax argument:
                return isWritable ? true : FollowArgument(argument, value, isSpan: true, isHolder: isHolder);
            case MemberAccessExpressionSyntax member when member.Expression == value:
                return FollowSpanMember(member, type, isWritable, isHolder);
            case ElementAccessExpressionSyntax element when element.Expression == value:
                return isHolder ? FollowSpanMember(element, type, isWritable, isHolder)
                    : IsSpan(ReadType(element)) ? FollowSpan(element)
                    : isWritable ? FollowReference(element)
                    : FollowStorage(element, isVariable: false);
            case CastExpressionSyntax cast:
                return IsSpan(ReadType(cast)) ? FollowSpan(cast, isHolder) : isWritable;
            case ConditionalExpressionSyntax choice when choice.Condition != value:
                return FollowSpan(choice, isHolder);
            case SwitchExpressionArmSyntax { Parent: ExpressionSyntax match }:
                return FollowSpan(match, isHolder);
            case EqualsValueClauseSyntax { Parent.Parent.Parent: FixedStatementSyntax }
                when isHolder && !PinsReadOnly():
                return false;
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax local }:
                return FollowLocal(_model.GetDeclaredSymbol(local, _cancellationToken), isHolder);
            case AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax { Parent: ExpressionSyntax made } }:
                return FollowSpan(made, isHolder);
            case AssignmentExpressionSyntax assignment when assignment.Right == value:
                return FollowTarget(assignment.Left, isHolder);
            case CommonForEachStatementSyntax loop when loop.Expression == value:
                return FollowLoop(loop, isHolder);
            case IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax:
                return FollowPatterns(value.Parent, isHolder);
            case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                return FollowReturn(value.Parent, isHolder);
            // C# passes the span to a method of the string handler.
            case InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax text }
                when IsSpan(_model.GetTypeInfo(text, _cancellationToken).ConvertedType):
                return FollowSpan(text, isHolder: true);
            // The code that gets the span here is not followed.
            case RefExpressionSyntax or AnonymousFunctionExpressionSyntax:
                return !isHolder;
            default:
                return false;
        }

        bool PinsReadOnly()
            => type?.GetMembers("GetPinnableReference")
                .Any(static member => member is IMethodSymbol { RefKind: RefKind.RefReadOnly }) == true;
    }

    // Follows the result of a call that C# cannot bind before the plan gives its values their types.
    private bool? FollowUnknown(ExpressionSyntax result)
    {
        var value = VariableUse.Unwrap(result);
        Include(value);
        if (VariableUse.FindAssignment(value) is { } assignment)
        {
            Include(assignment);
            return null;
        }

        switch (value.Parent)
        {
            case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call } member
                when member.Expression == value && call.Expression == member:
                return Either(null, FollowUnknown(call));
            case MemberAccessExpressionSyntax or ElementAccessExpressionSyntax when IsReceiver(value):
                return FollowUnknown((ExpressionSyntax)value.Parent);
            case ArgumentSyntax argument:
                return FollowArgument(argument, value, isSpan: false, isUnknown: true);
            case ConditionalExpressionSyntax choice when choice.Condition != value:
                return FollowUnknown(choice);
            case SwitchExpressionArmSyntax { Parent: ExpressionSyntax match }:
                return FollowUnknown(match);
            // The call can return a pointer.
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PointerIndirectionExpression }:
            case BinaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.AddExpression or (int)SyntaxKind.SubtractExpression
            }:
                return FollowUnknown((ExpressionSyntax)value.Parent);
            case CastExpressionSyntax cast:
                return CanRefer(ReadType(cast)) || IsAddress(ReadType(cast)) ? FollowUnknown(cast) : false;
            case IsPatternExpressionSyntax or SwitchExpressionSyntax or SwitchStatementSyntax:
                if (!value.Parent.DescendantNodes().Any(static node => node is SingleVariableDesignationSyntax))
                {
                    return false;
                }
                Include(FindScope(value));
                return null;
            case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                if (FindLocalFunction(value.Parent) is not { } function || !CanRefer(function.Symbol.ReturnType))
                {
                    return false;
                }
                Include(FindFunction(function.Syntax));
                return null;
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.AddressOfExpression }:
            case EqualsValueClauseSyntax:
            case CommonForEachStatementSyntax:
            case AssignmentExpressionSyntax:
                Include(FindFunction(value));
                return null;
            default:
                return false;
        }
    }

    private bool? FollowMember(ExpressionSyntax member, ITypeSymbol? receiver, bool isVariable)
    {
        if (receiver is not null
            && member is ElementAccessExpressionSyntax
            && WritingMembers.InlineArrayElement(receiver) is not null)
        {
            // SpanConversion finds the writable span that a range over a variable makes.
            return ReadType(member) is { IsRefLikeType: true } slice
                ? isVariable && CanWrite(slice) ? false : FollowSpan(member)
                : isVariable ? false
                : FollowStorage(member, isVariable: false);
        }

        var result = FindResult(member);
        if (ValueExpressionInspector.IsUnbound(receiver)
            || _model.GetSymbolInfo(result, _cancellationToken).Symbol is not { } symbol)
        {
            return FollowUnknown(result);
        }
        // The part of a variable is followed on its own.
        return symbol is IFieldSymbol { ContainingType.IsValueType: true }
            ? isVariable ? false : FollowStorage(result, isVariable: false)
            : TakesReceiver(symbol) ? FollowResult(result, symbol)
            : false;
    }

    private bool? FollowSpanMember(ExpressionSyntax member, ITypeSymbol? receiver, bool isWritable, bool isHolder)
    {
        var result = FindResult(member);
        if (_model.GetSymbolInfo(result, _cancellationToken).Symbol is not { } symbol)
        {
            return FollowUnknown(result);
        }

        // A method of a writable span can write it, unless it is one that is known to read.
        var canWrite =
            isWritable
            && symbol is IMethodSymbol
            && !(receiver.IsSystemType("Span", arity: 1)
                && symbol.Name is "Slice" or "ToArray" or "ToString" or "CopyTo" or "TryCopyTo");
        return canWrite ? true : FollowResult(result, symbol, isHolder);
    }

    private bool? FollowArgument(
        ArgumentSyntax argument,
        ExpressionSyntax value,
        bool isSpan,
        bool isUnknown = false,
        bool isHolder = false)
    {
        // A tuple and a generated factory take a copy.
        if (argument.Parent is not BaseArgumentListSyntax { Parent: ExpressionSyntax call } list
            || call is ElementAccessExpressionSyntax { Expression: var array } && ReadType(array) is IArrayTypeSymbol
            || SpanConversion.FindContext(value, _model, _cancellationToken) is ArgumentSyntax)
        {
            return false;
        }

        Include(call);
        var receiver = (call as InvocationExpressionSyntax)?.Expression is MemberAccessExpressionSyntax method
            ? method.Expression
            : null;
        var called = ReadCalled(call);
        if (called.IsEmpty || UnboundValues.DecideReceiver(_model, call, _cancellationToken))
        {
            if (receiver is null || !FindRoots(receiver).Any(static root => root is ILocalSymbol))
            {
                return FollowUnknown(call);
            }
            // The local variable can be a holder.
            Include(FindScope(call));
            return null;
        }

        bool? isWritten = false;
        var types = _model.GetTypeInfo(value, _cancellationToken);
        var isUnbound = ValueExpressionInspector.IsUnbound(types.Type);
        foreach (var symbol in called)
        {
            var parameter = FindParameter(symbol);
            if (isSpan || parameter is not null && Takes(parameter))
            {
                isWritten = Either(isWritten, FollowResult(call, symbol, isHolder));
                if (parameter is { RefKind: not RefKind.Out } && IsOfLocalFunction(parameter))
                {
                    isWritten = Either(isWritten, FollowParameter(parameter.OriginalDefinition, isHolder));
                }
                if (receiver is not null
                    && ReadType(receiver) is var holder
                    && IsSpan(holder)
                    && symbol is IMethodSymbol storing
                    && (holder is ITypeParameterSymbol || WritingMembers.CanWriteReceiver(storing)))
                {
                    isWritten = Either(isWritten, FollowRoots(receiver, isHolder: true));
                }
            }
        }
        return isWritten;

        IParameterSymbol? FindParameter(ISymbol symbol)
        {
            var parameters = symbol is IMethodSymbol method ? method.Parameters : ((IPropertySymbol)symbol).Parameters;
            var index = list.Arguments.IndexOf(argument);
            return argument.NameColon is { Name.Identifier.ValueText: var name }
                ? parameters.FirstOrDefault(item => item.Name == name)
                : parameters.ElementAtOrDefault(Math.Min(index, parameters.Length - 1));
        }

        // C# passes a copy when it has to convert the value first.
        bool Takes(IParameterSymbol parameter)
            => isUnknown ? TakesReference(parameter) || CanRefer(parameter.Type)
                : isUnbound ? TakesReference(parameter)
                : parameter.RefKind != RefKind.None
                    && SymbolEqualityComparer.Default.Equals(types.Type, types.ConvertedType);
    }

    // Follows what a call or a property gives back, which can be the reference that it took.
    private bool? FollowResult(ExpressionSyntax result, ISymbol symbol, bool isHolder = false)
    {
        Include(result);
        var (kind, type, parameters) = symbol switch
        {
            IMethodSymbol { MethodKind: MethodKind.Constructor } method => (
                RefKind.None,
                method.ContainingType,
                method.Parameters),
            IMethodSymbol method => (method.RefKind, method.ReturnType, method.Parameters),
            IPropertySymbol property => (property.RefKind, property.Type, property.Parameters),
            IFieldSymbol field => (field.RefKind, field.Type, []),
            _ => (RefKind.None, null, [])
        };
        var isWritten =
            isHolder && IsSpan(type) ? FollowSpan(result, isHolder)
            : isHolder && (kind == RefKind.Ref || type is IPointerTypeSymbol) ? false
            : kind == RefKind.Ref ? FollowReference(result)
            : kind == RefKind.RefReadOnly ? FollowStorage(result, isVariable: false)
            : IsSpan(type) ? FollowSpan(result)
            : type is IPointerTypeSymbol ? FollowPointer(result)
            : false;
        if (result is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax
            && parameters.Any(static item => item.RefKind is RefKind.Ref or RefKind.Out && IsSpan(item.Type)))
        {
            foreach (var other in ReadArguments(result))
            {
                if (other.RefKindKeyword.RawKind is (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword
                    && IsSpan(ReadType(other.Expression)))
                {
                    isWritten = Either(isWritten, FollowTarget(other.Expression, isHolder));
                }
            }
        }
        return isWritten;
    }

    private bool? FollowRef(RefExpressionSyntax reference, bool isReadOnly)
    {
        Include(reference);
        switch (reference.Parent)
        {
            case ConditionalExpressionSyntax choice:
                return isReadOnly ? FollowStorage(choice, isVariable: false) : FollowReference(choice);
            case EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax local }:
                return FollowRefLocal(_model.GetDeclaredSymbol(local, _cancellationToken));
            case AssignmentExpressionSyntax assignment:
                return FollowRefLocal(_model.GetSymbolInfo(assignment.Left, _cancellationToken).Symbol);
            case ReturnStatementSyntax or ArrowExpressionClauseSyntax:
                return FollowReturn(reference.Parent);
            default:
                return true;
        }

        bool? FollowRefLocal(ISymbol? local)
            => local is ILocalSymbol { RefKind: not RefKind.None } ? FollowLocal(local) : true;
    }

    private bool? FollowAddress(PrefixUnaryExpressionSyntax address)
        => address.Parent is EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax pointer }
            ? FollowLocal(_model.GetDeclaredSymbol(pointer, _cancellationToken))
            : true;

    private bool? FollowLoop(CommonForEachStatementSyntax loop, bool isHolder = false)
    {
        Include(loop);
        return loop switch
        {
            ForEachVariableStatementSyntax { Variable: var parts } => FollowParts(parts, isHolder),
            ForEachStatementSyntax { Type: RefTypeSyntax { ReadOnlyKeyword.RawKind: 0 } } => !isHolder,
            _ => FollowLocal(_model.GetDeclaredSymbol((ForEachStatementSyntax)loop, _cancellationToken), isHolder)
        };
    }

    private bool? FollowPatterns(SyntaxNode test, bool isHolder)
    {
        bool? isWritten = false;
        foreach (var variable in test.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
        {
            if (variable.FirstAncestorOrSelf<SyntaxNode>(static node => node is PatternSyntax or ArgumentSyntax)
                    is PatternSyntax
                && _model.GetDeclaredSymbol(variable, _cancellationToken) is ILocalSymbol local
                && IsSpan(local.Type))
            {
                isWritten = Either(isWritten, FollowLocal(local, isHolder));
            }
        }
        return isWritten;
    }

    // Follows the local variable that gets a span, also when only a member of it does.
    private bool? FollowTarget(ExpressionSyntax target, bool isHolder)
    {
        if (target
            is TupleExpressionSyntax
                or DeclarationExpressionSyntax { Designation: ParenthesizedVariableDesignationSyntax })
        {
            return FollowParts(target, isHolder);
        }

        if (target is DeclarationExpressionSyntax declaration)
        {
            return declaration.Designation is SingleVariableDesignationSyntax variable
                ? FollowLocal(_model.GetDeclaredSymbol(variable, _cancellationToken), isHolder)
                : false;
        }
        return FollowRoots(target, isHolder);
    }

    private bool? FollowRoots(ExpressionSyntax part, bool isHolder)
    {
        bool? isWritten = false;
        foreach (var root in FindRoots(part))
        {
            isWritten = Either(isWritten, root is IDiscardSymbol ? false : FollowLocal(root, isHolder));
        }
        return isWritten;
    }

    // The variable that an expression such as 'holder.Inner.Items' is a part of. A ref conditional has two.
    private IEnumerable<ISymbol?> FindRoots(ExpressionSyntax part)
    {
        var place = SymbolExtensions.Unwrap(part);
        var symbol = _model.GetSymbolInfo(place, _cancellationToken).Symbol;
        return place switch
        {
            RefExpressionSyntax reference => FindRoots(reference.Expression),
            ConditionalExpressionSyntax choice => FindRoots(choice.WhenTrue).Concat(FindRoots(choice.WhenFalse)),
            MemberAccessExpressionSyntax member => FindRoots(member.Expression),
            ElementAccessExpressionSyntax element => FindRoots(element.Expression),
            // A method such as 'Append' can return a ref to the builder that it runs on, or to a ref argument.
            InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }
                when symbol is IMethodSymbol { RefKind: RefKind.Ref } method
                    && IsSpan(ReadType(member.Expression))
                    && method.Parameters.All(static item => item.RefKind != RefKind.Ref) =>
                FindRoots(member.Expression),
            _ => [symbol]
        };
    }

    // Follows the variables that get a span from a deconstruction.
    private bool? FollowParts(ExpressionSyntax target, bool isHolder)
    {
        bool? isWritten = false;
        foreach (var node in target.DescendantNodes())
        {
            var part = node switch
            {
                SingleVariableDesignationSyntax variable => _model.GetDeclaredSymbol(variable, _cancellationToken),
                IdentifierNameSyntax name => _model.GetSymbolInfo(name, _cancellationToken).Symbol,
                _ => null
            };
            if (IsSpan((part as ILocalSymbol)?.Type ?? (part as IParameterSymbol)?.Type))
            {
                isWritten = Either(isWritten, FollowLocal(part, isHolder));
            }
        }
        return isWritten;
    }

    // Follows what a local function returns to each of its calls. A lambda can go anywhere.
    private bool? FollowReturn(SyntaxNode result, bool isHolder = false)
    {
        if (FindLocalFunction(result) is not var (function, symbol))
        {
            return !isHolder;
        }
        // The call that gives the function the reference is followed where it stands.
        if (_called.Contains(symbol) || !(isHolder ? _holders : _locals).Add(symbol))
        {
            return false;
        }

        Include(function);
        return FollowCalls(symbol, isHolder, call => FollowResult(call, symbol, isHolder));
    }

    // Follows each call of a local function. A delegate of it can go anywhere.
    private bool? FollowCalls(ISymbol function, bool isHolder, Func<InvocationExpressionSyntax, bool?> follow)
    {
        bool? isWritten = false;
        foreach (var name in FindNames(function))
        {
            isWritten = Either(isWritten, name.Parent is InvocationExpressionSyntax call ? follow(call) : !isHolder);
        }
        return isWritten;
    }

    // Follows the parameter of a local function that gets the reference from a call.
    private bool? FollowParameter(IParameterSymbol parameter, bool isHolder)
    {
        // Code of the function that starts with the variable itself can return it to any call.
        if (!parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(item => item.Span.Contains(_place.Span)))
        {
            _called.Add(parameter.ContainingSymbol);
        }
        return FollowLocal(parameter, isHolder);
    }

    // Follows each use of a local variable, or of a parameter of a local function, that holds the reference. A holder
    // can also be the parameter of a lambda, whose caller is not followed.
    private bool? FollowLocal(ISymbol? symbol, bool isHolder = false)
    {
        var parameter = symbol as IParameterSymbol;
        if (symbol is null
            || symbol is not ILocalSymbol && (parameter is null || !isHolder && !IsOfLocalFunction(parameter)))
        {
            return !isHolder;
        }
        if (!(isHolder ? _holders : _locals).Add(symbol))
        {
            return false;
        }

        bool? isWritten = false;
        foreach (var declaration in symbol.DeclaringSyntaxReferences)
        {
            var syntax = declaration.GetSyntax(_cancellationToken);
            Include(syntax);
            // What a ref variable gets is also in the variable that it refers to.
            if (isHolder && syntax is VariableDeclaratorSyntax { Initializer.Value: RefExpressionSyntax alias })
            {
                isWritten = FollowRoots(alias, isHolder);
            }
        }

        var type = parameter?.Type ?? ((ILocalSymbol)symbol).Type;
        // A parameter gets the span itself, also by reference.
        var kind = symbol is ILocalSymbol local ? local.RefKind
            : CanRefer(type) ? RefKind.None
            : parameter!.RefKind;
        foreach (var name in FindNames(symbol))
        {
            if (isHolder
                && name.Parent is AssignmentExpressionSyntax { Right: RefExpressionSyntax other } assignment
                && assignment.Left == name)
            {
                isWritten = Either(isWritten, FollowRoots(other, isHolder));
            }
            isWritten = Either(
                isWritten,
                isHolder && IsSpan(type) ? FollowSpan(name, isHolder)
                    : kind is RefKind.RefReadOnly or RefKind.RefReadOnlyParameter
                        ? FollowStorage(name, isVariable: false)
                    : kind == RefKind.Ref ? FollowReference(name)
                    : type is IPointerTypeSymbol ? FollowPointer(name)
                    : IsSpan(type) ? FollowSpan(name)
                    : ValueExpressionInspector.IsUnbound(type) ? null
                    : false);
        }
        // FollowResult finds the spans that a call gives back, but no pointers.
        return parameter is { RefKind: RefKind.Ref or RefKind.Out, ContainingSymbol: var function }
            && !(IsSpan(type) && _called.Contains(function))
                ? Either(isWritten, FollowCalls(function, isHolder, FollowArgumentOf))
                : isWritten;

        // C# code with an error can leave out the argument.
        bool? FollowArgumentOf(InvocationExpressionSyntax call)
        {
            var arguments = call.ArgumentList.Arguments;
            var argument =
                arguments.FirstOrDefault(item => item.NameColon?.Name.Identifier.ValueText == parameter!.Name)
                ?? arguments.ElementAtOrDefault(parameter!.Ordinal);
            return argument is null ? false : FollowTarget(argument.Expression, isHolder);
        }
    }

    // The name of a generic local function can have type arguments, and means the function with these. C# gives only a
    // candidate while an argument has no type yet.
    private IEnumerable<SimpleNameSyntax> FindNames(ISymbol symbol)
        => FindFunction(_code!)
            .DescendantNodes()
            .OfType<SimpleNameSyntax>()
            .Where(name =>
                name.Identifier.ValueText == symbol.Name
                && _model.GetSymbolInfo(name, _cancellationToken) is var info
                && SymbolEqualityComparer.Default.Equals(
                    (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())?.OriginalDefinition,
                    symbol)
            );

    private bool? FollowPointer(ExpressionSyntax address)
    {
        var pointer = VariableUse.Unwrap(address);
        Include(pointer);
        // Any other use can give the pointer to code that writes.
        return pointer.Parent switch
        {
            // A sum of a pointer and a number is a pointer, and a comparison or a difference of two is not.
            // The sum has no type while the pointer comes from a call that C# cannot bind yet.
            BinaryExpressionSyntax sum => ReadType(sum) is IPointerTypeSymbol ? FollowPointer(sum)
                : ValueExpressionInspector.IsUnbound(ReadType(sum)) ? FollowUnknown(sum)
                : false,
            CastExpressionSyntax cast when ReadType(cast) is IPointerTypeSymbol => FollowPointer(cast),
            ReturnStatementSyntax or ArrowExpressionClauseSyntax => FollowReturn(pointer.Parent),
            PostfixUnaryExpressionSyntax or PrefixUnaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression
            } => FollowPointer((ExpressionSyntax)pointer.Parent),
            ExpressionStatementSyntax or ForStatementSyntax => false,
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax local } => FollowLocal(
                _model.GetDeclaredSymbol(local, _cancellationToken)),
            AssignmentExpressionSyntax { Left: IdentifierNameSyntax target } assignment => Either(
                FollowLocal(_model.GetSymbolInfo(target, _cancellationToken).Symbol),
                FollowPointer(assignment)),
            PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PointerIndirectionExpression } target =>
                FollowReference(target),
            ElementAccessExpressionSyntax element when element.Expression == pointer => FollowReference(element),
            MemberAccessExpressionSyntax { Parent: not InvocationExpressionSyntax } member => FollowReference(member),
            MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax call }
                when _model.GetSymbolInfo(call, _cancellationToken).Symbol is IMethodSymbol method
                    && !WritingMembers.CanWriteReceiver(method) => TakesReceiver(method)
                    ? FollowResult(call, method)
                    : false,
            _ => true
        };
    }

    // The methods that a call can mean, or the indexers.
    private ImmutableArray<ISymbol> ReadCalled(ExpressionSyntax call)
    {
        var info = _model.GetSymbolInfo(call, _cancellationToken);
        var symbols =
            info.Symbol is { } bound ? [bound]
            : !info.CandidateSymbols.IsEmpty ? info.CandidateSymbols
            : call switch
            {
                InvocationExpressionSyntax invocation => _model.GetMemberGroup(
                    invocation.Expression,
                    _cancellationToken),
                ElementAccessExpressionSyntax element => ImmutableArray<ISymbol>.CastUp(
                    _model.GetIndexerGroup(element.Expression, _cancellationToken)),
                _ => []
            };
        return [.. symbols.Where(static symbol => symbol is IMethodSymbol or IPropertySymbol)];
    }

    private ITypeSymbol? ReadType(ExpressionSyntax expression)
        => _model.GetTypeInfo(expression, _cancellationToken).Type;

    // The local function that the code returns from. There is none when a lambda or a method does.
    private (LocalFunctionStatementSyntax Syntax, IMethodSymbol Symbol)? FindLocalFunction(SyntaxNode result)
        => result.Ancestors()
                .FirstOrDefault(static node =>
                    node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax
                ) is LocalFunctionStatementSyntax function
            && _model.GetDeclaredSymbol(function, _cancellationToken) is IMethodSymbol symbol
                ? (function, symbol)
                : null;

    // Widens the code that the reference passes through, so that it contains the node.
    private void Include(SyntaxNode node)
        => _code = _code is null
            ? node
            : _code.AncestorsAndSelf().FirstOrDefault(code => code.Span.Contains(node.Span)) ?? _code;

    // The code that can use a variable of the expression: the expression itself, or the block of a statement around it.
    private static SyntaxNode FindScope(ExpressionSyntax value)
        => value.FirstAncestorOrSelf<StatementSyntax>() is null or ReturnStatementSyntax
            ? value.Parent!
            : FindFunction(value);

    // The body of the lambda, local function or method around the code. A variable can only be used in it.
    private static SyntaxNode FindFunction(SyntaxNode code)
    {
        var body = code;
        while (body.Parent
            is not (null
                or AnonymousFunctionExpressionSyntax
                or LocalFunctionStatementSyntax
                or MemberDeclarationSyntax))
        {
            body = body.Parent;
        }
        return body;
    }

    private static ExpressionSyntax FindResult(ExpressionSyntax member)
        => member.Parent is InvocationExpressionSyntax call && call.Expression == member ? call : member;

    private static SeparatedSyntaxList<ArgumentSyntax> ReadArguments(ExpressionSyntax call)
        => call switch
        {
            InvocationExpressionSyntax invocation => invocation.ArgumentList.Arguments,
            BaseObjectCreationExpressionSyntax { ArgumentList: { } list } => list.Arguments,
            _ => default
        };

    private static bool IsReceiver(ExpressionSyntax value)
        => value.Parent switch
        {
            MemberAccessExpressionSyntax member => member.Expression == value,
            ElementAccessExpressionSyntax element => element.Expression == value,
            _ => false
        };

    // A type parameter that allows a ref struct does not turn a variable into one.
    private static bool TakesReference(IParameterSymbol parameter)
        => parameter is { RefKind: not RefKind.None } or { Type.IsRefLikeType: true };

    private static bool IsOfLocalFunction(IParameterSymbol parameter)
        => parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.LocalFunction };

    // The language converts an inline array to a span of its own storage. An operator can take a copy.
    private static bool TakesOperand(IMethodSymbol? converter)
        => converter is null || TakesReference(converter.Parameters[0]);

    // C# lets a member of a struct give a reference to the struct only with this attribute.
    private static bool HasUnscopedReference(ISymbol member)
        => member
            .GetAttributes()
            .Any(static attribute => attribute.AttributeClass?.Name == "UnscopedRefAttribute");

    private static bool IsSpan(ITypeSymbol? type)
        => type is { IsRefLikeType: true } or ITypeParameterSymbol { AllowsRefLikeType: true };

    // Whether a value of the type can refer to a variable without a ref.
    private static bool CanRefer(ITypeSymbol? type) => IsSpan(type) || type is IPointerTypeSymbol;

    // Whether C# converts a pointer to the type and back.
    private static bool IsAddress(ITypeSymbol? type)
        => type?.SpecialType
            is SpecialType.System_IntPtr
                or SpecialType.System_UIntPtr
                or SpecialType.System_Int64
                or SpecialType.System_UInt64;

    // Whether the ref struct can write what it refers to, as a Span<T> can and a ReadOnlySpan<T> cannot.
    private static bool CanWrite(ITypeSymbol type)
    {
        // The members of two ref structs can return each other.
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        return Holds(type);

        bool Holds(ITypeSymbol part)
            => part.IsSystemType("Span", arity: 1)
            || IsSpan(part)
                && !part.IsSystemType("ReadOnlySpan", arity: 1)
                && seen.Add(part.OriginalDefinition)
                && part.GetMembers().Any(HoldsReference);

        bool HoldsReference(ISymbol member)
            => member switch
            {
                { IsStatic: true } => false,
                IFieldSymbol field => field.RefKind == RefKind.Ref || Holds(field.Type),
                IPropertySymbol property => property.RefKind == RefKind.Ref || Holds(property.Type),
                IMethodSymbol { MethodKind: MethodKind.Ordinary } method =>
                    method.RefKind == RefKind.Ref || Holds(method.ReturnType),
                _ => false
            };
    }

    // One write is enough, and an unknown answer is more than none.
    private static bool? Either(bool? first, bool? second)
        => first == true || second == true ? true
        : first is null || second is null ? null
        : false;
}
