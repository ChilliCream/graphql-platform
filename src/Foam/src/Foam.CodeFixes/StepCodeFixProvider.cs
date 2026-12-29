using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Foam.CodeFixes;

/// <summary>
/// Repairs step declarations and composition expressions when the edit is mechanical.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(StepCodeFixProvider)), Shared]
public sealed class StepCodeFixProvider : CodeFixProvider
{
    private const string InvalidRecord = "FOAM101";
    private const string StepUsedAsData = "FOAM205";
    private const string DiscardedValue = "FOAM208";
    private const string NonPrivateExecute = "FOAM209";
    private const string StepsThatNeverRun = "FOAM220";
    private const string CollectionForEach = "FOAM221";
    private const string MissingOk = "FOAM230";
    private const string WrongConditionAttribute = "FOAM405";

    /// <inheritdoc />
    public override ImmutableArray<string> FixableDiagnosticIds { get; } =
    [
        InvalidRecord,
        StepUsedAsData,
        DiscardedValue,
        NonPrivateExecute,
        StepsThatNeverRun,
        CollectionForEach,
        MissingOk,
        WrongConditionAttribute
    ];

    /// <inheritdoc />
    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    /// <inheritdoc />
    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        var root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
        {
            return;
        }

        foreach (var diagnostic in context.Diagnostics)
        {
            var token = root.FindToken(diagnostic.Location.SourceSpan.Start);
            var operand = root.FindNode(diagnostic.Location.SourceSpan, getInnermostNodeForTie: true);
            var edit = diagnostic.Id switch
            {
                InvalidRecord => AddPartial(token),
                StepUsedAsData => ComposeProjection(operand, ReadSuggestion(diagnostic)),
                DiscardedValue => KeepValue(operand),
                NonPrivateExecute => await TryMakeExecutePrivateAsync(
                        context.Document,
                        token,
                        context.CancellationToken)
                    .ConfigureAwait(false),
                StepsThatNeverRun or CollectionForEach => ComposeForEach(operand, diagnostic),
                MissingOk => WrapStep(operand, ReadSuggestion(diagnostic)),
                WrongConditionAttribute => DeclareProves(token),
                _ => null
            };
            if (edit is not { } change
                || change.Original.ContainsDirectives
                || change.Original.ContainsDiagnostics)
            {
                continue;
            }

            Document changed;
            if (diagnostic.Id is StepUsedAsData or DiscardedValue or StepsThatNeverRun or CollectionForEach)
            {
                if (!MatchesSuggestion(diagnostic, change.Replacement)
                    || await TryChangeContinuationAsync(
                            context.Document,
                            root,
                            change,
                            requirePlan: diagnostic.Id is StepsThatNeverRun or CollectionForEach,
                            allowResultChange: diagnostic.Id == StepsThatNeverRun,
                            context.CancellationToken)
                        .ConfigureAwait(false)
                        is not { } checkedChange)
                {
                    continue;
                }

                changed = checkedChange;
            }
            else
            {
                changed = context.Document.WithSyntaxRoot(root.ReplaceNode(change.Original, change.Replacement));
            }

            context.RegisterCodeFix(
                CodeAction.Create(change.Title, _ => Task.FromResult(changed), diagnostic.Id),
                diagnostic);
        }
    }

    private static async Task<Document?> TryChangeContinuationAsync(
        Document document,
        SyntaxNode root,
        Edit change,
        bool requirePlan,
        bool allowResultChange,
        CancellationToken cancellationToken)
    {
        if (change.Original.FirstAncestorOrSelf<MethodDeclarationSyntax>() is not { } method)
        {
            return null;
        }

        // The suggested expression may no longer fit the surrounding continuation or return type.
        var marker = new SyntaxAnnotation();
        var changed = document.WithSyntaxRoot(
            root.ReplaceNode(
                method,
                method.ReplaceNode(change.Original, change.Replacement).WithAdditionalAnnotations(marker)));
        if (await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } model)
        {
            return null;
        }

        var changedRoot = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
        var changedMethod = (MethodDeclarationSyntax)changedRoot.GetAnnotatedNodes(marker).Single();
        if (model
                .GetDiagnostics(changedMethod.Span, cancellationToken)
                .Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
        {
            if (!allowResultChange
                || GetReturnedExpression(method) is not { } originalResult
                || originalResult.Span != change.Original.Span
                || RewriteResultType(model, changedMethod, cancellationToken) is not { } rewrittenMethod)
            {
                return null;
            }

            changed = changed.WithSyntaxRoot(changedRoot.ReplaceNode(changedMethod, rewrittenMethod));
            if (await changed.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false) is not { } rewrittenModel
                || rewrittenModel
                    .Compilation.GetDiagnostics(cancellationToken)
                    .Any(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error))
            {
                return null;
            }

            model = rewrittenModel;
            changedRoot = await model.SyntaxTree.GetRootAsync(cancellationToken).ConfigureAwait(false);
            changedMethod = (MethodDeclarationSyntax)changedRoot.GetAnnotatedNodes(marker).Single();
        }

        // The authored C# can bind even when the generator cannot lift the new callback.
        if (requirePlan && model.GetDeclaredSymbol(changedMethod, cancellationToken) is { ContainingType: var step })
        {
            var ns = step.ContainingNamespace;
            var name = ns.IsGlobalNamespace ? step.Name : $"{ns}.{step.Name}";
            var hint = $"Foam.RejectedPlan.{name.Replace("@", "")}.{step.Arity}.g.cs";
            if (model.Compilation.SyntaxTrees.Any(tree => Path.GetFileName(tree.FilePath) == hint))
            {
                return null;
            }
        }

        return changed;
    }

    private static MethodDeclarationSyntax? RewriteResultType(
        SemanticModel model,
        MethodDeclarationSyntax method,
        CancellationToken cancellationToken)
    {
        var generic = method.ReturnType switch
        {
            QualifiedNameSyntax qualified => qualified.Right as GenericNameSyntax,
            AliasQualifiedNameSyntax aliased => aliased.Name as GenericNameSyntax,
            GenericNameSyntax name => name,
            _ => null
        };
        if (generic?.TypeArgumentList.Arguments is not { Count: 1 } arguments
            || GetReturnedExpression(method) is not { } expression
            || model.Compilation.GetTypeByMetadataName("Foam.IStep`1") is not { } step
            || model.GetDeclaredSymbol(method, cancellationToken)?.ReturnType is not INamedTypeSymbol declared
            || !SymbolEqualityComparer.Default.Equals(declared.OriginalDefinition, step)
            || model.GetTypeInfo(expression, cancellationToken).Type is not INamedTypeSymbol result
            || !SymbolEqualityComparer.Default.Equals(result.OriginalDefinition, step)
            || arguments[0]
                .WithoutTrivia()
                .DescendantTrivia()
                .Any(static trivia => trivia.Kind() is not (SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia)))
        {
            return null;
        }

        var valueType = ParseTypeName(
            result.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        return method.WithReturnType(
            method.ReturnType.ReplaceNode(arguments[0], valueType.WithTriviaFrom(arguments[0])));
    }

    private static ExpressionSyntax? GetReturnedExpression(MethodDeclarationSyntax method)
    {
        var expression = method.ExpressionBody?.Expression;
        if (method.Body is { Statements.Count: 1 } body
            && body.Statements[0] is ReturnStatementSyntax statement)
        {
            expression = statement.Expression;
        }

        while (expression is ParenthesizedExpressionSyntax parentheses)
        {
            expression = parentheses.Expression;
        }

        return expression;
    }

    private static Edit? AddPartial(SyntaxToken identifier)
    {
        if (identifier.Parent is not RecordDeclarationSyntax record
            || record.Identifier != identifier
            || record.Parent is not (CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            || record.Modifiers.Any(static modifier =>
                modifier.Kind()
                    is SyntaxKind.PartialKeyword
                        or SyntaxKind.AbstractKeyword
                        or SyntaxKind.FileKeyword
                        or SyntaxKind.RefKeyword
            )
            || record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
                && !record.Modifiers.Any(SyntaxKind.ReadOnlyKeyword))
        {
            return null;
        }

        var keyword = record.Keyword;
        var partial = Token(keyword.LeadingTrivia, SyntaxKind.PartialKeyword, TriviaList(Space));
        var replacement = record
            .WithKeyword(keyword.WithLeadingTrivia(default(SyntaxTriviaList)))
            .AddModifiers(partial);
        return new(FoamCodeFixesResources.StepCodeFixProvider_AddPartial_Title, record, replacement);
    }

    private static Edit? DeclareProves(SyntaxToken token)
    {
        var name = token.Parent?.FirstAncestorOrSelf<AttributeSyntax>()?.Name switch
        {
            QualifiedNameSyntax qualified => qualified.Right,
            AliasQualifiedNameSyntax aliased => aliased.Name,
            var unqualified => unqualified as SimpleNameSyntax
        };
        var replacement = name?.Identifier.ValueText switch
        {
            "Ensures" => "Proves",
            "EnsuresAttribute" => "ProvesAttribute",
            _ => null
        };
        return replacement is null
            ? null
            : new(
                FoamCodeFixesResources.StepCodeFixProvider_DeclareProves_Title,
                name!,
                name!.WithIdentifier(Identifier(replacement).WithTriviaFrom(name.Identifier)));
    }

    private static async Task<Edit?> TryMakeExecutePrivateAsync(
        Document document,
        SyntaxToken token,
        CancellationToken cancellationToken)
    {
        if (token.Parent is not MethodDeclarationSyntax method
            || method.Identifier.ValueText != "Execute")
        {
            return null;
        }

        var modifiers = method.Modifiers;
        if (modifiers.Any(static modifier =>
                modifier.Kind() is SyntaxKind.VirtualKeyword or SyntaxKind.AbstractKeyword or SyntaxKind.OverrideKeyword
            ))
        {
            return null;
        }

        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (model?.GetDeclaredSymbol(method, cancellationToken) is not { } symbol)
        {
            return null;
        }

        var type = symbol.ContainingType;
        foreach (var contract in type.AllInterfaces)
        {
            foreach (var member in contract.GetMembers().OfType<IMethodSymbol>())
            {
                if (SymbolEqualityComparer.Default.Equals(symbol, type.FindImplementationForInterfaceMember(member)))
                {
                    return null;
                }
            }
        }

        if (token == method.Identifier)
        {
            var leading = method.GetLeadingTrivia();
            var withoutLeading = method.WithLeadingTrivia(default(SyntaxTriviaList));
            var replacement = withoutLeading
                .WithModifiers(
                    withoutLeading.Modifiers.Insert(0, Token(SyntaxKind.PrivateKeyword).WithTrailingTrivia(Space)))
                .WithLeadingTrivia(leading);
            return new(
                FoamCodeFixesResources.StepCodeFixProvider_TryMakeExecutePrivateAsync_Title,
                method,
                replacement);
        }

        var index = modifiers.IndexOf(token);
        if (index < 0)
        {
            return null;
        }

        modifiers = modifiers.Replace(
            token,
            Token(token.LeadingTrivia, SyntaxKind.PrivateKeyword, token.TrailingTrivia));
        for (var i = index + 1; i < modifiers.Count;)
        {
            var modifier = modifiers[i];
            if (modifier.Kind()
                is not (
                    SyntaxKind.PublicKeyword
                    or SyntaxKind.InternalKeyword
                    or SyntaxKind.ProtectedKeyword
                    or SyntaxKind.PrivateKeyword))
            {
                i++;
                continue;
            }

            var trivia = modifier.LeadingTrivia.AddRange(modifier.TrailingTrivia);
            if (trivia.Any(static item => !item.IsKind(SyntaxKind.WhitespaceTrivia)))
            {
                var previous = modifiers[i - 1];
                var trailing = previous.TrailingTrivia;
                if (trailing.LastOrDefault().IsKind(SyntaxKind.WhitespaceTrivia)
                    && trivia[0].IsKind(SyntaxKind.WhitespaceTrivia))
                {
                    trivia = trivia.RemoveAt(0);
                }

                modifiers = modifiers.Replace(previous, previous.WithTrailingTrivia(trailing.AddRange(trivia)));
            }

            modifiers = modifiers.RemoveAt(i);
        }

        return new(
            FoamCodeFixesResources.StepCodeFixProvider_TryMakeExecutePrivateAsync_Title,
            method,
            method.WithModifiers(modifiers));
    }

    private static Edit? ComposeProjection(SyntaxNode operand, ExpressionSyntax? suggestion)
    {
        if (operand.Parent is SimpleLambdaExpressionSyntax { Parent: ArgumentSyntax argument } lambda
            && lambda.Body == operand)
        {
            return RenameCombinator(
                argument,
                "Map",
                FoamCodeFixesResources.StepCodeFixProvider_ComposeProjection_TitleFluent);
        }

        if (operand.Parent
                is SelectClauseSyntax
            {
                Parent: QueryBodySyntax
                {
                    Clauses.Count: 0,
                    Continuation: null,
                    Parent: QueryExpressionSyntax query
                } body
            } select
            && select.Expression == operand
            && suggestion is QueryExpressionSyntax { Body.Clauses: { Count: 1 } clauses }
            && clauses[0] is FromClauseSyntax from)
        {
            var result = from.Identifier.WithoutTrivia();
            var projection = select.Expression;
            var bind = from.WithFromKeyword(
                    Token(
                        select.SelectKeyword.LeadingTrivia,
                        SyntaxKind.FromKeyword,
                        select.SelectKeyword.TrailingTrivia))
                .WithExpression(projection.WithTrailingTrivia(Space));
            var identity = SelectClause(IdentifierName(result).WithTrailingTrivia(projection.GetTrailingTrivia()))
                .WithSelectKeyword(Token(SyntaxKind.SelectKeyword).WithTrailingTrivia(Space));
            return new(
                FoamCodeFixesResources.StepCodeFixProvider_ComposeProjection_TitleQuery,
                query,
                query.WithBody(body.AddClauses(bind).WithSelectOrGroup(identity)));
        }

        return null;
    }

    private static Edit? ComposeForEach(SyntaxNode operand, Diagnostic diagnostic)
    {
        if (operand is not InvocationExpressionSyntax call
            || call.Expression is not MemberAccessExpressionSyntax member
            || call.ArgumentList.Arguments.Count != 1
            || ReadSuggestion(diagnostic) is null)
        {
            return null;
        }

        var body = call.ArgumentList.Arguments[0].WithNameColon(null);
        var source = Argument(member.Expression.WithoutLeadingTrivia());
        var arguments =
            SeparatedList<ArgumentSyntax>(
                new SyntaxNodeOrToken[] { source, Token(SyntaxKind.CommaToken).WithTrailingTrivia(Space), body });
        var each = InvocationExpression(
                ParseExpression("global::Foam.Flow.ForEach"),
                call.ArgumentList.WithArguments(arguments))
            .WithTriviaFrom(call);
        var original = call;
        var replacement = each;
        if (diagnostic.Id == StepsThatNeverRun)
        {
            switch (call.Parent)
            {
                case ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax ok }:
                    original = ok;
                    replacement = each.WithTriviaFrom(ok);
                    break;
                case LambdaExpressionSyntax
                {
                    Parent: ArgumentSyntax
                    {
                        Parent.Parent: InvocationExpressionSyntax
                        {
                            Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name }
                        } map
                    }
                }:
                    original = map;
                    replacement = map.ReplaceNodes(
                        new ExpressionSyntax[] { name, call },
                        (node, _) => node == name ? IdentifierName("Then").WithTriviaFrom(name) : each);
                    break;
                default:
                    return null;
            }
        }

        // Do not remove comments attached to syntax that the rewrite discards.
        return SignificantTrivia(original).SequenceEqual(SignificantTrivia(replacement), StringComparer.Ordinal)
            ? new(FoamCodeFixesResources.StepCodeFixProvider_ComposeForEach_Title, original, replacement)
            : null;

        static IEnumerable<string> SignificantTrivia(SyntaxNode node)
            => node.DescendantTrivia()
                .Where(static trivia =>
                    trivia.Kind() is not (SyntaxKind.WhitespaceTrivia or SyntaxKind.EndOfLineTrivia)
                )
                .Select(static trivia => trivia.ToFullString());
    }

    private static Edit? KeepValue(SyntaxNode operand)
    {
        if (operand.Parent is ArgumentSyntax argument && argument.Expression == operand)
        {
            return RenameCombinator(argument, "Do", FoamCodeFixesResources.StepCodeFixProvider_KeepValue_Title);
        }

        return null;
    }

    private static Edit? RenameCombinator(ArgumentSyntax argument, string name, string title)
    {
        if (argument.NameColon is not null
            || argument.Parent
                is not ArgumentListSyntax
                {
                    Arguments.Count: 1,
                    Parent: InvocationExpressionSyntax
                    {
                        Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax identifier }
                    } invocation
                }
            || identifier.Identifier.ValueText != name)
        {
            return null;
        }

        return new(
            title,
            invocation,
            invocation.ReplaceNode(identifier, IdentifierName("Then").WithTriviaFrom(identifier)));
    }

    private static Edit? WrapStep(SyntaxNode operand, ExpressionSyntax? suggestion)
        => operand is ExpressionSyntax arm
        && suggestion is InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } arguments } call
        && AreEquivalent(arm, arguments[0].Expression)
            ? new(
                FoamCodeFixesResources.StepCodeFixProvider_WrapStep_Title,
                arm,
                call.ReplaceNode(arguments[0].Expression, arm.WithoutTrivia()).WithTriviaFrom(arm))
            : null;

    private static bool MatchesSuggestion(Diagnostic diagnostic, SyntaxNode replacement)
        => ReadSuggestion(diagnostic) is { } expression && AreEquivalent(replacement, expression);

    private static ExpressionSyntax? ReadSuggestion(Diagnostic diagnostic)
        => diagnostic.Properties.TryGetValue("foam.fix", out var code)
        && !string.IsNullOrWhiteSpace(code)
        && ParseExpression(code!) is { ContainsDiagnostics: false } expression
            ? expression
            : null;

    private sealed class Edit(string title, SyntaxNode original, SyntaxNode replacement)
    {
        public string Title { get; } = title;

        public SyntaxNode Original { get; } = original;

        public SyntaxNode Replacement { get; } = replacement;
    }
}
