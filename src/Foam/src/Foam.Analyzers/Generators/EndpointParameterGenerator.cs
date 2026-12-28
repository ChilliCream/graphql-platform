using System.Collections.Immutable;
using System.Text;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Generators;

internal static class EndpointParameterGenerator
{
    private const string Members = "global::System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes";

    public static void Register(
        IncrementalGeneratorInitializationContext context,
        IncrementalValueProvider<bool> isUnsupportedVersion)
    {
        var inputs = context.SyntaxProvider.CreateSyntaxProvider(
            static (node, _) => node is InvocationExpressionSyntax call && StepEndpointSyntax.IsMapping(call),
            static (site, token) => ReadParameters(site, token));
        var source = inputs
            .Collect()
            .Combine(isUnsupportedVersion)
            .SelectMany(
                static (pair, _) =>
                    !pair.Right && Write(pair.Left.SelectMany(static types => types)) is { } text
                        ? ImmutableArray.Create(text)
                        : []);
        context.RegisterSourceOutput(
            source,
            static (context, text) =>
                context.AddSource("Foam.AspNetCore.EndpointParameters.g.cs", SourceText.From(text, Encoding.UTF8)));
    }

    private static EquatableArray<ParameterType> ReadParameters(GeneratorSyntaxContext site, CancellationToken token)
    {
        var model = site.SemanticModel;
        var compilation = model.Compilation;
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        if (symbols.StepEndpointExtensions is not { } extensions
            || site.Node is not InvocationExpressionSyntax call
            || StepEndpointSyntax.GetHandler(call) is not { } handler)
        {
            return default;
        }

        // A missing generated factory can leave a generic helper's return type unresolved.
        if (model.GetSymbolInfo(handler, token).Symbol
                is IMethodSymbol { ReturnType: { TypeKind: not (TypeKind.Error or TypeKind.TypeParameter) } result }
            && !IsDeclaredStep(result, symbols)
            && !result.IsDefinition(symbols.Step)
            && !result.AllInterfaces.Any(type => type.IsDefinition(symbols.Step))
            && model.GetSymbolInfo(call, token).Symbol is IMethodSymbol method
            && !SymbolEqualityComparer.Default.Equals(method.ContainingType, extensions))
        {
            return default;
        }

        var types = new List<ParameterType>();
        var names = GeneratedTypeNames.For(compilation);
        var asParameters = symbols.AsParametersAttribute;
        var parameters = handler switch
        {
            ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
            SimpleLambdaExpressionSyntax lambda => SyntaxFactory.SingletonSeparatedList(lambda.Parameter),
            AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters,
            _ => default
        };
        foreach (var parameter in parameters)
        {
            if (model.GetDeclaredSymbol(parameter, token) is IParameterSymbol authored)
            {
                var group =
                    asParameters is not null
                    && authored
                        .GetAttributes()
                        .Any(attribute =>
                            SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, asParameters)
                        );
                Add(authored.Type, group);
            }
        }

        return new(types);

        void Add(ITypeSymbol type, bool group)
        {
            while (type is IArrayTypeSymbol array)
            {
                type = array.ElementType;
            }
            if (type is INamedTypeSymbol nullable
                && nullable.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            {
                type = nullable.TypeArguments[0];
            }
            if (type is not INamedTypeSymbol { TypeKind: not TypeKind.Enum } named
                || !CanName(named, compilation))
            {
                return;
            }

            if (named.TypeKind != TypeKind.Interface || DeclaresBinder(named))
            {
                Keep(named);
            }

            foreach (var contract in named.AllInterfaces)
            {
                if (DeclaresBinder(contract) && CanName(contract, compilation))
                {
                    Keep(contract);
                }
            }

            if (group)
            {
                for (var current = named; current is not null; current = current.BaseType)
                {
                    foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
                    {
                        if (property is
                            { DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsIndexer: false })
                        {
                            Add(property.Type, group: false);
                        }
                    }
                }
            }
        }

        void Keep(INamedTypeSymbol type)
        {
            if (names.Write(type, out _, out var aliases, runtime: true) is { } name)
            {
                types.Add(
                    new(
                        name,
                        aliases is null
                            ? default
                            : new(aliases.Values.OrderBy(static alias => alias, StringComparer.Ordinal))));
            }
        }
    }

    private static bool IsDeclaredStep(ITypeSymbol type, KnownTypeSymbols symbols)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.HasAttribute(symbols.StepAttribute))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DeclaresBinder(INamedTypeSymbol contract)
        => contract
            .GetMembers("BindAsync")
            .Any(static member => member is IMethodSymbol { IsStatic: true, IsAbstract: false })
        || contract
            .GetMembers("TryParse")
            .Any(static member =>
                member
                    is IMethodSymbol
                {
                    IsStatic: true,
                    IsAbstract: false,
                    IsExtern: false,
                    Parameters.Length: > 0
                } method
                && method.Parameters[0].Type.SpecialType == SpecialType.System_String
            );

    private static bool CanName(ITypeSymbol type, Compilation compilation)
        => type switch
        {
            INamedTypeSymbol { TypeKind: not TypeKind.Error, IsAnonymousType: false, IsFileLocal: false } named =>
                compilation.IsSymbolAccessibleWithin(named, compilation.Assembly)
                    && (named.ContainingType is null || CanName(named.ContainingType, compilation))
                    && named.TypeArguments.All(argument => CanName(argument, compilation)),
            IArrayTypeSymbol array => CanName(array.ElementType, compilation),
            _ => false
        };

    private static string? Write(IEnumerable<ParameterType> inputs)
    {
        var types = inputs.Distinct().OrderBy(static type => type.Name, StringComparer.Ordinal).ToArray();
        if (types.Length == 0)
        {
            return null;
        }

        var text = new StringBuilder("// <auto-generated/>\n");
        foreach (
            var alias in types
                .SelectMany(static type => type.Aliases)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static alias => alias, StringComparer.Ordinal))
        {
            text.Append("extern alias ").Append(CSharpIdentifier.Escape(alias)).Append(";\n");
        }

        text.Append(
            "\n#pragma warning disable\n\nnamespace Foam.AspNetCore.Generated;\n\nfile static class EndpointParameters\n{\n");
        foreach (var type in types)
        {
            text.Append("    [global::System.Diagnostics.CodeAnalysis.DynamicDependency(\n")
                .Append("        ")
                .Append(Members)
                .Append(".PublicMethods |\n")
                .Append("        ")
                .Append(Members)
                .Append(".NonPublicMethods |\n")
                .Append("        ")
                .Append(Members)
                .Append(".Interfaces |\n")
                .Append("        ")
                .Append(Members)
                .Append(".PublicConstructors |\n")
                .Append("        ")
                .Append(Members)
                .Append(".PublicProperties,\n")
                .Append("        typeof(")
                .Append(type.Name)
                .Append("))]\n");
        }

        const string justification = "This method only keeps members. It does not call them.";
        WriteSuppression("Trimming", "IL2026");
        WriteSuppression("Trimming", "IL2111");
        WriteSuppression("AOT", "IL3050");

        return text.Append("    [global::System.Runtime.CompilerServices.ModuleInitializer]\n")
            .Append("    internal static void Keep() { }\n}\n")
            .ToString();

        void WriteSuppression(string category, string id)
            => text.Append("    [global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"")
                .Append(category)
                .Append("\", \"")
                .Append(id)
                .Append("\", Justification = \"")
                .Append(justification)
                .Append("\")]\n");
    }

    private readonly record struct ParameterType(string Name, EquatableArray<string> Aliases);
}
