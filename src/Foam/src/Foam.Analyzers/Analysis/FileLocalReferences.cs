using System.Collections.Immutable;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Analysis;

internal static class FileLocalReferences
{
    internal readonly record struct Candidates(HashSet<string>? Names, HashSet<string>? ExtensionMethods);

    internal readonly record struct StaticImport(INamedTypeSymbol Target, INamedTypeSymbol FileType);

    public static Candidates ReadCandidates(SyntaxTree tree, CancellationToken cancellationToken)
    {
        var unit = (CompilationUnitSyntax)tree.GetRoot(cancellationToken);
        HashSet<string>? names = null;
        HashSet<string>? extensionMethods = null;
        List<TypeDeclarationSyntax>? partials = null;
        CollectTypes(unit.Members, ref names, ref partials, ref extensionMethods);
        if (names is not null && partials is not null)
        {
            CollectOtherParts(unit.Members, partials, names, ref extensionMethods);
        }

        return new(names, extensionMethods);
    }

    public static bool UsesFileLocalType(
        SemanticModel model,
        UsingDirectiveSyntax directive,
        Candidates candidates,
        CancellationToken cancellationToken)
    {
        return FindInType(ReadUsingTarget(model, directive, candidates, cancellationToken)) is not null;
    }

    public static ImmutableArray<StaticImport> ReadOmittedStaticImports(
        SemanticModel model,
        MethodDeclarationSyntax method,
        Candidates candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Names is null)
        {
            return [];
        }

        ImmutableArray<StaticImport>.Builder? imports = null;
        for (var scope = method.Parent; scope is not null; scope = scope.Parent)
        {
            foreach (var directive in ReadUsings(scope))
            {
                if (directive.StaticKeyword.RawKind != 0
                    && directive.GlobalKeyword.RawKind == 0
                    && ReadUsingTarget(model, directive, candidates, cancellationToken) is INamedTypeSymbol target
                    && FindInType(target) is { } fileType)
                {
                    (imports ??= ImmutableArray.CreateBuilder<StaticImport>()).Add(new(target, fileType));
                }
            }
        }

