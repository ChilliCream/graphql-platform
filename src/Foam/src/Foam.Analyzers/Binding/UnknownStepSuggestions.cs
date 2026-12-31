using System.Runtime.CompilerServices;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Binding;

/// <summary>
/// Finds spelling and import suggestions for unresolved calls in a composition.
/// </summary>
internal sealed class UnknownStepSuggestions
{
    private const int MaxDistance = 2;
    private static readonly ConditionalWeakTable<Compilation, UnknownStepSuggestions> s_cache = new();
    private readonly Compilation _compilation;
    private readonly List<Candidate> _candidates = [];

    private UnknownStepSuggestions(
        Compilation compilation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
    {
        _compilation = compilation;
        foreach (var scope in Namespaces(compilation.Assembly.GlobalNamespace, cancellationToken))
        {
            ReadSource(scope);
        }

        void ReadSource(INamespaceOrTypeSymbol scope)
        {
            foreach (var record in scope.GetTypeMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (record is { IsRecord: true, IsAbstract: false, IsFileLocal: false, IsRefLikeType: false }
                    && (!record.IsValueType || record.IsReadOnly)
                    && record.Name is not ("Steps" or "StepExtensions")
                    && record.GetFactoryAccessibility() != Accessibility.Private
                    && record.HasAttribute(symbols.StepAttribute)
                    && StepConstructorInspector.FindSourceConstructor(record, cancellationToken) is { } constructor)
                {
                    _candidates.Add(
                        new(
                            record,
                            constructor,
                            IsSource: true,
                            CanQualify: true,
                            IsWrapper: HasChild(constructor, symbols)));
                }
                if (record is { Arity: 0, IsFileLocal: false }
                    && record.TypeKind is TypeKind.Class or TypeKind.Struct)
                {
                    ReadSource(record);
                }
            }
        }

        foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
        {
            if (!assembly.Modules.Any(static module => module.ReferencedAssemblies.Any(static r => r.Name == "Foam")))
            {
                continue;
            }
            var aliases = compilation.GetMetadataReference(assembly)?.Properties.Aliases ?? default;
            var canQualify = aliases.IsDefaultOrEmpty || aliases.Contains("global");
            foreach (var scope in Namespaces(assembly.GlobalNamespace, cancellationToken))
            {
                foreach (var factory in scope.GetTypeMembers())
                {
                    var grouped = factory.Name.EndsWith("Extensions", StringComparison.Ordinal);
                    if (!factory.IsStatic
                        || factory.Arity != 0
                        || !grouped && factory.Name != "Steps")
                    {
                        continue;
                    }

                    var members = grouped
                        ? factory
                            .GetTypeMembers()
                            .Where(static type => type.IsExtension)
                            .SelectMany(static type => type.GetMembers())
                        : factory.GetMembers();
                    foreach (var method in members.OfType<IMethodSymbol>())
                    {
                        if (method.IsStatic
                            && method.HasAttribute(symbols.StepFactoryAttribute)
                            && method.ReturnType is INamedTypeSymbol record
                            && record.Name == method.Name
                            && record.Arity == method.Arity
                            && SymbolEqualityComparer.Default.Equals(record.ContainingNamespace, scope)
                            && record.HasAttribute(symbols.StepContractAttribute)
                            && (!grouped || record.GetStepGroup()?.FactoryClass == factory.Name)
                            && compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                        {
                            _candidates.Add(
                                new(
                                    record,
                                    method,
                                    IsSource: false,
                                    CanQualify: canQualify,
                                    IsWrapper: HasChild(method, symbols)));
                        }
                    }
                }
            }
        }
    }

    public DiagnosticInfo Build(
        SyntaxToken identifier,
        INamedTypeSymbol owner,
        IEnumerable<FactoryReceiverInfo> imports,
        ExpressionSyntax expression,
        CancellationToken cancellationToken)
    {
        var name = identifier.ValueText;
        var scopes = imports.ToArray();
        var best = new List<Candidate>();
        var bestDistance = MaxDistance;
        foreach (var candidate in _candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var distance = Distance(name, candidate.Record.Name);
            if (distance > bestDistance)
            {
                continue;
            }
            if (distance < bestDistance)
            {
                best.Clear();
                bestDistance = distance;
            }
            best.Add(candidate);
        }

        var builder = FoamDiagnosticBuilder
            .Create(Errors.UnknownStep, identifier.GetLocation())
            .Step(owner.GetStepIdentity().DisplayName)
            .Input(name)
            .What(
                expression is MemberAccessExpressionSyntax member
                    ? string.Format(UnknownStepSuggestions_Build_What, name, member.Expression)
                    : string.Format(UnknownStepSuggestions_Build_WhatUnqualifiedName, name));
        if (best.Count == 0)
        {
            return builder
                .Found(UnknownStepSuggestions_Build_Found)
                .Guide(CallAnalysis_AnalyzeUnboundCall_GuideUnknownStep)
                .Avoid(CallAnalysis_AnalyzeUnboundCall_AvoidUnknownStep)
                .Build();
        }
        if (best.Count != 1)
        {
            return builder.Candidates(best.Select(static candidate => candidate.QualifiedSignature())).Build();
        }

        var match = best[0];
        var imported = scopes.Any(match.Matches);
        var signature = match.Signature();
        var factoryName = CSharpIdentifier.Escape(match.Record.Name);
        var qualifiedName = match.QualifiedName;
        var candidates = new[] { match.QualifiedSignature() };
        if (match.Group is { } group && expression is SimpleNameSyntax)
        {
            if (bestDistance == 0 && !imported && match.CanQualify && match.IsWrapper)
            {
                return WithMissingImport(builder, match, name).Build();
            }
            var model = _compilation.GetSemanticModel(expression.SyntaxTree);
            if (!NamespaceVisible(model, owner, match.Namespace, expression.SpanStart, cancellationToken) && !imported)
            {
                return match.CanQualify
                    ? builder
                        .Guide(
                            string.Format(
                                UnknownStepSuggestions_Build_GuideGroupImportAndCall,
                                $"using {match.Namespace};",
                                qualifiedName))
                        .CandidatesWithoutMessage(candidates)
                        .Build()
                    : builder.Candidates(candidates).Build();
            }
            var shortGroup = group.GetStepGroup() is { } containingGroup
                ? $"{containingGroup.Path}.{CSharpIdentifier.Escape(group.Name)}"
                : CSharpIdentifier.Escape(group.Name);
            var shortName = shortGroup + "." + factoryName;
            var path = SyntaxFactory.ParseName(shortGroup);
            var qualifier = model
                .GetSpeculativeSymbolInfo(expression.SpanStart, path, SpeculativeBindingOption.BindAsTypeOrNamespace)
                .Symbol;
            var fix = SymbolEqualityComparer.Default.Equals(qualifier, group) ? shortName : qualifiedName;
            return builder
                .FixWithMessage(fix, string.Format(UnknownStepSuggestions_Build_FixGroup, fix))
                .CandidatesWithoutMessage(candidates)
                .Build();
        }
        if (bestDistance == 0
            && !imported
            && match.CanQualify
            && expression is SimpleNameSyntax)
        {
            return WithMissingImport(builder, match, name).Build();
        }
        if (bestDistance == 0 && !imported && match.CanQualify)
        {
            return builder
                .FixWithMessage(
                    qualifiedName,
                    string.Format(UnknownStepSuggestions_Build_Fix, qualifiedName, signature))
                .CandidatesWithoutMessage(candidates)
                .Build();
        }
        if (bestDistance != 0 && (imported || match.CanQualify))
        {
            return builder
                .FixWithMessage(
                    imported ? factoryName : qualifiedName,
                    imported
                        ? string.Format(UnknownStepSuggestions_Build_FixSpelling, signature)
                        : string.Format(UnknownStepSuggestions_Build_FixQualifiedSpelling, signature, qualifiedName))
                .CandidatesWithoutMessage(candidates)
                .Build();
        }
        return builder.Candidates(candidates).Build();
    }

    public IEnumerable<string> GroupFactories(string name)
        => _candidates
            .Where(candidate => candidate is { Group: not null, CanQualify: true } && candidate.Record.Name == name)
            .Select(static candidate => candidate.FactoryType)
            .Distinct(StringComparer.Ordinal);

    public DiagnosticInfo? SuggestQualifiedGroup(DiagnosticInfo issue, CancellationToken cancellationToken)
    {
        var site = issue.Location;
        var tree = _compilation.SyntaxTrees.FirstOrDefault(tree => tree.FilePath == site.Path);
        if (tree is null
            || tree.GetRoot(cancellationToken)
                .FindToken(site.Span.Start)
                .Parent?.AncestorsAndSelf()
                .OfType<InvocationExpressionSyntax>()
                .FirstOrDefault()
                is not { } call
            || call.Expression is not MemberAccessExpressionSyntax access
            || !access.Span.Contains(site.Span) && call.Span != site.Span)
        {
            return null;
        }

        var model = _compilation.GetSemanticModel(tree);
        if (model.GetSymbolInfo(access.Expression, cancellationToken).Symbol is not INamedTypeSymbol group
            || model.GetSymbolInfo(call, cancellationToken).Symbol is IMethodSymbol
            || model.GetEnclosingSymbol(call.SpanStart, cancellationToken)?.ContainingType is not { } owner)
        {
            return null;
        }

        var name = access.Name.Identifier.ValueText;
        var best = _candidates
            .Where(candidate =>
                SymbolEqualityComparer.Default.Equals(candidate.Group, group)
                && (access.Name is not GenericNameSyntax generic || generic.Arity == candidate.Record.Arity)
            )
            .Select(candidate => (Candidate: candidate, Distance: Distance(name, candidate.Record.Name)))
            .Where(item => item.Distance <= MaxDistance)
            .OrderBy(item => item.Distance)
            .Take(2)
            .ToArray();
        if (best.Length == 0 || best.Length == 2 && best[0].Distance == best[1].Distance)
        {
            return null;
        }

        var (step, distance) = best[0];
        var builder = FoamDiagnosticBuilder
            .Create(Errors.UnknownStep, access.Name.Identifier.GetLocation())
            .Step(owner.GetStepIdentity().DisplayName)
            .Input(name)
            .What(string.Format(UnknownStepSuggestions_Build_What, name, access.Expression))
            .CandidatesWithoutMessage([step.QualifiedSignature()]);
        if (!NamespaceVisible(model, owner, step.Namespace, call.SpanStart, cancellationToken))
        {
            if (!step.CanQualify || step.Namespace.Length == 0)
            {
                return null;
            }
            var directive = $"using {step.Namespace};";
            return distance == 0
                ? builder
                    .FixWithMessage(directive, string.Format(UnknownStepSuggestions_Build_FixGroupImport, directive))
                    .Build()
                : builder
                    .Guide(
                        string.Format(
                            UnknownStepSuggestions_Build_GuideGroupImportAndCall,
                            directive,
                            step.QualifiedName))
                    .Build();
        }
        return distance == 0
            ? null
            : builder
                .FixWithMessage(
                    CSharpIdentifier.Escape(step.Record.Name),
                    string.Format(UnknownStepSuggestions_Build_FixSpelling, step.Signature()))
                .Build();
    }

    /// <summary>
    /// Explains a call that C# rejects although one step of the same name in another namespace accepts it.
    /// </summary>
    public FoamDiagnosticBuilder? FindImport(
        SemanticModel model,
        InvocationExpressionSyntax call,
        INamedTypeSymbol owner,
        CancellationToken cancellationToken,
        bool onlyHidden = false)
    {
        if (call.Expression is not SimpleNameSyntax name
            || FindAcceptingStep(model, call, name, cancellationToken) is not { } match)
        {
            return null;
        }

        var visible = model.GetMemberGroup(name, cancellationToken);
        var imports = new HashSet<ISymbol>(
            model
                .GetImportScopes(name.SpanStart, cancellationToken)
                .SelectMany(static scope => scope.Imports)
                .Select(static import => import.NamespaceOrType),
            SymbolEqualityComparer.Default);
        // An import changes nothing when C# saw the step already or when a member of the composition hides every import.
        if (visible.IsEmpty
            || visible.Any(method =>
                !imports.Contains(method.ContainingType)
                || SymbolEqualityComparer.Default.Equals(method.OriginalDefinition, match.Factory)
            ))
        {
            return null;
        }

        var builder = FoamDiagnosticBuilder
            .Create(Errors.UnknownStep, name.Identifier.GetLocation())
            .Step(owner.GetStepIdentity().DisplayName)
            .Input(name.Identifier.ValueText);
        if (imports.Contains(match.Factory.ContainingType))
        {
            return WithHiddenImport(builder, match.Step, name);
        }
        if (onlyHidden)
        {
            return null;
        }
        if (match.Step is { Group: not null, IsWrapper: false } step)
        {
            return builder
                .What(string.Format(UnknownStepSuggestions_Build_WhatUnqualifiedName, name))
                .FixWithMessage(
                    step.QualifiedName,
                    string.Format(UnknownStepSuggestions_Build_FixGroup, step.QualifiedName))
                .CandidatesWithoutMessage([step.QualifiedSignature()]);
        }
        return WithMissingImport(builder, match.Step, name.Identifier.ValueText);
    }

    private (Candidate Step, IMethodSymbol Factory)? FindAcceptingStep(
        SemanticModel model,
        InvocationExpressionSyntax call,
        SimpleNameSyntax name,
        CancellationToken cancellationToken)
    {
        (Candidate, IMethodSymbol)? match = null;
        foreach (var candidate in _candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!candidate.CanQualify || candidate.Record.Name != name.Identifier.ValueText)
            {
                continue;
            }

            var qualified = call.WithExpression(
                SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    SyntaxFactory.ParseExpression(candidate.FactoryType),
                    name.WithoutTrivia()));
            var info = model.GetSpeculativeSymbolInfo(
                call.SpanStart,
                qualified,
                SpeculativeBindingOption.BindAsExpression);
            if (info.Symbol is not IMethodSymbol method
                || !SymbolEqualityComparer.Default.Equals(
                    method.ReturnType.OriginalDefinition,
                    candidate.Record.OriginalDefinition))
            {
                continue;
            }
            if (match is not null)
            {
                return null;
            }

            // Bare static imports see the implementation method, not the member of the extension block.
            var definition = method.OriginalDefinition;
            match = (candidate, definition.AssociatedExtensionImplementation?.OriginalDefinition ?? definition);
        }
        return match;
    }

