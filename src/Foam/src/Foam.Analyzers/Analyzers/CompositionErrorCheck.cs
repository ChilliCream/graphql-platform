using Foam.Analyzers.Generators;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Analyzers;

/// <summary>
/// Compares the error type used at each authored site with the type used by the plan.
/// </summary>
internal sealed class CompositionErrorCheck
{
    private const string WitnessPrefix = "__FoamErrorType_";

    private readonly SemanticModel _model;
    private readonly INamedTypeSymbol _owner;
    private readonly CancellationToken _cancellationToken;
    private readonly KnownTypeSymbols _symbols;
    private readonly INamedTypeSymbol? _generatedError;
    private readonly Dictionary<(string Kind, LinePositionSpan Span), ITypeSymbol> _types = [];

    public CompositionErrorCheck(
        SemanticModel model,
        MethodDeclarationSyntax syntax,
        INamedTypeSymbol owner,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        _model = model;
        _owner = owner;
        _cancellationToken = cancellationToken;
        _symbols = symbols;
        var authoredTree = syntax.SyntaxTree;
        _generatedError = owner
            .GetTypeMembers("Error", 0)
            .FirstOrDefault(type =>
                type.DeclaringSyntaxReferences.Any(reference =>
                    reference.SyntaxTree != authoredTree
                    && owner
                        .GetAttributes()
                        .Any(attribute =>
                            attribute.AttributeClass.IsDefinition(symbols.StepContractAttribute)
                            && attribute.ApplicationSyntaxReference?.SyntaxTree == reference.SyntaxTree
                        )
                )
            );

        var path = PlanLowering.LineDirectiveFile(syntax.GetLocation().GetMappedLineSpan().Path);
        foreach (var member in owner.GetMembers())
        {
            if (member is not IMethodSymbol method
                || !method.Name.StartsWith(WitnessPrefix, StringComparison.Ordinal)
                || method.DeclaringSyntaxReferences.FirstOrDefault() is not { } reference
                || reference.SyntaxTree == authoredTree
                || reference.GetSyntax(cancellationToken)
                    is not MethodDeclarationSyntax { Body.Statements: { Count: 1 } statements }
                || statements[0] is not ReturnStatementSyntax statement)
            {
                continue;
            }
            var separator = method.Name.IndexOf('_', WitnessPrefix.Length);
            if (separator < 0)
            {
                continue;
            }
            var kind = method.Name.Substring(WitnessPrefix.Length, separator - WitnessPrefix.Length);
            foreach (var trivia in statement.GetLeadingTrivia())
            {
                if (trivia.GetStructure() is LineSpanDirectiveTriviaSyntax directive
                    && directive.File.ValueText == path)
                {
                    _types[(kind, new(Position(directive.Start), Position(directive.End, inclusiveEnd: true)))] =
                        method.ReturnType;
                    break;
                }
            }
        }
    }

    public void CheckInvocation(
        InvocationExpressionSyntax call,
        IMethodSymbol? method,
        IAssemblySymbol foam,
        List<Diagnostic> diagnostics)
    {
        if ((_types.Count == 0 && _generatedError is null) || call.ArgumentList.Arguments is not { Count: 1 } args)
        {
            return;
        }
        var target = call.Expression is MemberAccessExpressionSyntax member ? member.Name : call.Expression;
        var types = target is GenericNameSyntax generic ? generic.TypeArgumentList.Arguments : default;
        var argument = SymbolExtensions.Unwrap(args[0].Expression);
        var selected = SymbolEqualityComparer.Default.Equals(method?.ContainingAssembly, foam) ? method : null;
        if (SymbolExtensions.NameOf(target) == "Error")
        {
            var actual =
                selected is { Arity: 1 } fail && fail.ContainingType.IsDefinition(_symbols.Flow)
                    ? fail.TypeArguments[0]
                    : null;
            Check("Failure", call, actual, types.Count == 1 ? types[0] : argument, diagnostics);
        }
        else if (selected is { Name: "MapError" }
            && selected.ContainingType.IsDefinition(_symbols.StepExtensions)
            && argument is LambdaExpressionSyntax { Body: ExpressionSyntax body })
        {
            foreach (
                var value in body.DescendantNodesAndSelf(static node => node is not LambdaExpressionSyntax)
                    .OfType<ExpressionSyntax>())
            {
                if (_types.ContainsKey(("MappedError", value.GetLocation().GetMappedLineSpan().Span)))
                {
                    var expression = SymbolExtensions.Unwrap(value);
                    var wrapped =
                        expression is InvocationExpressionSyntax wrapper
                        && _model.GetSymbolInfo(wrapper, _cancellationToken).Symbol is IMethodSymbol factory
                        && factory.Name == "Error"
                        && factory.ContainingType.IsDefinition(_symbols.Flow);
                    var actual = wrapped
                        ? SymbolExtensions.FindFailureType(
                            _model,
                            (InvocationExpressionSyntax)expression,
                            _cancellationToken)
                        : _model.GetTypeInfo(value, _cancellationToken).Type;
                    Check("MappedError", value, actual, value, diagnostics);
                }
            }
        }
    }

    private void Check(
        string kind,
        SyntaxNode site,
        ITypeSymbol? actual,
        SyntaxNode spelling,
        List<Diagnostic> diagnostics)
    {
        _types.TryGetValue((kind, site.GetLocation().GetMappedLineSpan().Span), out var expected);
        var step = _owner.TypeName();
        if (actual is not null
            && _generatedError is not null
            && spelling
                .DescendantNodesAndSelf()
                .OfType<IdentifierNameSyntax>()
                .Any(name =>
                    name.Identifier.ValueText == "Error"
                    && name.Parent is not AliasQualifiedNameSyntax
                    && !(name.Parent is QualifiedNameSyntax qualified && qualified.Right == name)
                    && SymbolEqualityComparer.Default.Equals(
                        _generatedError,
                        _model.GetSymbolInfo(name, _cancellationToken).Symbol)
                ))
        {
            var diagnostic = ErrorTypeDiagnostic.At(
                site.GetLocation(),
                step,
                site.ToString(),
                actual.ToDisplayString(),
                expected?.ToDisplayString());
            if (expected is not null)
            {
                var fix = expected.TypeName();
                diagnostic.FixWithMessage(fix, string.Format(CompositionErrorCheck_Check_Fix, fix));
            }
            diagnostics.Add(diagnostic.BuildDiagnostic());
        }
        else if (expected is not null
            && (actual is null || !SymbolExtensions.HaveSameRuntimeErrorType(expected, actual)))
        {
            diagnostics.Add(
                ErrorTypeDiagnostic
                    .At(
                        site.GetLocation(),
                        step,
                        site.ToString(),
                        actual?.ToDisplayString(),
                        expected.ToDisplayString())
                    .Guide(string.Format(CompositionErrorCheck_Check_Guide, expected.TypeName()))
                    .BuildDiagnostic());
        }
    }

    private static LinePosition Position(LineDirectivePositionSyntax position, bool inclusiveEnd = false)
        => new((int)position.Line.Value! - 1, (int)position.Character.Value! - (inclusiveEnd ? 0 : 1));
}