        return imports is null ? [] : imports.ToImmutable();
    }

    private static ITypeSymbol? ReadUsingTarget(
        SemanticModel model,
        UsingDirectiveSyntax directive,
        Candidates candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Names is not { } names || !MightNameFileLocalType(directive, names))
        {
            return null;
        }

        return directive.Alias is not null
            ? (model.GetDeclaredSymbol(directive, cancellationToken) as IAliasSymbol)?.Target as ITypeSymbol
            : model.GetSymbolInfo(directive.NamespaceOrType!, cancellationToken).Symbol as ITypeSymbol;
    }

    private static bool MightNameFileLocalType(UsingDirectiveSyntax directive, HashSet<string> names)
    {
        if (directive.NamespaceOrType is not { } target)
        {
            return false;
        }

        foreach (var node in target.DescendantNodesAndSelf())
        {
            if (node is SimpleNameSyntax name
                && (
                    names.Contains(name.Identifier.ValueText)
                    || name is IdentifierNameSyntax && HasOuterUsingAlias(directive, name.Identifier.ValueText)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasOuterUsingAlias(UsingDirectiveSyntax directive, string name)
    {
        // An alias in the same scope is not visible to the directive. The existing symbol lookup
        // resolves any chain in outer scopes, including shadowing, without binding each link.
        for (var scope = directive.Parent?.Parent; scope is not null; scope = scope.Parent)
        {
            foreach (var outer in ReadUsings(scope))
            {
                if (outer.Alias?.Name.Identifier.ValueText == name)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static SyntaxList<UsingDirectiveSyntax> ReadUsings(SyntaxNode scope)
        => scope switch
        {
            CompilationUnitSyntax root => root.Usings,
            BaseNamespaceDeclarationSyntax ns => ns.Usings,
            _ => default
        };

    public static (SimpleNameSyntax Site, INamedTypeSymbol Type)? Find(
        SemanticModel model,
        MethodDeclarationSyntax method,
        EquatableArray<DiagnosticInfo> bindingErrors,
        CancellationToken cancellationToken,
        Candidates? candidates = null,
        IReadOnlyDictionary<int, string>? linkedInputs = null,
        ImmutableArray<StaticImport> omittedStaticImports = default)
    {
        var fileLocal = candidates ?? ReadCandidates(model.SyntaxTree, cancellationToken);
        var (names, extensionMethods) = fileLocal;
        if (names is null)
        {
            return null;
        }

        if (omittedStaticImports.IsDefault)
        {
            omittedStaticImports = ReadOmittedStaticImports(model, method, fileLocal, cancellationToken);
        }

        HashSet<string>? aliases = null;
        for (var parent = method.Parent; parent is not null; parent = parent.Parent)
        {
            foreach (var directive in ReadUsings(parent))
            {
                if (directive.Alias is { Name.Identifier.ValueText: var alias }
                    && MightNameFileLocalType(directive, names))
                {
                    (aliases ??= new(StringComparer.Ordinal)).Add(alias);
                }
            }
        }

        if (((SyntaxNode?)method.ExpressionBody?.Expression ?? method.Body) is not { } body)
        {
            return null;
        }

        foreach (var node in body.DescendantNodesAndSelf())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node is not SimpleNameSyntax name)
            {
                continue;
            }

            var identifier = name.Identifier.ValueText;
            var mightBeAlias = name is IdentifierNameSyntax && aliases?.Contains(identifier) == true;
            var mightBeMember =
                !omittedStaticImports.IsEmpty
                && name.Parent
                    is not (MemberAccessExpressionSyntax or MemberBindingExpressionSyntax or QualifiedNameSyntax);
            if ((!names.Contains(identifier) && !mightBeAlias && !mightBeMember)
                || IsAlreadyReported(name, bindingErrors))
            {
                continue;
            }

            if (mightBeAlias
                && model.GetAliasInfo((IdentifierNameSyntax)name, cancellationToken) is { Target: ITypeSymbol target }
                && FindInType(target) is { } aliased)
            {
                return (name, aliased);
            }

            var info = model.GetSymbolInfo(name, cancellationToken);
            if (FindFileType(info.Symbol, inspectTypeArguments: mightBeMember) is { } type)
            {
                return (name, type);
            }

            // An unbound composition input can prevent overload resolution for a copied call.
            if (info.Symbol is null && !info.CandidateSymbols.IsEmpty)
            {
                var candidatesForName = info.CandidateSymbols;
                var candidate = FindFileType(candidatesForName[0], inspectTypeArguments: mightBeMember);
                for (var i = 1; candidate is not null && i < candidatesForName.Length; i++)
                {
                    if (!SymbolEqualityComparer.Default.Equals(
                            candidate,
                            FindFileType(candidatesForName[i], inspectTypeArguments: mightBeMember)))
                    {
                        candidate = null;
                    }
                }
                if (candidate is not null)
                {
                    return (name, candidate);
                }

                if (mightBeMember
                    && FindOnLinkedArguments(
                        model,
                        name,
                        candidatesForName,
                        omittedStaticImports,
                        linkedInputs,
                        cancellationToken)
                        is { } imported)
                {
                    return (name, imported);
                }
            }

            if (info.Symbol is null
                && info.CandidateSymbols.IsEmpty
                && linkedInputs is not null
                && extensionMethods?.Contains(name.Identifier.ValueText) == true
                && FindOnLinkedReceiver(model, name, linkedInputs, cancellationToken) is { } rebound)
            {
                return (name, rebound);
            }
        }

        return null;
    }

    private static INamedTypeSymbol? FindOnLinkedArguments(
        SemanticModel model,
        SimpleNameSyntax name,
        ImmutableArray<ISymbol> candidates,
        ImmutableArray<StaticImport> omittedStaticImports,
        IReadOnlyDictionary<int, string>? linkedInputs,
        CancellationToken cancellationToken)
    {
        INamedTypeSymbol? omitted = null;
        foreach (var candidate in candidates)
        {
            if (FindOmittedImport(candidate, omittedStaticImports) is { } fileType)
            {
                omitted = fileType;
                break;
            }
        }
        if (omitted is null
            || linkedInputs is null
            || name.Parent is not InvocationExpressionSyntax call
            || call.Expression != name)
        {
            return omitted;
        }

        Dictionary<IdentifierNameSyntax, string>? replacements = null;
        foreach (var node in call.ArgumentList.DescendantNodes())
        {
            if (node is IdentifierNameSyntax use
                && ReadLinkedType(model, use, linkedInputs, cancellationToken) is { } type)
            {
                (replacements ??= new())[use] = type;
            }
        }
        if (replacements is null)
        {
            return omitted;
        }

        // Bind the full call once, while both imports are still in scope.
        var probe = call.ReplaceNodes(replacements.Keys, (use, _) => TypedArgument(replacements[use]));
        var binding = model.GetSpeculativeSymbolInfo(call.SpanStart, probe, SpeculativeBindingOption.BindAsExpression);

        // A local inferred from a linked input can still be error-typed after substitution.
        return binding.Symbol is null ? omitted : FindOmittedImport(binding.Symbol, omittedStaticImports);
    }

    private static INamedTypeSymbol? FindOmittedImport(ISymbol? member, ImmutableArray<StaticImport> imports)
    {
        if (member?.ContainingType is not { } owner)
        {
            return null;
        }

        foreach (var import in imports)
        {
            if (SymbolEqualityComparer.Default.Equals(owner, import.Target))
            {
                return import.FileType;
            }
        }

        return null;
    }

    private static ExpressionSyntax TypedArgument(string linkedType)
        // A bare default(int) would allow constant-only conversions that the slot cannot use.
        => SyntaxFactory.ParenthesizedExpression(
            SyntaxFactory.ConditionalExpression(
                SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression),
                SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(linkedType)),
                SyntaxFactory.ThrowExpression(SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression))));

    private static INamedTypeSymbol? FindOnLinkedReceiver(
        SemanticModel model,
        SimpleNameSyntax name,
        IReadOnlyDictionary<int, string> linkedInputs,
        CancellationToken cancellationToken)
    {
        if (name.Parent is not { Parent: InvocationExpressionSyntax call } access
            || call.Expression != access)
        {
            return null;
        }

        var root = ReceiverRoot((ExpressionSyntax)access);
        var conditional = root is MemberBindingExpressionSyntax or ElementBindingExpressionSyntax
            ? FindConditionalAccess(call)
            : null;
        if ((conditional is null ? root : ReceiverRoot(conditional.Expression)) is not IdentifierNameSyntax receiver)
        {
            return null;
        }

        if (ReadLinkedType(model, receiver, linkedInputs, cancellationToken) is not { } linkedType)
        {
            return null;
        }

        // Rebind the full invocation so a competing overload can still win.
        var typedReceiver = SyntaxFactory.DefaultExpression(SyntaxFactory.ParseTypeName(linkedType));
        var probe = conditional is null
            ? call.ReplaceNode(receiver, typedReceiver)
            : call.ReplaceNode(
                root,
                BindConditionalReceiver(root, conditional.Expression.ReplaceNode(receiver, typedReceiver)));
        var info = model.GetSpeculativeSymbolInfo(
            conditional?.SpanStart ?? call.SpanStart,
            probe,
            SpeculativeBindingOption.BindAsExpression);
        return FindFileType(info.Symbol);
    }

    private static string? ReadLinkedType(
        SemanticModel model,
        IdentifierNameSyntax use,
        IReadOnlyDictionary<int, string> linkedInputs,
        CancellationToken cancellationToken)
    {
        var input = model.GetSymbolInfo(use, cancellationToken).Symbol;
        if (input is not (IParameterSymbol { Type.TypeKind: TypeKind.Error } or IRangeVariableSymbol)
            || input.Locations.Length != 1
            || input.Locations[0].SourceTree != use.SyntaxTree
            || !linkedInputs.TryGetValue(input.Locations[0].SourceSpan.Start, out var linkedType)
            || input is IRangeVariableSymbol
                && model.GetTypeInfo(use, cancellationToken).Type is { TypeKind: not TypeKind.Error })
        {
            return null;
        }

        return linkedType;
    }

    private static ExpressionSyntax ReceiverRoot(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (expression)
            {
                case MemberAccessExpressionSyntax member:
                    expression = member.Expression;
                    break;
                case ElementAccessExpressionSyntax element:
                    expression = element.Expression;
                    break;
                case InvocationExpressionSyntax invocation:
                    expression = invocation.Expression;
                    break;
                case ParenthesizedExpressionSyntax parentheses:
                    expression = parentheses.Expression;
                    break;
                case PostfixUnaryExpressionSyntax suppression
                    when suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expression = suppression.Operand;
                    break;
                default:
                    return expression;
            }
        }
    }

    private static ExpressionSyntax BindConditionalReceiver(ExpressionSyntax binding, ExpressionSyntax receiver)
    {
        // Like ?., this gives the binding an underlying T receiver for Nullable<T>.
        var nonNull = SyntaxFactory.ParenthesizedExpression(
            SyntaxFactory.BinaryExpression(
                SyntaxKind.CoalesceExpression,
                receiver,
                SyntaxFactory.ThrowExpression(SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression))));
        return binding is MemberBindingExpressionSyntax member
            ? SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, nonNull, member.Name)
            : SyntaxFactory.ElementAccessExpression(nonNull, ((ElementBindingExpressionSyntax)binding).ArgumentList);
    }

    private static ConditionalAccessExpressionSyntax? FindConditionalAccess(InvocationExpressionSyntax call)
    {
        // Follow only the postfix spine of this binding, never arguments or other receivers.
        ExpressionSyntax current = call;
        while (true)
        {
            switch (current.Parent)
            {
                case ConditionalAccessExpressionSyntax conditional when conditional.WhenNotNull == current:
                    return conditional;
                case ConditionalAccessExpressionSyntax conditional when conditional.Expression == current:
                    current = conditional;
                    break;
                case MemberAccessExpressionSyntax member when member.Expression == current:
                    current = member;
                    break;
                case InvocationExpressionSyntax invocation when invocation.Expression == current:
                    current = invocation;
                    break;
                case ElementAccessExpressionSyntax element when element.Expression == current:
                    current = element;
                    break;
                case PostfixUnaryExpressionSyntax suppression
                    when suppression.Operand == current
                        && suppression.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    current = suppression;
                    break;
                default:
                    return null;
            }
        }
    }

    private static bool IsAlreadyReported(SimpleNameSyntax name, EquatableArray<DiagnosticInfo> diagnostics)
    {
        foreach (var issue in diagnostics)
        {
            if ((issue.DescriptorId == Errors.UnknownErrorType.Id || issue.DescriptorId == Errors.TypeCannotBeNamed.Id)
                && issue.Location.Path == name.SyntaxTree.FilePath
                && issue.Location.Span.Contains(name.Span))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectTypes(
        SyntaxList<MemberDeclarationSyntax> members,
        ref HashSet<string>? names,
        ref List<TypeDeclarationSyntax>? partials,
        ref HashSet<string>? extensionMethods)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case BaseNamespaceDeclarationSyntax ns:
                    CollectTypes(ns.Members, ref names, ref partials, ref extensionMethods);
                    break;
                case BaseTypeDeclarationSyntax type when type.Modifiers.Any(SyntaxKind.FileKeyword):
                    CollectType(type, names ??= new(StringComparer.Ordinal));
                    if (type is TypeDeclarationSyntax part)
                    {
                        CollectExtensionMethods(part, ref extensionMethods);
                        if (part.Modifiers.Any(SyntaxKind.PartialKeyword))
                        {
                            (partials ??= []).Add(part);
                        }
                    }
                    break;
                case DelegateDeclarationSyntax type when type.Modifiers.Any(SyntaxKind.FileKeyword):
                    (names ??= new(StringComparer.Ordinal)).Add(type.Identifier.ValueText);
                    break;
            }
        }
    }

    private static void CollectOtherParts(
        SyntaxList<MemberDeclarationSyntax> members,
        List<TypeDeclarationSyntax> partials,
        HashSet<string> names,
        ref HashSet<string>? extensionMethods)
    {
        foreach (var member in members)
        {
            if (member is BaseNamespaceDeclarationSyntax ns)
            {
                CollectOtherParts(ns.Members, partials, names, ref extensionMethods);
            }
            else if (member is TypeDeclarationSyntax type
                && type.Modifiers.Any(SyntaxKind.PartialKeyword)
                && !type.Modifiers.Any(SyntaxKind.FileKeyword))
            {
                string? namespaceName = null;
                foreach (var part in partials)
                {
                    if (part.Identifier.ValueText == type.Identifier.ValueText
                        && part.Arity == type.Arity
                        && (namespaceName ??= GetNamespaceName(type.Parent)) == GetNamespaceName(part.Parent))
                    {
                        // The recursive collector also visits nested partial declarations in this part.
                        CollectType(type, names);
                        CollectExtensionMethods(type, ref extensionMethods);
                        break;
                    }
                }
            }
        }
    }

    private static string GetNamespaceName(SyntaxNode? node)
    {
        if (node is not BaseNamespaceDeclarationSyntax ns)
        {
            return "";
        }

        var name = GetName(ns.Name);
        var prefix = GetNamespaceName(ns.Parent);
        return prefix.Length == 0 ? name : prefix + "." + name;

        static string GetName(NameSyntax name)
            => name is QualifiedNameSyntax qualified
                ? GetName(qualified.Left) + "." + qualified.Right.Identifier.ValueText
                : name.GetFirstToken().ValueText;
    }

    private static void CollectExtensionMethods(TypeDeclarationSyntax type, ref HashSet<string>? extensionMethods)
    {
        foreach (var member in type.Members)
        {
            if (member is MethodDeclarationSyntax method
                && method.ParameterList.Parameters.Count != 0
                && method.ParameterList.Parameters[0].Modifiers.Any(SyntaxKind.ThisKeyword))
            {
                (extensionMethods ??= new(StringComparer.Ordinal)).Add(method.Identifier.ValueText);
            }
            else if (member is ExtensionBlockDeclarationSyntax extension)
            {
                foreach (var extensionMember in extension.Members)
                {
                    if (extensionMember is MethodDeclarationSyntax extensionMethod)
                    {
                        (extensionMethods ??= new(StringComparer.Ordinal)).Add(extensionMethod.Identifier.ValueText);
                    }
                }
            }
        }
    }

    private static void CollectType(BaseTypeDeclarationSyntax type, HashSet<string> names)
    {
        if (type.Identifier.ValueText is { Length: > 0 } name)
        {
            names.Add(name);
        }

        switch (type)
        {
            case TypeDeclarationSyntax declaration:
                CollectMembers(declaration.Members, names);
                break;
            case EnumDeclarationSyntax enumeration:
                foreach (var member in enumeration.Members)
                {
                    names.Add(member.Identifier.ValueText);
                }
                break;
        }
    }

    private static void CollectMembers(SyntaxList<MemberDeclarationSyntax> members, HashSet<string> names)
    {
        foreach (var member in members)
        {
            switch (member)
            {
                case MethodDeclarationSyntax method:
                    names.Add(method.Identifier.ValueText);
                    break;
                case PropertyDeclarationSyntax property:
                    names.Add(property.Identifier.ValueText);
                    break;
                case EventDeclarationSyntax @event:
                    names.Add(@event.Identifier.ValueText);
                    break;
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                    {
                        names.Add(variable.Identifier.ValueText);
                    }
                    break;
                case ExtensionBlockDeclarationSyntax extension:
                    CollectMembers(extension.Members, names);
                    break;
                case BaseTypeDeclarationSyntax type:
                    CollectType(type, names);
                    break;
                case DelegateDeclarationSyntax type:
                    names.Add(type.Identifier.ValueText);
                    break;
            }
        }
    }

    private static INamedTypeSymbol? FindFileType(ISymbol? symbol, bool inspectTypeArguments = false)
    {
        if (symbol is IAliasSymbol alias)
        {
            return FindInType(alias.Target as ITypeSymbol);
        }
        if (symbol is IMethodSymbol { ReducedFrom: { } method })
        {
            symbol = method;
        }

        var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
        if (inspectTypeArguments)
        {
            return FindInType(type);
        }

        for (; type is not null; type = type.ContainingType)
        {
            if (type.IsFileLocal)
            {
                return type;
            }
        }

        return null;
    }

    private static INamedTypeSymbol? FindInType(ITypeSymbol? type)
    {
        switch (type)
        {
            case INamedTypeSymbol { IsFileLocal: true } local:
                return local;
            case INamedTypeSymbol named:
                if (FindInType(named.ContainingType) is { } parent)
                {
                    return parent;
                }
                foreach (var argument in named.TypeArguments)
                {
                    if (FindInType(argument) is { } fileType)
                    {
                        return fileType;
                    }
                }
                break;
            case IArrayTypeSymbol array:
                return FindInType(array.ElementType);
            case IPointerTypeSymbol pointer:
                return FindInType(pointer.PointedAtType);
            case IFunctionPointerTypeSymbol pointer:
                if (FindInType(pointer.Signature.ReturnType) is { } returnType)
                {
                    return returnType;
                }
                foreach (var parameter in pointer.Signature.Parameters)
                {
                    if (FindInType(parameter.Type) is { } fileType)
                    {
                        return fileType;
                    }
                }
                break;
        }

        return null;
    }
}
