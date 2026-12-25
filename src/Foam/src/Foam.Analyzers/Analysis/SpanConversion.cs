using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// Finds the places where C# can convert a variable of an inline array to a <c>Span&lt;T&gt;</c>, which can write it.
/// </summary>
internal static class SpanConversion
{
    /// <summary>
    /// Whether the expression converts to a <c>Span&lt;T&gt;</c>. Before the variable has a type or the call around it
    /// resolves, one possible target is enough.
    /// </summary>
    /// <param name="place">The expression that names the variable.</param>
    /// <param name="model">The model of the authored code.</param>
    /// <param name="includeGuesses">Whether to count the targets that are possible when C# guesses a type wrong.</param>
    /// <param name="cancellationToken">Stops the search.</param>
    public static bool IsPossible(
        ExpressionSyntax place,
        SemanticModel model,
        bool includeGuesses,
        CancellationToken cancellationToken)
    {
        if (IsSpan(model.GetTypeInfo(place, cancellationToken).ConvertedType)
            || place.Parent is CastExpressionSyntax cast && IsSpan(Read(cast)))
        {
            return true;
        }

        return place.Parent switch
        {
            ArgumentSyntax argument => IsUnresolved(argument) && ReadTargets(argument).Any(IsUnknownOrSpan),
            InterpolationSyntax { Parent: InterpolatedStringExpressionSyntax part } =>
                ReadTextTargets(FindText(part)).Any(HasSpanAppend),
            // The rest converts as soon as the variable has a type.
            _ when !IsUnbound(Read(place)) => IsOperand() && HasUnboundOperand(),
            EqualsValueClauseSyntax { Parent.Parent: VariableDeclarationSyntax local } => IsSpan(Read(local.Type)),
            AssignmentExpressionSyntax assignment => IsSpan(Read(assignment.Left))
                || IsOperand() && (HasUnboundOperand() || HasSpanMember(Read(assignment.Left), "op_")),
            BinaryExpressionSyntax binary => IsOperand()
                && (
                    HasUnboundOperand()
                    || HasSpanMember(Read(binary.Left == place ? binary.Right : binary.Left), "op_")),
            InitializerExpressionSyntax initializer => HasSpanMember(ReadCreated(initializer), "Add"),
            _ => false
        };

        ITypeSymbol? Read(ExpressionSyntax expression)
            => includeGuesses
                ? UnboundValues.ReadKnownType(model, expression, cancellationToken)
                : model.GetTypeInfo(expression, cancellationToken).Type;

        // The handlers that C# can build from the text.
        IEnumerable<ITypeSymbol?> ReadTextTargets(ExpressionSyntax text)
            => text.Parent is ArgumentSyntax argument && IsUnresolved(argument)
                ? ReadTargets(argument)
                : [model.GetTypeInfo(text, cancellationToken).ConvertedType];

        // A handler takes all parts of a concatenation.
        static ExpressionSyntax FindText(ExpressionSyntax part)
        {
            while (part.Parent
                is ParenthesizedExpressionSyntax
                    or BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression })
            {
                part = (ExpressionSyntax)part.Parent;
            }
            return part;
        }

        // An assignment and ?? take the value itself, without an operator method.
        bool IsOperand()
            => place.Parent
                is BinaryExpressionSyntax { RawKind: not (int)SyntaxKind.CoalesceExpression }
                    or AssignmentExpressionSyntax
                {
                    RawKind: not (
                            (int)SyntaxKind.SimpleAssignmentExpression
                            or (int)SyntaxKind.CoalesceAssignmentExpression)
                };

        bool HasUnboundOperand()
            => place.Parent switch
            {
                BinaryExpressionSyntax binary => IsUnbound(Read(binary.Left == place ? binary.Right : binary.Left)),
                AssignmentExpressionSyntax assignment => IsUnbound(Read(assignment.Left)),
                _ => false
            };

        bool IsUnresolved(ArgumentSyntax argument)
            => argument.Parent is BaseArgumentListSyntax { Parent: { } call }
            && (HasUnboundArgument(argument)
                || HasGuessedReceiver(call)
                || model.GetSymbolInfo(call, cancellationToken).Symbol is null);

        bool HasGuessedReceiver(SyntaxNode call)
            => includeGuesses && UnboundValues.DecideReceiver(model, call, cancellationToken);

        // Any argument can decide which overload C# calls.
        bool HasUnboundArgument(ArgumentSyntax argument)
            => IsUnbound(Read(argument.Expression))
            || includeGuesses
                && ((BaseArgumentListSyntax)argument.Parent!).Arguments.Any(other => IsUnbound(Read(other.Expression)));

        // The types that the argument can convert to, or null for a method that is not known at all.
        IEnumerable<ITypeSymbol?> ReadTargets(ArgumentSyntax argument)
        {
            var arguments = (BaseArgumentListSyntax)argument.Parent!;
            var call = arguments.Parent!;
            if (HasGuessedReceiver(call))
            {
                return [null];
            }

            var info = model.GetSymbolInfo(call, cancellationToken);
            var candidates =
                info.Symbol is { } called && !(includeGuesses && HasUnboundArgument(argument)) ? [called]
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
            return candidates.IsEmpty
                ? CanBeFactory(call)
                    ? []
                    : [null]
                : candidates
                    .Select(ReadParameters)
                    .Select(parameters =>
                        argument.NameColon is { } name
                            ? parameters.FirstOrDefault(item => item.Name == name.Name.Identifier.ValueText)?.Type
                            : parameters
                                .ElementAtOrDefault(
                                    Math.Min(arguments.Arguments.IndexOf(argument), parameters.Length - 1))
                                ?.Type
                    )
                    .Where(static type => type is not null);
        }

        // A generated factory, which takes its inputs by value, is called by its name or through a type.
        bool CanBeFactory(SyntaxNode call)
        {
            var called = (call as InvocationExpressionSyntax)?.Expression;
            while (called is MemberAccessExpressionSyntax member)
            {
                called = member.Expression;
            }
            return called is SimpleNameSyntax or AliasQualifiedNameSyntax
                && model.GetSymbolInfo(called, cancellationToken)
                    is { Symbol: null or INamespaceOrTypeSymbol, CandidateSymbols.IsEmpty: true };
        }

        ITypeSymbol? ReadCreated(InitializerExpressionSyntax initializer)
            => (
                initializer.IsKind(SyntaxKind.ComplexElementInitializerExpression)
                    ? initializer.Parent?.Parent
                    : initializer.Parent)
                is BaseObjectCreationExpressionSyntax creation
                ? Read(creation)
                : null;
    }

    private static bool IsUnbound(ITypeSymbol? type) => type is null or { TypeKind: TypeKind.Error };

    private static bool IsUnknownOrSpan(ITypeSymbol? type) => type is null || IsSpan(type);

    private static bool HasSpanAppend(ITypeSymbol? type) => type is null || HasSpanMember(type, "AppendFormatted");

    private static bool HasSpanMember(ITypeSymbol? type, string name)
    {
        for (; type is not null; type = type.BaseType)
        {
            if (type.GetMembers()
                    .Any(member =>
                        member.Name.StartsWith(name, StringComparison.Ordinal)
                        && ReadParameters(member).Any(static item => IsSpan(item.Type))
                    ))
            {
                return true;
            }
        }
        return false;
    }

    private static ImmutableArray<IParameterSymbol> ReadParameters(ISymbol member)
        => member switch
        {
            IMethodSymbol method => method.Parameters,
            IPropertySymbol indexer => indexer.Parameters,
            _ => []
        };

    private static bool IsSpan(ITypeSymbol? type) => type.IsSystemType("Span", arity: 1);
}
