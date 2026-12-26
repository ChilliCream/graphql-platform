using System.Runtime.CompilerServices;
using Foam.Analyzers.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Filters;

/// <summary>
/// Inputs that can affect binding in another file. The edited file itself is always
/// inspected again, even when only the body of Execute changed.
/// </summary>
internal sealed class DeclarationSurface
{
    private readonly string? _assemblyName;
    private readonly CompilationOptions _options;
    private readonly MetadataReference[] _references;
    private readonly SyntaxTree[] _trees;
    private readonly ConditionalWeakTable<SyntaxTree, SyntaxTree> _equivalentTrees = new();

    public DeclarationSurface(Compilation compilation)
    {
        _assemblyName = compilation.AssemblyName;
        _options = compilation.Options;
        _references = compilation.References.ToArray();
        _trees = compilation.SyntaxTrees.ToArray();
    }

    public static IEqualityComparer<DeclarationSurface> Comparer { get; } = new SurfaceComparer();

    public DeclarationInspectionCache CreateInspectionCache() => new(_equivalentTrees);

    private sealed class SurfaceComparer : IEqualityComparer<DeclarationSurface>
    {
        public bool Equals(DeclarationSurface? x, DeclarationSurface? y)
        {
            if (ReferenceEquals(x, y))
            {
                return true;
            }

            if (x is null
                || y is null
                || x._assemblyName != y._assemblyName
                || !x._options.Equals(y._options)
                || x._trees.Length != y._trees.Length
                || x._references.Length != y._references.Length)
            {
                return false;
            }

            for (var i = 0; i < x._references.Length; i++)
            {
                if (!ReferenceEquals(x._references[i], y._references[i]))
                {
                    return false;
                }
            }

            for (var i = 0; i < x._trees.Length; i++)
            {
                var before = x._trees[i];
                var after = y._trees[i];
                if (before != after && !x.HasSameDeclarations(before, after))
                {
                    return false;
                }
            }

            return true;
        }

        public int GetHashCode(DeclarationSurface obj) => obj._trees.Length;
    }

    private bool HasSameDeclarations(SyntaxTree before, SyntaxTree after)
    {
        // Roslyn retains the first equal surface. Without this check a session
        // editing many files compares every previously edited tree on every pass.
        if (_equivalentTrees.TryGetValue(after, out var original) && original == before)
        {
            return true;
        }

        if (before.FilePath != after.FilePath
            || !before.Options.Equals(after.Options)
            || before.Options.Kind != SourceCodeKind.Regular
            || !CanCompare(before)
            || !CanCompare(after)
            || !before.IsEquivalentTo(after, topLevel: true)
            || !HasSameValues(before, after))
        {
            return false;
        }

        RememberEquivalentTree(before, after);
        return true;
    }

    // Roslyn leaves out the value of a plain field, and then every other value in the rest of the file. The value of a
    // constant, an enum member or an optional parameter can change what a call in another file binds to.
    private static bool HasSameValues(SyntaxTree before, SyntaxTree after)
    {
        var declarations = ReadValueDeclarations(before);
        var others = ReadValueDeclarations(after);
        return declarations.Length == others.Length
            && declarations
                .Zip(others, static (declaration, other) => SyntaxFactory.AreEquivalent(declaration, other))
                .All(static isSame => isSame);
    }

    private static SyntaxNode[] ReadValueDeclarations(SyntaxTree tree)
        => tree.GetRoot()
            .DescendantNodes(static node =>
                node is not (BlockSyntax or ArrowExpressionClauseSyntax or EqualsValueClauseSyntax)
            )
            .Where(static node =>
                node is ParameterSyntax or EnumMemberDeclarationSyntax
                || node is FieldDeclarationSyntax field && field.Modifiers.Any(SyntaxKind.ConstKeyword)
            )
            .ToArray();

    private void RememberEquivalentTree(SyntaxTree before, SyntaxTree after)
        => _equivalentTrees.GetValue(after, _ => before);

    private static bool CanCompare(SyntaxTree tree)
    {
        var root = (CompilationUnitSyntax)tree.GetRoot();
        if (root.ContainsDirectives || root.Members.Any(static member => member is GlobalStatementSyntax))
        {
            return false;
        }

        // A missing token in an expression is common during typing. Only allow
        // recovery inside a delimited method body. The caller still compares
        // all declarations and the edited tree is always inspected again.
        return !root.ContainsDiagnostics
            || tree.GetDiagnostics().All(d => IsInsideMethodBody(root, d.Location.SourceSpan));
    }

    private static bool IsInsideMethodBody(CompilationUnitSyntax root, TextSpan span)
    {
        var method = root.FindToken(span.Start).Parent?.FirstAncestorOrSelf<MethodDeclarationSyntax>();
        if (method?.Body is { OpenBraceToken.IsMissing: false, CloseBraceToken.IsMissing: false } block)
        {
            return span.Start >= block.OpenBraceToken.Span.End && span.End <= block.CloseBraceToken.Span.End;
        }

        // A missing closing parenthesis can be reported on the following semicolon.
        return method?.ExpressionBody is { ArrowToken.IsMissing: false } expression
            && !method.SemicolonToken.IsMissing
            && span.Start >= expression.ArrowToken.Span.End
            && span.End <= method.SemicolonToken.Span.End;
    }
}
