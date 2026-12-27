using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Inspectors;

/// <summary>
/// Finds the types of steps on which a test calls <c>Assume</c>.
/// </summary>
internal static class AssumptionInspector
{
    public const string MethodName = "Assume";

    private static readonly CallRemover s_remover = new();

    /// <summary>
    /// Gets whether the node is the first call of <c>Assume&lt;TCondition&gt;()</c> on an expression. The calls that
    /// follow it have the same receiver type.
    /// </summary>
    public static bool IsFirstCall(SyntaxNode node)
        => FindReceiver(node) is { } receiver && FindReceiver(SymbolExtensions.Unwrap(receiver)) is null;

    /// <summary>
    /// Reads the type of the receiver, or null when it gets no extension method.
    /// </summary>
    public static AssumedStepInfo? Read(SemanticModel model, SyntaxNode call, CancellationToken cancellationToken)
    {
        var compilation = model.Compilation;
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        if (!symbols.ReferencesTesting || FindReceiver(call) is not { } receiver)
        {
            return null;
        }

        // The methods do not exist yet. They return their receiver, so the code has the same types without the calls.
        var plain = (ExpressionSyntax)s_remover.Visit(receiver);
        var type =
            plain == receiver
                ? model.GetTypeInfo(receiver, cancellationToken).Type
                : model
                    .GetSpeculativeTypeInfo(receiver.SpanStart, plain, SpeculativeBindingOption.BindAsExpression)
                    .Type;
        return type is INamedTypeSymbol step && IsGuarded(step, symbols) && !HasMember(step, symbols, compilation)
            ? Name(step, compilation)
            : null;
    }

    private static ExpressionSyntax? FindReceiver(SyntaxNode node)
        => node
            is InvocationExpressionSyntax
        {
            ArgumentList.Arguments.Count: 0,
            Expression: MemberAccessExpressionSyntax
            {
                Name: GenericNameSyntax { Identifier.ValueText: MethodName, TypeArgumentList.Arguments.Count: 1 }
            } access
        }
            ? access.Expression
            : null;

    private static bool IsGuarded(INamedTypeSymbol step, KnownTypeSymbols symbols)
        => (step.HasAttribute(symbols.StepAttribute) || step.HasAttribute(symbols.StepContractAttribute))
        && (
            step.HasAttribute(symbols.RequiresAttribute)
            || step.InstanceConstructors.Any(constructor =>
                constructor.Parameters.Any(parameter =>
                    parameter.HasAttribute(symbols.RequiresAttribute)
                    || parameter.HasAttribute(symbols.RequiresNameAttribute)
                )
            ));

    // The declaration of a step in this project gives it a method.
    private static bool HasMember(INamedTypeSymbol step, KnownTypeSymbols symbols, Compilation compilation)
        => SymbolEqualityComparer.Default.Equals(step.ContainingAssembly, compilation.Assembly)
        && step.HasAttribute(symbols.StepAttribute);

    private static AssumedStepInfo? Name(INamedTypeSymbol step, Compilation compilation)
    {
        if (SymbolExtensions.HasOpenType(step)
            || step.FindPart(static part => part.TypeKind == TypeKind.Error) is not null
            || !compilation.IsSymbolAccessibleWithin(step, compilation.Assembly))
        {
            return null;
        }

        var names = GeneratedTypeNames.For(compilation);
        if (names.WriteOblivious(step, out var aliases) is not { } name)
        {
            return null;
        }

        return new(
            name,
            names.Write(step, out _, out _, runtime: true)!,
            aliases is null
                ? default
                : new(
                    aliases
                        .Values.Select(CSharpIdentifier.Escape)
                        .OrderBy(static alias => alias, StringComparer.Ordinal)));
    }

    private sealed class CallRemover : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
            => FindReceiver(node) is { } receiver ? Visit(receiver) : base.VisitInvocationExpression(node);
    }
}
