using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Foam.CodeFixes;

/// <summary>
/// Imports a step factory when Foam supplies a unique static using directive.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StaticImportCodeFixProvider)), Shared]
public sealed class StaticImportCodeFixProvider : CodeFixProvider
{
    private const string UnknownStep = "FOAM210";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [UnknownStep];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider()
        => FixAllProvider.Create(
            static async (context, document, diagnostics) =>
                await AddImportsAsync(document, diagnostics, context.CancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            var changed = await AddImportsAsync(context.Document, [diagnostic], context.CancellationToken)
                .ConfigureAwait(false);
            if (changed != context.Document)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        FoamCodeFixesResources.StaticImportCodeFixProvider_RegisterCodeFixesAsync_Title,
                        _ => Task.FromResult(changed),
                        UnknownStep),
                    diagnostic);
            }
        }
    }

    private static async Task<Document> AddImportsAsync(
        Document document,
        ImmutableArray<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model
            || await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false)
                is not CompilationUnitSyntax root)
        {
            return document;
        }

        var imports = new Dictionary<SyntaxNode, List<Import>>();
        var checkedDirectives = new HashSet<(SyntaxNode Scope, string Name)>();
        foreach (var diagnostic in diagnostics.OrderBy(static item => item.Location.SourceSpan.Start))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ReadDirective(diagnostic) is not { } directive
                || root.FindToken(diagnostic.Location.SourceSpan.Start) is not { Parent: SimpleNameSyntax name } token
                || token != name.Identifier
                || name.Parent is not InvocationExpressionSyntax call
                || call.Expression != name)
            {
                continue;
            }

            var scopes = name.Ancestors()
                .Where(static node => node is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax);
            var scope = scopes.First();
            if (!checkedDirectives.Add((scope, directive.Name!.ToString()))
                || scopes.Any(node => HasImport(Usings(node), directive))
                || model
                    .GetSpeculativeSymbolInfo(
                        name.SpanStart,
                        directive.Name!,
                        SpeculativeBindingOption.BindAsTypeOrNamespace)
                    .Symbol
                    is not INamedTypeSymbol factory
                || factory.Name != "Steps" && !HasGroupedFactory(factory, name.Identifier.ValueText, model.Compilation)
                || ConflictsWithCalls(model, scope, factory, imports, cancellationToken))
            {
                continue;
            }

            if (!imports.TryGetValue(scope, out var directives))
            {
                imports.Add(scope, directives = []);
            }

            directives.Add(new(directive.WithAdditionalAnnotations(Formatter.Annotation), factory));
        }

        if (imports.Count == 0)
        {
            return document;
        }

        return document.WithSyntaxRoot(
            root.ReplaceNodes(
                imports.Keys,
                (scope, rewritten) =>
                {
                    var usings = Usings(rewritten).AddRange(imports[scope].Select(static import => import.Directive));
                    return rewritten switch
                    {
                        CompilationUnitSyntax unit => unit.WithUsings(usings),
                        BaseNamespaceDeclarationSyntax ns => ns.WithUsings(usings),
                        _ => rewritten
                    };
                }));
    }

    private static bool ConflictsWithCalls(
        SemanticModel model,
        SyntaxNode scope,
        INamedTypeSymbol factory,
        Dictionary<SyntaxNode, List<Import>> imports,
        CancellationToken cancellationToken)
    {
        foreach (var call in scope.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (call.Expression is not SimpleNameSyntax name
                || !HasFactoryName(factory, name.Identifier.ValueText))
            {
                continue;
            }

            // The new import makes this call ambiguous, or hides the import that the call uses now.
            if (model.GetSymbolInfo(name, cancellationToken).Symbol
                    is { IsStatic: true, ContainingType: { } memberType }
                && (memberType.IsExtension ? memberType.ContainingType : memberType) is { } declaringType
                && !SymbolEqualityComparer.Default.Equals(factory, declaringType)
                && model
                    .GetImportScopes(call.SpanStart, cancellationToken)
                    .Any(importScope =>
                        importScope.Imports.Any(import =>
                            SymbolEqualityComparer.Default.Equals(import.NamespaceOrType, declaringType)
                        )
                    ))
            {
                return true;
            }

            // An earlier edit in this batch is not visible to the original semantic model.
            if (imports.Any(pair =>
                    pair.Key.Span.Contains(call.Span)
                    && pair.Value.Any(import =>
                        !SymbolEqualityComparer.Default.Equals(factory, import.Factory)
                        && HasFactoryName(import.Factory, name.Identifier.ValueText)
                    )
                ))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasFactoryName(INamedTypeSymbol factory, string name)
        => factory
            .GetMembers(name)
            .Any(static member => member is IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary })
        || GroupedMethods(factory, name).Any();

    private static bool HasGroupedFactory(INamedTypeSymbol factory, string name, Compilation compilation)
        => compilation.GetTypeByMetadataName("Foam.StepFactoryAttribute") is { } marker
        && GroupedMethods(factory, name)
            .Any(method =>
                method
                    .GetAttributes()
                    .Any(attribute => SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, marker))
            );

    private static IEnumerable<IMethodSymbol> GroupedMethods(INamedTypeSymbol factory, string name)
        => factory
            .GetTypeMembers()
            .Where(static type => type.IsExtension)
            .SelectMany(type => type.GetMembers(name))
            .OfType<IMethodSymbol>()
            .Where(static method => method.IsStatic);

    private static UsingDirectiveSyntax? ReadDirective(Diagnostic diagnostic)
    {
        // Candidate signatures are display text; only foam.fix supplies an edit.
        if (!diagnostic.Properties.TryGetValue("foam.fix", out var code)
            || string.IsNullOrWhiteSpace(code)
            || SyntaxFactory.ParseCompilationUnit(code!)
                is not
                {
                    ContainsDiagnostics: false,
                    ContainsDirectives: false,
                    Members.Count: 0,
                    Externs.Count: 0,
                    AttributeLists.Count: 0,
                    Usings: { Count: 1 } usings
                }
            || usings[0] is not { Alias: null, GlobalKeyword.RawKind: 0, Name: { } name } directive
            || !directive.StaticKeyword.IsKind(SyntaxKind.StaticKeyword))
        {
            return null;
        }
        var factoryName = name.GetLastToken().ValueText;
        if (factoryName != "Steps"
            && !factoryName.EndsWith("Extensions", StringComparison.Ordinal))
        {
            return null;
        }

        // The suggested factory is an absolute name, even when the display text omits global::.
        var qualifiedName = name.ToString().StartsWith("global::", StringComparison.Ordinal)
            ? name
            : SyntaxFactory.ParseName($"global::{name}");
        return directive.WithName(qualifiedName).WithTrailingTrivia(SyntaxFactory.ElasticCarriageReturnLineFeed);
    }

    private static SyntaxList<UsingDirectiveSyntax> Usings(SyntaxNode node)
        => node switch
        {
            CompilationUnitSyntax unit => unit.Usings,
            BaseNamespaceDeclarationSyntax ns => ns.Usings,
            _ => default
        };

    private static bool HasImport(IEnumerable<UsingDirectiveSyntax> usings, UsingDirectiveSyntax directive)
        => usings.Any(usingDirective =>
            usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)
            && SyntaxFactory.AreEquivalent(usingDirective.Name, directive.Name)
        );

    private sealed class Import(UsingDirectiveSyntax directive, INamedTypeSymbol factory)
    {
        public UsingDirectiveSyntax Directive { get; } = directive;

        public INamedTypeSymbol Factory { get; } = factory;
    }
}