    private static FoamDiagnosticBuilder WithMissingImport(FoamDiagnosticBuilder builder, Candidate step, string name)
    {
        var directive = $"using static {step.ImportType};";
        return builder
            .What(string.Format(UnknownStepSuggestions_WithMissingImport_What, name, step.NamespaceText))
            .FixWithMessage(
                directive,
                string.Format(UnknownStepSuggestions_WithMissingImport_Fix, directive, step.QualifiedName))
            .CandidatesWithoutMessage([step.QualifiedSignature()]);
    }

    private static FoamDiagnosticBuilder WithHiddenImport(
        FoamDiagnosticBuilder builder,
        Candidate step,
        SimpleNameSyntax name)
    {
        var qualified = name is GenericNameSyntax generic
            ? step.QualifiedName + generic.TypeArgumentList
            : step.QualifiedName;
        return builder
            .What(
                string.Format(
                    UnknownStepSuggestions_WithHiddenImport_What,
                    name.Identifier.ValueText,
                    step.NamespaceText))
            .FixWithMessage(qualified, string.Format(UnknownStepSuggestions_WithHiddenImport_Fix, qualified))
            .CandidatesWithoutMessage([step.QualifiedSignature()]);
    }

    private static IEnumerable<INamespaceSymbol> Namespaces(INamespaceSymbol root, CancellationToken cancellationToken)
    {
        var pending = new Stack<INamespaceSymbol>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var scope = pending.Pop();
            yield return scope;
            foreach (var child in scope.GetNamespaceMembers())
            {
                pending.Push(child);
            }
        }
    }

    private static int Distance(string left, string right)
    {
        if (string.Equals(left, right, StringComparison.Ordinal))
        {
            return 0;
        }
        if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }
        if (Math.Abs(left.Length - right.Length) > MaxDistance)
        {
            return MaxDistance + 1;
        }

        // Only cells within two edits of the diagonal can produce a suggestion.
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= Math.Min(right.Length, MaxDistance + 1); j++)
        {
            previous[j] = j;
        }
        for (var i = 1; i <= left.Length; i++)
        {
            var start = Math.Max(1, i - MaxDistance);
            var end = Math.Min(right.Length, i + MaxDistance);
            current[start - 1] = start == 1 ? i : MaxDistance + 1;
            for (var j = start; j <= end; j++)
            {
                var replace = previous[j - 1] + (left[i - 1] == right[j - 1] ? 0 : 1);
                current[j] = Math.Min(replace, Math.Min(previous[j], current[j - 1]) + 1);
            }
            if (end < right.Length)
            {
                current[end + 1] = MaxDistance + 1;
            }
            (previous, current) = (current, previous);
        }
        return previous[right.Length];
    }

    private static bool HasChild(IMethodSymbol factory, KnownTypeSymbols symbols)
        => factory.Parameters.Any(parameter => parameter.Type.IsDefinition(symbols.Step));

    private static bool NamespaceVisible(
        SemanticModel model,
        INamedTypeSymbol owner,
        string ns,
        int position,
        CancellationToken cancellationToken)
    {
        for (var scope = owner.ContainingNamespace; scope is not null; scope = scope.ContainingNamespace)
        {
            if (NamespacePath(scope) == ns)
            {
                return true;
            }
        }
        return model
            .GetImportScopes(position, cancellationToken)
            .Any(scope =>
                scope.Imports.Any(import =>
                    import.NamespaceOrType is INamespaceSymbol imported && NamespacePath(imported) == ns
                )
            );

        static string NamespacePath(INamespaceSymbol ns) => ns.IsGlobalNamespace ? "" : ns.ToDisplayString();
    }

    private sealed record Candidate(
        INamedTypeSymbol Record,
        IMethodSymbol Factory,
        bool IsSource,
        bool CanQualify,
        bool IsWrapper)
    {
        public INamedTypeSymbol? Group => Record.ContainingType;

        public string Namespace => Record.NamespaceName();

        public string FactoryType
            => Group?.TypeName() ?? (Namespace.Length == 0 ? "global::Steps" : $"{Namespace}.Steps");

        public string ImportType
            => Record.GetStepGroup() is { } group
                ? Namespace.Length == 0
                    ? group.FactoryClass
                    : $"{Namespace}.{group.FactoryClass}"
                : FactoryType;

        public string NamespaceText
            => Namespace.Length == 0 ? UnknownStepSuggestions_GlobalNamespace : $"'{Namespace}'";

        public string QualifiedName => $"{FactoryType}.{CSharpIdentifier.Escape(Record.Name)}";

        public bool Matches(FactoryReceiverInfo scope)
            => (Group?.GetStepPath() ?? Namespace) == scope.Namespace
            && scope.IsGroup == (Group is not null)
            && (
                IsSource
                    ? scope.CanContainSourceFactory
                    : scope.Assemblies.Count == 0 || scope.Assemblies.Contains(Record.ContainingAssembly.Identity));

        public string Signature()
        {
            var name = CSharpIdentifier.Escape(Record.Name);
            var generic =
                Record.Arity == 0
                    ? ""
                    : $"<{string.Join(", ", Record.TypeParameters.Select(static type => type.Name))}>";
            var parameters = string.Join(
                ", ",
                Factory.Parameters.Select(static parameter =>
                    parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)
                ));
            return $"{name}{generic}({parameters})";
        }

        public string QualifiedSignature() => $"{FactoryType}.{Signature()}";
    }

    public static UnknownStepSuggestions For(
        Compilation compilation,
        KnownTypeSymbols symbols,
        CancellationToken cancellationToken)
        => s_cache.GetValue(compilation, key => new(key, symbols, cancellationToken));
}
