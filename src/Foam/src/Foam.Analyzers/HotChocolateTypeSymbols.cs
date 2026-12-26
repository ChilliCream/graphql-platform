using Microsoft.CodeAnalysis;

namespace Foam.Analyzers;

/// <summary>
/// Holds the attributes that Hot Chocolate's source generator reads on a resolver, and the settings of its module.
/// </summary>
internal sealed class HotChocolateTypeSymbols
{
    // ModuleOptions.IncludeInternalMembers
    private const int IncludeInternalMembers = 4;

    // ModuleOptions.Disabled, which only Hot Chocolate's generator declares.
    private const int Disabled = 16;

    private HotChocolateTypeSymbols(Compilation compilation, AttributeData? module)
    {
        QueryType = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLQueryTypeAttribute);
        MutationType = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLMutationTypeAttribute);
        ObjectType = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLObjectTypeAttribute);
        Query = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLQueryAttribute);
        Mutation = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLMutationAttribute);
        Subscription = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLSubscriptionAttribute);
        Subscribe = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLSubscribeAttribute);
        Ignore = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLIgnoreAttribute);
        BatchResolver = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLBatchResolverAttribute);
        DataLoader = compilation.GetTypeByMetadataName(WellKnownTypes.DataLoaderAttribute);
        NodeResolver = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLNodeResolverAttribute);
        UsePaging = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLUsePagingAttribute);
        UseOffsetPaging = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLUseOffsetPagingAttribute);
        UsePostProcessor = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLUsePostProcessorAttribute);
        FieldType = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLTypeAttribute);
        Descriptor = compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLDescriptorAttribute);
        HasMutationConventions =
            compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLMutationConventionOptions) is not null
            && compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLErrorConfigurationExtensions) is not null;

        var arguments = module?.ConstructorArguments ?? [];
        ModuleName =
            arguments.Length > 0 && arguments[0].Value is string name
                ? Sanitize(name)
                : CreateModuleName(compilation.AssemblyName);
        IncludesInternalMembers = (ReadOptions(module) & IncludeInternalMembers) == IncludeInternalMembers;
    }

    public INamedTypeSymbol? QueryType { get; }

    public INamedTypeSymbol? MutationType { get; }

    public INamedTypeSymbol? ObjectType { get; }

    public INamedTypeSymbol? Query { get; }

    public INamedTypeSymbol? Mutation { get; }

    public INamedTypeSymbol? Subscription { get; }

    public INamedTypeSymbol? Subscribe { get; }

    public INamedTypeSymbol? Ignore { get; }

    public INamedTypeSymbol? BatchResolver { get; }

    public INamedTypeSymbol? DataLoader { get; }

    public INamedTypeSymbol? NodeResolver { get; }

    public INamedTypeSymbol? UsePaging { get; }

    public INamedTypeSymbol? UseOffsetPaging { get; }

    public INamedTypeSymbol? UsePostProcessor { get; }

    /// <summary>
    /// Gets the attribute that sets the GraphQL type of a field.
    /// </summary>
    public INamedTypeSymbol? FieldType { get; }

    /// <summary>
    /// Gets the base class of the attributes that configure a field.
    /// </summary>
    public INamedTypeSymbol? Descriptor { get; }

    /// <summary>
    /// Gets whether the project references the mutation conventions, which are not in the package of the attributes.
    /// </summary>
    public bool HasMutationConventions { get; }

    /// <summary>
    /// Gets the name that starts the names of the generated operation types, such as <c>ProjectTypes</c> in
    /// <c>ProjectTypesQueryType</c>.
    /// </summary>
    public string ModuleName { get; }

    /// <summary>
    /// Gets whether internal members of a type class are resolvers.
    /// </summary>
    public bool IncludesInternalMembers { get; }

    private static int ReadOptions(AttributeData? module)
        => module?.ConstructorArguments is { Length: > 1 } arguments && arguments[1].Value is int options ? options : 0;

    // Follows GeneratorUtils.CreateModuleName of Hot Chocolate's generator.
    private static string CreateModuleName(string? assemblyName)
        => assemblyName is null
            ? "AssemblyTypes"
            : Sanitize(assemblyName.Substring(assemblyName.LastIndexOf('.') + 1)) + "Types";

    // Follows GeneratorUtils.SanitizeIdentifier of Hot Chocolate's generator.
    private static string Sanitize(string name)
    {
        var characters = name.ToCharArray();
        for (var i = 0; i < characters.Length; i++)
        {
            if (characters[i] is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z')
                && (i == 0 || characters[i] is not (>= '0' and <= '9')))
            {
                characters[i] = '_';
            }
        }
        return new string(characters);
    }

    /// <summary>
    /// Creates null when the compilation does not know Hot Chocolate, or when the options of the GraphQL module, or a
    /// DataLoader module without a GraphQL module, turn the generation of GraphQL types off.
    /// </summary>
    public static HotChocolateTypeSymbols? Create(Compilation compilation)
    {
        if (compilation.GetTypeByMetadataName(WellKnownTypes.GraphQLDescriptorExtension) is null)
        {
            return null;
        }

        var module = Find(WellKnownTypes.GraphQLModuleAttribute);
        var isDisabled = module is null
            ? Find(WellKnownTypes.DataLoaderModuleAttribute) is not null
            : ReadOptions(module) == Disabled;
        return isDisabled ? null : new(compilation, module);

        AttributeData? Find(string metadataName)
            => compilation.GetTypeByMetadataName(metadataName) is { } definition
                ? compilation
                    .Assembly.GetAttributes()
                    .FirstOrDefault(attribute =>
                        SymbolEqualityComparer.Default.Equals(attribute.AttributeClass, definition)
                    )
                : null;
    }
}
