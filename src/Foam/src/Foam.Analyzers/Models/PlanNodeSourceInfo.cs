using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Models;

/// <summary>
/// The authored method and its lexical scopes, detached from the compilation.
/// </summary>
internal sealed record PlanNodeSourceInfo(
    string Method,
    int Start,
    string Path,
    (int Line, int Column) Position,
    bool AnnotationsEnabled,
    bool WarningsEnabled)
{
    // The name generated for a wrapper's child starts with this.
    public const string ChildName = "__child";

    // The authored identifiers a generated child name has to avoid.
    public EquatableArray<string> ChildNames { get; init; }

    public EquatableArray<string> Scope { get; init; }

    public EquatableArray<string> ExternAliasNames { get; init; }

    public int NamespaceDepth { get; init; }

    public EquatableArray<string> MemberNames { get; init; }

    // What the method text alone does not show about each identifier of a condition: the variables and
    // members it can tell C# about, which an attribute may name without the condition mentioning them,
    // and how to reach a member, or a type that a pattern names, when a parameter takes its name. An empty
    // qualifier says that the parameter takes the name and that nothing qualifies it.
    public EquatableArray<(int Start, string? Name, string? Qualifier)> ConditionNames { get; init; }

    // The identifiers that depend on a variable declared in the method, and where that variable is declared.
    // A copy takes its parameters from this list, so it never reads a member or another variable.
    public EquatableArray<VariableReadInfo> References { get; init; }

    public EquatableArray<(TextSpan Span, int Input)> ParameterReferences { get; init; }

    public int Line => Position.Line;

    public int Column => Position.Column;

    public string? OriginalPath { get; init; }

    // The method-relative spans below are what keeps lowering from copying the method, and its name.

    // The first directive in the method, else the first error of its syntax.
    public TextSpan? DirectiveOrErrorSpan { get; init; }

    // A block body that is more than one return statement: its first statement, or the empty block.
    public TextSpan? StatementsBeforeReturnSpan { get; init; }

    public TextSpan NameSpan { get; init; }

    private static EquatableArray<string> ReadChildNames(MethodDeclarationSyntax method, string text)
    {
        if (text.IndexOf(ChildName, StringComparison.Ordinal) < 0 && !CanHideAName(text))
        {
            return default;
        }

        return new(
            method
                .DescendantTokens()
                .Where(static token => token.IsKind(SyntaxKind.IdentifierToken))
                .Select(static token => token.ValueText)
                .Where(static name => name.StartsWith(ChildName, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static name => name, StringComparer.Ordinal));
    }

    // A unicode escape can spell a name that the text does not contain. So can a formatting
    // character, which C# drops from a name and which is never ASCII.
    private static bool CanHideAName(string text)
    {
        foreach (var character in text)
        {
            if (character is '\\' or >= '\u0080')
            {
                return true;
            }
        }
        return false;
    }

    private static TextSpan? ReadDirectiveOrError(MethodDeclarationSyntax method)
    {
        if (method.ContainsDirectives)
        {
            foreach (var trivia in method.DescendantTrivia())
            {
                if (trivia.IsDirective)
                {
                    return trivia.Span;
                }
            }
        }
        return method.ContainsDiagnostics ? method.GetDiagnostics().First().Location.SourceSpan : null;
    }

    private static TextSpan? ReadStatementsBeforeReturn(MethodDeclarationSyntax method, int start)
        => method.Body is { } body
        && (body.Statements.Count != 1 || body.Statements[0] is not ReturnStatementSyntax { Expression: not null })
            ? Relative(body.Statements.FirstOrDefault()?.Span ?? body.Span, start)
            : null;

    private static TextSpan Relative(TextSpan span, int start) => new(span.Start - start, span.Length);

    private static IEnumerable<(int Start, string? Name, string? Qualifier)> ReadConditionNames(
        MethodDeclarationSyntax method,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        foreach (
            var identifier in method
                .DescendantNodes()
                .SelectMany(ReadTests)
                .SelectMany(static test => test.DescendantNodesAndSelf())
                .OfType<SimpleNameSyntax>()
                .Distinct())
        {
            var start = identifier.SpanStart - method.SpanStart;
            var symbol = model.GetSymbolInfo(identifier, cancellationToken).Symbol;
            // Another generator may add the member an unbound identifier means, so it counts as one.
            var name = symbol
                is null
                    or ILocalSymbol
                    or IParameterSymbol
                    or IRangeVariableSymbol
                    or IFieldSymbol { IsConst: false }
                    or IPropertySymbol
                    or IEventSymbol
                ? identifier.Identifier.ValueText
                : null;
            var qualifier =
                symbol is INamedTypeSymbol or INamespaceSymbol
                    ? ReadPatternQualifier(identifier, symbol, model, cancellationToken)
                : symbol
                    is not (
                        IFieldSymbol
                        or IPropertySymbol
                        or IEventSymbol
                        or IMethodSymbol { MethodKind: MethodKind.Ordinary })
                    ? null
                : IsNameOfArgument(identifier) && identifier.FirstAncestorOrSelf<ConstantPatternSyntax>() is not null
                    ? null
                : symbol.IsStatic ? symbol.ContainingType.ToMinimalDisplayString(model, identifier.SpanStart) + "."
                : "this.";
            yield return (start, name, qualifier);
            foreach (var member in ReadNotNullMembers(symbol))
            {
                yield return (start, member, null);
            }
        }

        // The parts of a conditional or a switch that decide which branch runs.
        static IEnumerable<SyntaxNode> ReadTests(SyntaxNode node)
            => node switch
            {
                ConditionalExpressionSyntax conditional => [conditional.Condition],
                SwitchExpressionSyntax match => [match.GoverningExpression],
                SwitchExpressionArmSyntax { WhenClause: { } guard } arm => [arm.Pattern, guard],
                SwitchExpressionArmSyntax arm => [arm.Pattern],
                _ => []
            };
    }

    // Where a pattern names a constant or a type, C# takes a variable of the first name instead of the type or
    // namespace. An alias is no member of anything that could qualify it.
    private static string? ReadPatternQualifier(
        SimpleNameSyntax name,
        ISymbol symbol,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (name is not IdentifierNameSyntax identifier
            || !ProjectionNames.IsUnqualifiedName(identifier)
            || IsNameOfArgument(identifier)
            || !NamesPatternValue(identifier, model, cancellationToken))
        {
            return null;
        }

        return model.GetAliasInfo(identifier, cancellationToken) is not null ? ""
            : symbol.ContainingType is { } type ? type.TypeName() + "."
            : symbol.NamespaceName() is { Length: > 0 } container ? $"global::{container}." : "global::";
    }

    private static bool NamesPatternValue(
        IdentifierNameSyntax identifier,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (identifier.FirstAncestorOrSelf<ConstantPatternSyntax>() is not null)
        {
            return !SyntaxFacts.IsInTypeOnlyContext(identifier);
        }

        // `value is Type.Constant` reads as a type.
        NameSyntax name = identifier;
        while (name.Parent is QualifiedNameSyntax qualified)
        {
            name = qualified;
        }
        return name != identifier && model.GetSymbolInfo(name, cancellationToken).Symbol is IFieldSymbol;
    }

    // In a pattern, only nameof has an argument. It gives the same text whatever the name means.
    private static bool IsNameOfArgument(SimpleNameSyntax name) => name.Parent is ArgumentSyntax;

    // The members that [MemberNotNull] and [MemberNotNullWhen] name, also on an overridden declaration.
    private static IEnumerable<string> ReadNotNullMembers(ISymbol? symbol)
    {
        while (symbol is IPropertySymbol or IMethodSymbol)
        {
            var attributes = symbol.GetAttributes();
            if (symbol is IPropertySymbol { GetMethod: { } getter })
            {
                attributes = attributes.AddRange(getter.GetAttributes());
            }
            foreach (var attribute in attributes)
            {
                if (attribute.AttributeClass is not { Name: "MemberNotNullAttribute" or "MemberNotNullWhenAttribute" })
                {
                    continue;
                }
                foreach (var argument in attribute.ConstructorArguments)
                {
                    // A null array has no values to enumerate.
                    if (argument.IsNull)
                    {
                        continue;
                    }

                    foreach (var value in argument.Kind == TypedConstantKind.Array ? argument.Values : [argument])
                    {
                        if (value.Value is string name)
                        {
                            yield return name;
                        }
                    }
                }
            }
            symbol = symbol switch
            {
                IPropertySymbol property => property.OverriddenProperty,
                IMethodSymbol method => method.OverriddenMethod,
                _ => null
            };
        }
    }

    private static IEnumerable<VariableReadInfo> ReadReferences(
        MethodDeclarationSyntax method,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (ProjectionNames.ReadDeclarations(method) is not { } declarations)
        {
            yield break;
        }

        foreach (var identifier in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            // Only a name that the method declares can mean one of its variables.
            if (declarations.ContainsKey(identifier.Identifier.ValueText)
                && VariableReferences.Find(model, identifier, cancellationToken) is { } reference
                && method.Span.Contains(reference.Declaration)
                && !method.ParameterList.Span.Contains(reference.Declaration))
            {
                yield return new(
                    Relative(identifier.Span, method.SpanStart),
                    identifier.Identifier.ValueText,
                    reference.Declaration - method.SpanStart)
                {
                    IsRequired = reference.IsRequired,
                    NamesType = reference.NamesType,
                    NeedsDeclaration = reference.NeedsDeclaration
                };
            }
        }
    }

    private static IEnumerable<(TextSpan Span, int Input)> ReadParameterReferences(
        MethodDeclarationSyntax method,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        if (model.GetDeclaredSymbol(method, cancellationToken) is not { Parameters.Length: > 0 } symbol)
        {
            yield break;
        }

        foreach (var identifier in method.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            if (VariableReferences.IsVariableName(identifier)
                && model.GetSymbolInfo(identifier, cancellationToken).Symbol is IParameterSymbol parameter
                && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, symbol))
            {
                yield return (Relative(identifier.Span, method.SpanStart), parameter.Ordinal);
            }
        }
    }

    public static PlanNodeSourceInfo Read(
        MethodDeclarationSyntax method,
        INamedTypeSymbol owner,
        SemanticModel model,
        CancellationToken cancellationToken)
    {
        var scope = new List<string>();
        List<string>? aliases = null;
        var depth = 0;
        FileLocalReferences.Candidates? fileLocal = null;
        foreach (var node in method.Ancestors().Reverse())
        {
            switch (node)
            {
                case CompilationUnitSyntax unit:
                    AddDirectives(unit.Externs, unit.Usings);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    scope.Add("namespace " + ns.Name);
                    scope.Add("{");
                    AddDirectives(ns.Externs, ns.Usings);
                    depth++;
                    break;
            }
        }
        var source = method.GetLocation().GetMappedLineSpan();
        var members = new SortedSet<string>(StringComparer.Ordinal);
        for (var type = owner; type is not null; type = type.BaseType)
        {
            members.UnionWith(type.MemberNames);
        }
        members.UnionWith(owner.TypeParameters.Select(static type => type.Name));
        members.Add(owner.Name);
        var nullable = model.GetNullableContext(method.SpanStart);
        var text = method.SyntaxTree.GetText(cancellationToken).ToString(method.Span);
        // A method with errors or directives is parsed again on its own, so that the obstacle reported is that of
        // its text under the newest language version and without symbols, whatever surrounds it.
        var isParsedAlone = method.ContainsDiagnostics || method.ContainsDirectives;
        var copied = isParsedAlone
            ? SyntaxFactory.ParseMemberDeclaration(
                text,
                options: CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview))
                as MethodDeclarationSyntax
            : method;
        var copiedStart = isParsedAlone ? 0 : method.SpanStart;
        return new(
            text,
            method.SpanStart,
            source.Path,
            (source.StartLinePosition.Line, source.StartLinePosition.Character),
            (nullable & NullableContext.AnnotationsEnabled) != 0,
            (nullable & NullableContext.WarningsEnabled) != 0)
        {
            // Text that is no method on its own cannot be copied either.
            DirectiveOrErrorSpan = copied is null ? default(TextSpan) : ReadDirectiveOrError(copied),
            StatementsBeforeReturnSpan = copied is null ? null : ReadStatementsBeforeReturn(copied, copiedStart),
            NameSpan = copied is null ? default : Relative(copied.Identifier.Span, copiedStart),
            Scope = new(scope),
            ExternAliasNames = aliases is null ? default : new(aliases),
            NamespaceDepth = depth,
            MemberNames = new(members),
            ChildNames = ReadChildNames(method, text),
            ConditionNames = new(ReadConditionNames(method, model, cancellationToken)),
            References = new(ReadReferences(method, model, cancellationToken)),
            ParameterReferences =
                method.ParameterList.Parameters.Count == 0
                    ? default
                    : new(ReadParameterReferences(method, model, cancellationToken)),
            OriginalPath = method.SyntaxTree.FilePath
        };

        void AddDirectives(SyntaxList<ExternAliasDirectiveSyntax> externs, SyntaxList<UsingDirectiveSyntax> usings)
        {
            foreach (var directive in externs)
            {
                scope.Add(directive.ToString());
                (aliases ??= []).Add(CSharpIdentifier.Escape(directive.Identifier.ValueText));
            }
            foreach (var directive in usings)
            {
                if (directive.GlobalKeyword.RawKind != 0)
                {
                    continue;
                }

                fileLocal ??= FileLocalReferences.ReadCandidates(method.SyntaxTree, cancellationToken);
                if (!FileLocalReferences.UsesFileLocalType(model, directive, fileLocal.Value, cancellationToken))
                {
                    scope.Add(directive.ToString());
                }
            }
        }
    }
}
