using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Decides which uses of a variable write it, for the check of copied expressions and for the facts of a value.
/// </summary>
internal sealed class VariableWrites(
    SemanticModel model,
    MethodDeclarationSyntax method,
    CancellationToken cancellationToken)
{
    private HashSet<string>? _refExtensions;
    private List<(IdentifierNameSyntax Name, List<VariableUse> Uses)>? _variables;

    /// <summary>
    /// The names in the method that a surrounding expression assigns or runs a member on.
    /// </summary>
    public IReadOnlyList<(IdentifierNameSyntax Name, List<VariableUse> Uses)> Variables
        => _variables ??= ReadVariables();

    /// <summary>
    /// Whether the use writes a variable of the type.
    /// </summary>
    /// <param name="use">The use of the variable.</param>
    /// <param name="type">The type of the variable.</param>
    /// <param name="link">
    /// Binds the code of the use with the types of the plan. The authored code decides without it.
    /// </param>
    public bool IsWrite(
        VariableUse use,
        ITypeSymbol type,
        Func<VariableUse, (SemanticModel Model, SyntaxNode Node)?>? link = null)
    {
        if (use.Path.Length == 0)
        {
            return true;
        }
        if (use.Member == VariableUse.Reference)
        {
            return WritesReference(use, type, link);
        }
        if (type is not ({ IsValueType: true } or ITypeParameterSymbol { IsReferenceType: false }))
        {
            return false;
        }

        var receivers = WritingMembers.FindReceivers(type, use.Path);
        return use.IsAssignment ? receivers.Count > 0 : receivers.Any(receiver => CanWrite(use, receiver, link));
    }

    private bool CanWrite(
        VariableUse use,
        ITypeSymbol receiver,
        Func<VariableUse, (SemanticModel Model, SyntaxNode Node)?>? link)
    {
        var canWrite = WritingMembers.Declares(receiver, use.Member);
        if (!canWrite && !NamesRefExtension(use))
        {
            return false;
        }

        var (bound, node) = (model, use.Node);
        if (link is not null)
        {
            if (link(use) is not { } linked)
            {
                return true;
            }
            (bound, node) = linked;
        }
        if (!canWrite && HidesExtension(receiver, use.Member, node, bound))
        {
            return false;
        }

        // Another overload or an extension can have the name of the member that writes.
        return node switch
        {
            // A slice of an inline array is a span.
            BracketedArgumentListSyntax { Parent: ExpressionSyntax slice } when use.Member == VariableUse.Span =>
                bound.GetTypeInfo(slice, cancellationToken).Type is var type
                && (ValueExpressionInspector.IsUnbound(type) || type.IsSystemType("Span", arity: 1)),
            // A loop with a ref variable takes a span without a conversion.
            ExpressionSyntax place
                when use.Member == VariableUse.Span && use.Node.Parent is not ForEachStatementSyntax =>
                SpanConversion.Converts(place, bound, cancellationToken) != false,
            InvocationExpressionSyntax or MemberAccessExpressionSyntax or ElementAccessExpressionSyntax => Find(
                (ExpressionSyntax)node) switch
            {
                null => true,
                IMethodSymbol called => WritingMembers.CanWriteReceiver(called),
                IPropertySymbol { GetMethod: { } getter } => WritingMembers.CanWriteReceiver(getter),
                _ => canWrite
            },
            QueryClauseSyntax clause => bound.GetQueryClauseInfo(clause, cancellationToken).CastInfo.Symbol
                is IMethodSymbol called
                ? WritingMembers.CanWriteReceiver(called)
                : CanRun("Cast", parameters: 0, arity: 1),
            EqualsValueClauseSyntax => CanRun("GetPinnableReference", parameters: 0),
            // A pattern reads the value of a nullable through a copy.
            _ when receiver.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T => false,
            BracketedArgumentListSyntax { Parent: { } access } => OperationBinding.Read(
                bound,
                access,
                cancellationToken) switch
            {
                IImplicitIndexerReferenceOperation { LengthSymbol: IPropertySymbol { GetMethod: { } length } } =>
                    WritingMembers.CanWriteReceiver(length),
                null or IInvalidOperation => WritingMembers.InlineArrayElement(receiver) is null,
                _ => false
            },
            // A property pattern names the member without its receiver.
            IdentifierNameSyntax property when !canWrite => Find(property) is null or IPropertySymbol,
            PositionalPatternClauseSyntax { Parent: { } pattern } positional => CanDeconstruct(
                pattern,
                positional.Subpatterns.Count),
            ParenthesizedVariableDesignationSyntax positional => CanDeconstruct(positional, positional.Variables.Count),
            _ => canWrite
        };

        // C# takes the elements of a tuple without a method.
        bool CanDeconstruct(SyntaxNode pattern, int count)
            => !receiver.IsTupleType
            && (
                OperationBinding.Read(bound, pattern, cancellationToken)
                    is IRecursivePatternOperation { DeconstructSymbol: { } called }
                    ? called is IMethodSymbol method && WritingMembers.CanWriteReceiver(method)
                    : CanRun("Deconstruct", count));

        // A method of the struct that takes the arguments wins over an extension. C# passes over one whose constraints
        // the type argument does not meet, and over a Deconstruct that has other parameters than out.
        bool CanRun(string name, int parameters, int arity = 0)
        {
            var methods = receiver
                .GetMembers(name)
                .OfType<IMethodSymbol>()
                .Where(method =>
                    !method.IsStatic
                    && method.Parameters.Length >= parameters
                    && method.Parameters.Skip(parameters).All(static item => item.IsOptional || item.IsParams)
                    && method.Arity == arity
                    && bound.IsAccessible(node.SpanStart, method)
                )
                .ToList();
            return methods.Any(WritingMembers.CanWriteReceiver)
                || NamesRefExtension(use) && !methods.Any(method => TakesCall(method, parameters));
        }

        static bool TakesCall(IMethodSymbol method, int parameters)
            => method.Parameters.Take(parameters).All(static item => item.RefKind == RefKind.Out)
            && method.TypeParameters.All(static type =>
                type
                    is
                {
                    HasReferenceTypeConstraint: false,
                    HasValueTypeConstraint: false,
                    HasConstructorConstraint: false,
                    ConstraintTypes.IsEmpty: true
                }
            );

        ISymbol? Find(ExpressionSyntax access) => bound.GetSymbolInfo(access, cancellationToken).Symbol;
    }

    private bool WritesReference(
        VariableUse use,
        ITypeSymbol type,
        Func<VariableUse, (SemanticModel Model, SyntaxNode Node)?>? link)
    {
        var place = (ExpressionSyntax)use.Node;
        if (WritingMembers.FindStorage(type, use.Path) is not { } storage || !CanTakeReceiver(storage, place))
        {
            return false;
        }

        var (bound, node) = link?.Invoke(use) ?? (model, place);
        return FollowReference((ExpressionSyntax)node, bound) ?? VariableUse.IsStoredByCall(place);
    }

    private bool? FollowReference(ExpressionSyntax place, SemanticModel bound)
        => ReferenceFlow.Writes(
            place,
            bound,
            (use, type) => IsWrite(use, type, item => (bound, item.Node)),
            cancellationToken);

    // Only an extension, or a member that the type declares for it, gives a reference to the value that it runs on.
    private static bool CanTakeReceiver(ITypeSymbol type, ExpressionSyntax place)
        => place.Parent switch
        {
            MemberAccessExpressionSyntax member when member.Expression == place => !type.IsReferenceType
                && type.GetMembers(member.Name.Identifier.ValueText) is var members
                && (members.IsEmpty || members.Any(ReferenceFlow.TakesReceiver)),
            ElementAccessExpressionSyntax element when element.Expression == place => !type.IsReferenceType,
            _ => true
        };

    /// <summary>
    /// The writes that a use makes when the type of the variable is known only after linking.
    /// </summary>
    public IEnumerable<ValueWrite> Defer(ValueReference value, VariableUse use)
    {
        if (use.Member != VariableUse.Reference)
        {
            yield return new(value, use.Path) { WritesAnyValueType = use.IsAssignment || NamesRefExtension(use) };
            yield break;
        }

        var place = (ExpressionSyntax)use.Node;
        if (use.Path == VariableUse.Reference && FindSameVariable(place) is { } same)
        {
            var uses = VariableUse.Read(
                same,
                model,
                includeGuesses: false,
                cancellationToken,
                includeReferences: false);
            foreach (var part in uses ?? [])
            {
                yield return part.Path.Length == 0
                    ? new(value)
                    : new(value, part.Path) { WritesAnyValueType = part.IsAssignment || NamesRefExtension(part) };
            }
        }
        if (FollowReference(place, model) ?? VariableUse.IsStoredByCall(place))
        {
            yield return new(value, use.Path) { WritesAnyValueType = true };
        }
    }

    // Unsafe.AsRef gives the variable that it takes.
    private ExpressionSyntax? FindSameVariable(ExpressionSyntax place)
        => place.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call }
            && model.GetSymbolInfo(call, cancellationToken) is var info
            && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
                is IMethodSymbol { Name: "AsRef", ContainingType: { Name: "Unsafe" } declaring }
            && declaring.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices"
                ? call
                : null;

    private bool NamesRefExtension(VariableUse use)
        => (_refExtensions ??= RefExtensionNames.InScope(model, method, cancellationToken)).Contains(use.Member);

    // An ordinary field or property wins over an extension, and so does the element of an inline array. An ordinary
    // method or indexer wins only when it accepts the arguments.
    private bool HidesExtension(ITypeSymbol type, string member, SyntaxNode node, SemanticModel bound)
        => member == VariableUse.Indexer
            ? WritingMembers.InlineArrayElement(type) is not null
                && node is ElementAccessExpressionSyntax { ArgumentList.Arguments: { Count: 1 } arguments }
                && bound.GetTypeInfo(arguments[0].Expression, cancellationToken).Type
                    is { TypeKind: not TypeKind.Error } index
                && (
                    bound
                        .ClassifyConversion(
                            arguments[0].Expression,
                            model.Compilation.GetSpecialType(SpecialType.System_Int32))
                        .IsImplicit
                    || index.IsSystemType("Index")
                    || index.IsSystemType("Range"))
        : node is BracketedArgumentListSyntax ? DeclaresLength(type, node, bound)
        : DeclaresValue(type, member, node, bound);

    // C# takes the length from an int property that the code can read, and passes over any other member of the name,
    // also over a property that returns a ref.
    private static bool DeclaresLength(ITypeSymbol type, SyntaxNode use, SemanticModel bound)
        => type.GetMembers()
            .Any(symbol =>
                symbol
                    is IPropertySymbol
                {
                    Name: "Length" or "Count",
                    IsStatic: false,
                    RefKind: RefKind.None,
                    Type.SpecialType: SpecialType.System_Int32,
                    GetMethod: { } getter
                }
                && bound.IsAccessible(use.SpanStart, getter)
            );

    // C# passes over a member that the code cannot access.
    private static bool DeclaresValue(ITypeSymbol type, string name, SyntaxNode use, SemanticModel bound)
        => type.GetMembers(name)
            .Any(symbol => symbol is IFieldSymbol or IPropertySymbol && bound.IsAccessible(use.SpanStart, symbol));

    private List<(IdentifierNameSyntax Name, List<VariableUse> Uses)> ReadVariables()
    {
        var variables = new List<(IdentifierNameSyntax Name, List<VariableUse> Uses)>();
        foreach (var name in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (VariableReferences.IsVariableName(name)
                && VariableUse.Read(name, model, includeGuesses: true, cancellationToken) is { } uses)
            {
                variables.Add((name, uses));
            }
        }
        return variables;
    }
}
