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
/// Applies a static import or constructor edit to an unbound step call.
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
                await ApplyAsync(document, diagnostics, context.CancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            var changed = await ApplyAsync(context.Document, [diagnostic], context.CancellationToken)
                .ConfigureAwait(false);
            if (changed != context.Document)
            {
                context.RegisterCodeFix(
                    CodeAction.Create(
                        ReadConstructorType(diagnostic) is not null
                            ? FoamCodeFixesResources.StaticImportCodeFixProvider_RegisterCodeFixesAsync_ConstructTitle
                            : FoamCodeFixesResources.StaticImportCodeFixProvider_RegisterCodeFixesAsync_Title,
                        _ => Task.FromResult(changed),
                        UnknownStep),
                    diagnostic);
            }
        }
    }

    private static async Task<Document> ApplyAsync(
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
        var constructors = new Dictionary<SyntaxNode, (NameSyntax Type, Dictionary<string, string> Names)>();
        var checkedDirectives = new HashSet<(SyntaxNode Scope, string Name)>();
        foreach (var diagnostic in diagnostics.OrderBy(static item => item.Location.SourceSpan.Start))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (root.FindToken(diagnostic.Location.SourceSpan.Start) is not { Parent: SimpleNameSyntax name } token
                || token != name.Identifier)
            {
                continue;
            }

            ExpressionSyntax target =
                name.Parent is MemberAccessExpressionSyntax member && member.Name == name ? member : name;
            if (target.Parent is not InvocationExpressionSyntax call
                || call.Expression != target)
            {
                continue;
            }
            if (name is IdentifierNameSyntax && ReadConstructorType(diagnostic) is { } type)
            {
                if (FindConstructorArgumentNames(model, call, type) is { } names)
                {
                    constructors[call] = (type, names);
                }
                continue;
            }
            if (target != name || ReadDirective(diagnostic) is not { } directive)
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
                || !HasGroupedFactory(factory, name.Identifier.ValueText, model.Compilation)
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

        if (imports.Count == 0 && constructors.Count == 0)
        {
            return document;
        }

        return document.WithSyntaxRoot(
            root.ReplaceNodes(
                imports.Keys.Concat(constructors.Keys),
                (scope, rewritten) =>
                {
                    if (constructors.TryGetValue(scope, out var edit) && rewritten is InvocationExpressionSyntax call)
                    {
                        return Construct(call, edit.Type, edit.Names);
                    }

                    var usings = Usings(rewritten).AddRange(imports[scope].Select(static import => import.Directive));
                    return rewritten switch
                    {
                        CompilationUnitSyntax unit => unit.WithUsings(usings),
                        BaseNamespaceDeclarationSyntax ns => ns.WithUsings(usings),
                        _ => rewritten
                    };
                }));
    }

    private static Dictionary<string, string>? FindConstructorArgumentNames(
        SemanticModel model,
        InvocationExpressionSyntax call,
        NameSyntax type)
    {
        Dictionary<string, string> names = [with(StringComparer.Ordinal)];
        var arguments = call.ArgumentList.Arguments;
        if (!arguments.Any(static argument => argument.NameColon is not null) || BindsToConstructor(names))
        {
            return names;
        }

        if (model.GetSpeculativeTypeInfo(call.SpanStart, type, SpeculativeBindingOption.BindAsTypeOrNamespace).Type
            is not INamedTypeSymbol step)
        {
            return null;
        }

        var parameterNames = step
            .InstanceConstructors.SelectMany(static constructor => constructor.Parameters)
            .Select(static parameter => parameter.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        foreach (var argument in arguments)
        {
            if (argument.NameColon is not { Name.Identifier.ValueText: var name }
                || parameterNames.Contains(name))
            {
                continue;
            }

            var matches = parameterNames
                .Where(parameter => char.ToLowerInvariant(parameter[0]) + parameter.Substring(1) == name)
                .Take(2)
                .ToArray();
            if (matches.Length != 1)
            {
                return null;
            }

            names[name] = matches[0];
        }
        return BindsToConstructor(names) ? names : null;

        bool BindsToConstructor(Dictionary<string, string> replacements)
            => model
                .GetSpeculativeSymbolInfo(
                    call.SpanStart,
                    Construct(call, type, replacements),
                    SpeculativeBindingOption.BindAsExpression)
                .Symbol
                is IMethodSymbol { MethodKind: MethodKind.Constructor };
    }

    private static ObjectCreationExpressionSyntax Construct(
        InvocationExpressionSyntax call,
        NameSyntax type,
        Dictionary<string, string> names)
    {
        var arguments = call.ArgumentList;
        if (names.Count != 0)
        {
            arguments = arguments.ReplaceNodes(
                arguments.Arguments.Select(static argument => argument.NameColon?.Name).OfType<IdentifierNameSyntax>(),
                (original, rewritten) =>
                    names.TryGetValue(original.Identifier.ValueText, out var parameter)
                        ? SyntaxFactory.IdentifierName(parameter).WithTriviaFrom(rewritten)
                        : rewritten);
        }
        return SyntaxFactory
            .ObjectCreationExpression(type.WithTrailingTrivia(call.Expression.GetTrailingTrivia()))
            .WithNewKeyword(SyntaxFactory.Token(SyntaxKind.NewKeyword).WithTrailingTrivia(SyntaxFactory.Space))
            .WithArgumentList(arguments)
            .WithLeadingTrivia(call.GetLeadingTrivia());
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

    private static NameSyntax? ReadConstructorType(Diagnostic diagnostic)
        => diagnostic.Properties.TryGetValue("foam.fix", out var code)
        && code?.StartsWith("new ", StringComparison.Ordinal) == true
        && SyntaxFactory.ParseName($"global::{code.Substring(4)}") is { ContainsDiagnostics: false } type
        && !type.DescendantNodesAndSelf().OfType<GenericNameSyntax>().Any()
            ? type
            : null;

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
        if (!name.GetLastToken().ValueText.EndsWith("Extensions", StringComparison.Ordinal))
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
