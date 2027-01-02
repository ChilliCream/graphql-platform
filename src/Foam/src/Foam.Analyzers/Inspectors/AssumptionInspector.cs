using Foam.Analyzers.Analyzers;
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
        if (call is InvocationExpressionSyntax { Expression: MemberBindingExpressionSyntax }
            && type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
        }
        return type is INamedTypeSymbol step
            && !HasMember(step, symbols, compilation)
            && IsGuarded(step, compilation, symbols, cancellationToken)
            ? Name(step, compilation)
            : null;
    }

    private static ExpressionSyntax? FindReceiver(SyntaxNode node)
        => node is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0 } call
            ? call.Expression switch
            {
                MemberAccessExpressionSyntax access when IsAssume(access.Name) => access.Expression,
                MemberBindingExpressionSyntax binding when IsAssume(binding.Name) => FindConditionalReceiver(call),
                _ => null
            }
            : null;

    private static bool IsAssume(SimpleNameSyntax name)
        => name is GenericNameSyntax { Identifier.ValueText: MethodName, TypeArgumentList.Arguments.Count: 1 };

    private static ExpressionSyntax? FindConditionalReceiver(InvocationExpressionSyntax call)
    {
        ExpressionSyntax arm = call;
        while (true)
        {
            switch (arm.Parent)
            {
                case MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax next } access
                    when access.Expression == arm && next.Expression == access:
                    arm = next;
                    break;
                case PostfixUnaryExpressionSyntax suppression
                    when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    arm = suppression;
                    break;
                case ConditionalAccessExpressionSyntax conditional when conditional.WhenNotNull == arm:
                    return conditional.Expression;
                default:
                    return null;
            }
        }
    }

    private static bool IsGuarded(
        INamedTypeSymbol step,
        Compilation compilation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => !step.HasAttribute(symbols.StepAttribute) && StepRequirement.HasContract(step, compilation, symbols)
            ? StepRequirement.Read(step, compilation, symbols, cancellationToken) is not null
            : (step.HasAttribute(symbols.StepAttribute) || step.HasAttribute(symbols.StepContractAttribute))
                && (
                    StepRequirement.HasResultMetadata(step, symbols)
                    || StepScopeRequirements.Read(step, symbols).Any()
                    || step.InstanceConstructors.Any(constructor =>
                        constructor.Parameters.Any(parameter =>
                            parameter.HasAttribute(symbols.RequiresAttribute)
                            || parameter.HasAttribute(symbols.RequiresNameAttribute)
                        )
                    )
                    || StepRequirement.Read(step.BaseType, compilation, symbols, cancellationToken) is not null);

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
            => node.Expression is MemberAccessExpressionSyntax && FindReceiver(node) is { } receiver
                ? Visit(receiver)
                : base.VisitInvocationExpression(node);
    }
}
