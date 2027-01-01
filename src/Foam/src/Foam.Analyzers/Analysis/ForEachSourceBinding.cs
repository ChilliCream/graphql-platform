using Foam.Analyzers.Helpers;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Reads the types of loop items, projected values and pattern variables that depend on the value of a step, and the
/// answers of methods, against the current method and without retaining symbols in analyzed plans.
/// </summary>
internal sealed class ForEachSourceBinding(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    private readonly INamedTypeSymbol? _owner = model.GetDeclaredSymbol(method, cancellationToken)?.ContainingType;

    /// <summary>
    /// Reads the item of a loop. It has a name for the code that runs, unless only lowering can compute it, and a type
    /// only when that type is certain. The type is declared when it follows from declared types alone.
    /// </summary>
    public (string? Name, FlowTypeInfo? Type, bool IsDeclared)? ReadItem(TextSpan source, FlowState state)
    {
        if (FindSource(source) is not ExpressionSyntax expression)
        {
            return null;
        }

        var item = ReadItem(model, method, expression, name => FindSlot(name, state)?.Type, cancellationToken);
        var (certainSource, isDeclared) = ReadCertainType(expression, state);
        return (
            item is null ? null : GeneratedTypeNames.For(model.Compilation).Format(item),
            FlowTypeInspector.Read(model.Compilation, ReadItem(model.Compilation, method, certainSource), _owner),
            isDeclared);
    }

    /// <summary>
    /// Reads the type of a projected value or of a pattern variable. A check counts only for a value with a known type,
    /// so there is none when C# can still give the value another type. The type is declared when it follows from
    /// declared types alone.
    /// </summary>
    public (FlowTypeInfo? Type, bool IsDeclared) ReadValue(TextSpan source, FlowState state)
    {
        var (type, isDeclared) = ReadCertainType(FindSource(source), state);
        return (FlowTypeInspector.Read(model.Compilation, type, _owner), isDeclared);
    }

    public bool IsNullComparison(TextSpan source, FlowState state)
    {
        if (FindSource(source) is not BinaryExpressionSyntax authored)
        {
            return false;
        }

        var (linked, value) =
            BindLinked(authored, static value => value, state, static slot => slot.CertainType) ?? (model, authored);
        return !UnboundValues.IsUncertain(linked, value, cancellationToken)
            && OperationBinding.Read(linked, value, cancellationToken)
                is IBinaryOperation
            {
                Type.SpecialType: SpecialType.System_Boolean,
                OperatorMethod: null or { IsImplicitlyDeclared: true, ContainingType.IsRecord: true }
            } comparison
            && IsStandardOperand(comparison.LeftOperand)
            && IsStandardOperand(comparison.RightOperand);

        static bool IsStandardOperand(IOperation operand)
            => operand.Type?.TypeKind != TypeKind.Dynamic
            && (
                operand is not IConversionOperation conversion
                || conversion.Conversion is { Exists: true, IsUserDefined: false }
                    && IsStandardOperand(conversion.Operand));
    }

    public bool CoversNonNullValues(TextSpan subject, TextSpan type, FlowState state)
    {
        // A type-shaped name in a pattern can bind to a constant instead of a type.
        if (model.Compilation is not CSharpCompilation compilation
            || FindSource(type) is not TypeSyntax syntax
            || model.GetSymbolInfo(syntax, cancellationToken).Symbol is not ITypeSymbol target
            || target.TypeKind == TypeKind.Dynamic
            || ValueExpressionInspector.IsUnbound(target)
            || ValueExpressionInspector.HasUnboundPart(target)
            || ReadCertainType(FindSource(subject), state).Type is not { TypeKind: not TypeKind.Dynamic } source)
        {
            return false;
        }

        if (source is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            source = nullable.TypeArguments[0];
        }

        return compilation.ClassifyConversion(source, target) is { IsImplicit: true } conversion
            && (conversion.IsIdentity || conversion.IsReference || conversion.IsBoxing);
    }

    /// <summary>
    /// Reads what the answer <c>true</c> of a method proves about the variables that the call passes. It proves nothing
    /// when C# can still select another method.
    /// </summary>
    public List<AnswerProof>? ReadAnswer(TextSpan source, FlowState state)
    {
        if (FindSource(source) is not InvocationExpressionSyntax authored || _owner is null)
        {
            return null;
        }

        var (linked, value) =
            BindLinked(authored, static value => value, state, static slot => slot.CertainType) ?? (model, authored);
        var call = (InvocationExpressionSyntax)value;
        if (OperationBinding.Read(linked, call, cancellationToken) is not IInvocationOperation bound
            || AnswerProofInspector.IsUncertainCall(linked, call, cancellationToken))
        {
            return null;
        }

        var symbols = KnownTypeSymbols.GetOrCreate(model.Compilation);
        var values = new ValueExpressionInspector(
            model,
            symbols,
            method.SpanStart,
            static _ => false,
            cancellationToken);
        List<AnswerProof>? proofs = null;
        foreach (
            var (argument, fact, scopes, _) in AnswerProofInspector.ReadCall(bound, symbols, model.Compilation, _owner))
        {
            if (FindAuthored(argument) is { } variable
                && state.Lookup(values.FindReference(variable)) is { } subject)
            {
                var read = ValueExpressionInspector.UnwrapRead(variable).Span;
                var span = new TextSpan(read.Start - method.SpanStart, read.Length);
                (proofs ??= []).Add(
                    new(subject, fact, When: true, authored.ToString())
                    {
                        MethodCall = new(source, span, fact),
                        PrivateScopes = scopes
                    });
            }
        }
        return proofs;

        // The linked call differs from the authored one only in its variables. The operation of an argument can have the
        // syntax of the value in it.
        ExpressionSyntax? FindAuthored(SyntaxNode argument)
        {
            var index = call.ArgumentList.Arguments.IndexOf(item => item.Span.Contains(argument.Span));
            var expression =
                index >= 0 ? authored.ArgumentList.Arguments[index].Expression
                : (call.Expression as MemberAccessExpressionSyntax)?.Expression.Span.Contains(argument.Span) == true
                    ? ((MemberAccessExpressionSyntax)authored.Expression).Expression
                : null;
            while (expression is not null
                && ValueExpressionInspector.UnwrapRead(expression) is CastExpressionSyntax cast)
            {
                expression = cast.Expression;
            }
            return expression;
        }
    }

    private (ITypeSymbol? Type, bool IsDeclared) ReadCertainType(SyntaxNode? source, FlowState state)
    {
        return Read(static slot => slot.HasDeclaredType ? slot.CertainType : null) is { } declared
            ? (declared, true)
            : (Read(static slot => slot.CertainType), false);

        ITypeSymbol? Read(Func<FlowValue, string?> readSlot)
            => source switch
            {
                ExpressionSyntax expression => ReadCertainType(expression, state, readSlot),
                SingleVariableDesignationSyntax variable => ReadCertainType(variable, state, readSlot),
                _ => null
            };
    }

    private ITypeSymbol? ReadCertainType(
        ExpressionSyntax expression,
        FlowState state,
        Func<FlowValue, string?> readSlot)
        => BindLinked(expression, static value => value, state, readSlot) is var (linked, value)
            ? FindCertainType(linked, value, linked.GetTypeInfo(value, cancellationToken).Type)
            : null;

    // C# gives a pattern variable of a switch arm the same type in an 'is' expression.
    private ITypeSymbol? ReadCertainType(
        SingleVariableDesignationSyntax variable,
        FlowState state,
        Func<FlowValue, string?> readSlot)
    {
        if (FindMatch(variable) is not var (value, pattern)
            || BindLinked(
                value,
                probe => SyntaxFactory.IsPatternExpression(SyntaxFactory.ParenthesizedExpression(probe), pattern),
                state,
                readSlot)
                is not var (linked, test))
        {
            return null;
        }

        var index = ReadVariables(pattern).IndexOf(variable);
        var copy = ReadVariables(((IsPatternExpressionSyntax)test).Pattern)[index];
        return linked.GetDeclaredSymbol(copy, cancellationToken) is ILocalSymbol local
            ? FindCertainType(linked, copy, PatternVariableTypes.Read(linked, copy, local.Type, cancellationToken))
            : null;

        static List<SingleVariableDesignationSyntax> ReadVariables(PatternSyntax pattern)
            => [.. pattern.DescendantNodes().OfType<SingleVariableDesignationSyntax>()];
    }

    private ITypeSymbol? FindCertainType(SemanticModel linked, SyntaxNode value, ITypeSymbol? type)
        => ValueExpressionInspector.IsUnbound(type)
        || ValueExpressionInspector.HasUnboundPart(type!)
        || UnboundValues.IsUncertain(linked, value, cancellationToken)
            ? null
            : type;

    // The expression is bound once with the types of the plan. A variable without a type stays as it is written, so it
    // makes the type uncertain. So does a step, which gets its factory and its interface later.
    private (SemanticModel Linked, ExpressionSyntax Value)? BindLinked(
        ExpressionSyntax expression,
        Func<ExpressionSyntax, ExpressionSyntax> complete,
        FlowState state,
        Func<FlowValue, string?> readSlot)
    {
        if (ReplaceSlots(
                model,
                expression,
                name => FindSlot(name, state) is { } slot ? readSlot(slot) : null,
                cancellationToken)
            is not { } probe)
        {
            return null;
        }

        var statement = SyntaxFactory.ExpressionStatement(complete(probe));
        return model.TryGetSpeculativeSemanticModel(expression.SpanStart, statement, out var linked)
            ? (linked, statement.Expression)
            : null;
    }

    /// <summary>
    /// Finds the value that the pattern matches which declares the variable, or returns <c>null</c> for an
    /// <c>out</c> variable.
    /// </summary>
    public static (ExpressionSyntax Value, PatternSyntax Pattern)? FindMatch(SingleVariableDesignationSyntax variable)
        => variable.Ancestors().OfType<PatternSyntax>().LastOrDefault() switch
        {
            { Parent: IsPatternExpressionSyntax match } pattern => (match.Expression, pattern),
            { Parent: SwitchExpressionArmSyntax { Parent: SwitchExpressionSyntax match } } pattern => (
                match.GoverningExpression,
                pattern),
            _ => null
        };

    private SyntaxNode? FindSource(TextSpan source)
    {
        var span = new TextSpan(method.SpanStart + source.Start, source.Length);
        return method.FindNode(span, getInnermostNodeForTie: true) is { } node && node.Span == span ? node : null;
    }

    private FlowValue? FindSlot(IdentifierNameSyntax name, FlowState state)
        => VariableReferences.Find(model, name, cancellationToken) is { } reference
            ? state.Lookup(new(name.Identifier.ValueText, reference.Declaration - method.SpanStart))
            : null;

    public static bool ReadsSlot(SemanticModel model, ExpressionSyntax expression, CancellationToken cancellationToken)
        => Names(expression).Any(name => IsExternalSlot(model, name, expression.Span, cancellationToken));

    public static ITypeSymbol? ReadItem(
        SemanticModel model,
        MethodDeclarationSyntax method,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
        => ReadItem(model.Compilation, method, Bind(model, expression, lookup, cancellationToken));

    private static ITypeSymbol? ReadItem(Compilation compilation, MethodDeclarationSyntax method, ITypeSymbol? source)
        => ForEachTypes.ElementType(compilation, source) is { } item
        && GeneratedTypeNames.For(compilation).FindUnavailable(item) is null
        && CanWrite(compilation, item, method)
            ? item
            : null;

    public static ITypeSymbol? Bind(
        SemanticModel model,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
        => ReplaceSlots(model, expression, lookup, cancellationToken) is { } probe
            ? model
                .GetSpeculativeTypeInfo(expression.SpanStart, probe, SpeculativeBindingOption.BindAsExpression)
                .Type
            : null;

    // Puts a value of the planned type in place of each variable, or returns null when no variable has one.
    private static ExpressionSyntax? ReplaceSlots(
        SemanticModel model,
        ExpressionSyntax expression,
        Func<IdentifierNameSyntax, string?> lookup,
        CancellationToken cancellationToken)
    {
        Dictionary<SyntaxNode, Func<SyntaxNode, SyntaxNode>>? replacements = null;
        foreach (var name in Names(expression))
        {
            if (IsExternalSlot(model, name, expression.Span, cancellationToken) && lookup(name) is { } type)
            {
                (replacements ??= []).Add(name, _ => TypedPlaceholder.Create(type));
                // A tuple element or an anonymous member takes its name from the variable.
                var use = OperandInspector.ReadUseFlags(name);
                if ((use & ConditionUseFlags.TupleElement) != 0)
                {
                    replacements.Add(
                        name.Parent!,
                        node => ((ArgumentSyntax)node).WithNameColon(SyntaxFactory.NameColon(name.WithoutTrivia())));
                }
                else if ((use & ConditionUseFlags.AnonymousMember) != 0)
                {
                    replacements.Add(
                        name.Parent!,
                        node =>
                            ((AnonymousObjectMemberDeclaratorSyntax)node).WithNameEquals(
                                SyntaxFactory.NameEquals(name.WithoutTrivia())));
                }
            }
        }

        return replacements is null
            ? null
            : expression.ReplaceNodes(replacements.Keys, (original, node) => replacements[original](node));
    }

    private static IEnumerable<IdentifierNameSyntax> Names(ExpressionSyntax expression)
        => expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>().Where(ProjectionNames.IsUnqualifiedName);

    private static bool IsExternalSlot(
        SemanticModel model,
        IdentifierNameSyntax name,
        TextSpan expression,
        CancellationToken cancellationToken)
        => model.GetSymbolInfo(name, cancellationToken).Symbol is { } symbol
        && symbol is IParameterSymbol or IRangeVariableSymbol or ILocalSymbol
        && !IsDeclaredIn(symbol, expression);

    private static bool IsDeclaredIn(ISymbol symbol, TextSpan expression)
        => symbol.DeclaringSyntaxReferences.Any(reference => expression.Contains(reference.Span));

    internal static bool CanWrite(Compilation compilation, ITypeSymbol type, MethodDeclarationSyntax method)
        => (type.TypeKind != TypeKind.Error || type.IsGeneratedUnion(KnownTypeSymbols.GetOrCreate(compilation)))
        && type switch
        {
            ITypeParameterSymbol parameter => parameter.ContainingSymbol.DeclaringSyntaxReferences.Any(reference =>
                reference.SyntaxTree == method.SyntaxTree && reference.Span.Contains(method.Span)
            ),
            INamedTypeSymbol named => named.TypeArguments.All(argument => CanWrite(compilation, argument, method))
                && (named.ContainingType is null || CanWrite(compilation, named.ContainingType, method)),
            IArrayTypeSymbol array => CanWrite(compilation, array.ElementType, method),
            IPointerTypeSymbol pointer => CanWrite(compilation, pointer.PointedAtType, method),
            _ => true
        };

    public static ForEachSourceBinding? Create(
        Compilation compilation,
        PlanNodeSourceInfo source,
        CancellationToken cancellationToken)
    {
        var tree = PlanNodeSemanticInspector.FindUniqueTree(compilation, source.OriginalPath ?? source.Path);
        var span = new TextSpan(source.Start, source.Method.Length);
        if (tree is null
            || span.End > tree.Length
            || tree.GetRoot(cancellationToken).FindNode(span, getInnermostNodeForTie: true)
                is not MethodDeclarationSyntax method
            || method.Span != span
            || method.ToString() != source.Method)
        {
            return null;
        }

        return new(compilation.GetSemanticModel(tree), method, cancellationToken);
    }
}
