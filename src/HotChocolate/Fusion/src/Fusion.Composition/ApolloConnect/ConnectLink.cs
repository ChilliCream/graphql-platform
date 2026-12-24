using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// The Apollo connect specification a schema links, with the names under which the schema spells
/// the <c>@connect</c> and <c>@source</c> directives and the connect input types and scalars.
/// </summary>
internal sealed partial class ConnectLink
{
    internal const string UrlMarker = "specs.apollo.dev/connect/";

    private const string DefaultNamespace = "connect";
    private const string ConnectDirectiveName = "connect";
    private const string SourceDirectiveName = "source";

    private static readonly (string Name, TypeKind Kind)[] s_typeKinds =
    [
        ("ConnectHTTP", TypeKind.InputObject),
        ("SourceHTTP", TypeKind.InputObject),
        ("HTTPHeaderMapping", TypeKind.InputObject),
        ("ConnectBatch", TypeKind.InputObject),
        ("ConnectorErrors", TypeKind.InputObject),
        ("JSONSelection", TypeKind.Scalar),
        ("URLTemplate", TypeKind.Scalar),
        ("URLPathTemplate", TypeKind.Scalar)
    ];

    private readonly HashSet<string> _connectNames = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _sourceNames = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _typeNames = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, string> _linkedTypeNames = [with(StringComparer.Ordinal)];

    private ConnectLink(ConnectVersion version, string @namespace)
    {
        Version = version;

        _connectNames.Add(@namespace);
        _sourceNames.Add($"{@namespace}__{SourceDirectiveName}");

        foreach (var (name, _) in s_typeKinds)
        {
            _typeNames.Add(name);
            _typeNames.Add($"{@namespace}__{name}");
            _linkedTypeNames.Add(name, $"{@namespace}__{name}");
        }
    }

    /// <summary>
    /// Gets the linked version, where <c>v0.1</c> is reported as <see cref="ConnectVersion.V02"/>.
    /// </summary>
    public ConnectVersion Version { get; }

    /// <summary>
    /// Gets every name under which the schema spells the <c>@connect</c> directive.
    /// </summary>
    public IReadOnlyCollection<string> ConnectNames => _connectNames;

    /// <summary>
    /// Gets every name under which the schema spells the <c>@source</c> directive.
    /// </summary>
    public IReadOnlyCollection<string> SourceNames => _sourceNames;

    /// <summary>
    /// Reads the connect <c>@link</c> of the schema. A link to an unsupported version writes an
    /// error to the log when the schema applies <c>@connect</c> or <c>@source</c>.
    /// </summary>
    /// <param name="schema">
    /// The schema whose <c>@link</c> directives are read.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the error for an unsupported version.
    /// </param>
    /// <param name="link">
    /// The link, when the schema links a supported version of the connect specification.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema links a supported version of the connect specification;
    /// otherwise, <c>false</c>.
    /// </returns>
    public static bool TryRead(
        MutableSchemaDefinition schema,
        ICompositionLog log,
        [NotNullWhen(true)] out ConnectLink? link)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(log);

        link = null;

        foreach (var directive in schema.Directives[FederationDirectiveNames.Link])
        {
            if (!directive.Arguments.TryGetValue("url", out var urlValue)
                || urlValue is not StringValueNode url)
            {
                continue;
            }

            var markerIndex = url.Value.IndexOf(UrlMarker, StringComparison.Ordinal);

            if (markerIndex < 0)
            {
                continue;
            }

            var versionText = url.Value[(markerIndex + UrlMarker.Length)..];
            var isSupported = TryParseVersion(versionText, out var version);

            var @namespace =
                directive.Arguments.TryGetValue("as", out var asValue)
                && asValue is StringValueNode { Value.Length: > 0 } alias
                    ? alias.Value
                    : DefaultNamespace;

            var candidate = new ConnectLink(version, @namespace);

            if (directive.Arguments.TryGetValue("import", out var importValue)
                && importValue is ListValueNode imports)
            {
                foreach (var import in imports.Items)
                {
                    candidate.AddImport(import);
                }
            }

            if (!isSupported)
            {
                // A link that is never applied leaves the schema to the federation path.
                if (candidate.IsApplied(schema))
                {
                    log.Write(LogEntryHelper.ConnectVersionNotSupported(versionText, schema));
                }

                return false;
            }

            link = candidate;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Determines whether the name is a spelling of the <c>@connect</c> directive.
    /// </summary>
    public bool IsConnectName(string name)
        => _connectNames.Contains(name);

    /// <summary>
    /// Determines whether the name is a spelling of the <c>@source</c> directive.
    /// </summary>
    public bool IsSourceName(string name)
        => _sourceNames.Contains(name);

    /// <summary>
    /// Removes the definitions of the connect directives, input types and scalars from the
    /// schema, without validating them.
    /// </summary>
    /// <param name="schema">
    /// The schema to remove the definitions from.
    /// </param>
    public void RemoveDefinitions(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        foreach (var name in _connectNames)
        {
            schema.DirectiveDefinitions.Remove(name);
        }

        foreach (var name in _sourceNames)
        {
            schema.DirectiveDefinitions.Remove(name);
        }

        foreach (var name in _typeNames)
        {
            if (schema.Types.TryGetType(name, out var type)
                && type is MutableInputObjectTypeDefinition
                    or MutableScalarTypeDefinition
                    or MissingType)
            {
                schema.Types.Remove(name);
            }
        }
    }

    /// <summary>
    /// Determines whether the schema applies the <c>@connect</c> or the <c>@source</c> directive.
    /// </summary>
    /// <param name="schema">
    /// The schema whose directive applications are checked.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema applies <c>@connect</c> to a type or field, or <c>@source</c>
    /// to the schema; otherwise, <c>false</c>.
    /// </returns>
    public bool IsApplied(MutableSchemaDefinition schema)
    {
        ArgumentNullException.ThrowIfNull(schema);

        if (Contains(schema.Directives, IsSourceName))
        {
            return true;
        }

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            if (Contains(type.Directives, IsConnectName))
            {
                return true;
            }

            foreach (var field in type.Fields)
            {
                if (Contains(field.Directives, IsConnectName))
                {
                    return true;
                }
            }
        }

        return false;

        static bool Contains(DirectiveCollection directives, Predicate<string> matches)
        {
            foreach (var directive in directives)
            {
                if (matches(directive.Name))
                {
                    return true;
                }
            }

            return false;
        }
    }

    public void RemoveApplications(MutableSchemaDefinition schema)
    {
        Remove(schema.Directives, IsSourceName);
        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            Remove(type.Directives, IsConnectName);
            foreach (var field in type.Fields)
            {
                Remove(field.Directives, IsConnectName);
            }
        }

        static void Remove(DirectiveCollection directives, Predicate<string> matches)
        {
            for (var i = directives.Count - 1; i >= 0; i--)
            {
                if (matches(directives[i].Name))
                {
                    directives.RemoveAt(i);
                }
            }
        }
    }

    private static bool TryParseVersion(string text, out ConnectVersion version)
    {
        switch (text)
        {
            case "v0.1":
            case "v0.2":
                version = ConnectVersion.V02;
                return true;

            case "v0.3":
                version = ConnectVersion.V03;
                return true;

            case "v0.4":
                version = ConnectVersion.V04;
                return true;

            default:
                version = default;
                return false;
        }
    }

    private void AddImport(IValueNode import)
    {
        string? name = null;
        string? alias = null;

        switch (import)
        {
            case StringValueNode importName:
                name = importName.Value;
                break;

            case ObjectValueNode importObject:
                foreach (var field in importObject.Fields)
                {
                    if (field.Value is not StringValueNode fieldValue)
                    {
                        continue;
                    }

                    switch (field.Name.Value)
                    {
                        case "name":
                            name = fieldValue.Value;
                            break;

                        case "as":
                            alias = fieldValue.Value;
                            break;
                    }
                }

                break;
        }

        if (name is null)
        {
            return;
        }

        if (name.StartsWith('@'))
        {
            var localName = (alias ?? name).TrimStart('@');

            switch (name[1..])
            {
                case ConnectDirectiveName:
                    _connectNames.Add(localName);
                    break;

                case SourceDirectiveName:
                    _sourceNames.Add(localName);
                    break;
            }

            return;
        }

        if (Array.Exists(s_typeKinds, typeKind => typeKind.Name == name))
        {
            _typeNames.Add(alias ?? name);
            _linkedTypeNames[name] = alias ?? name;
        }
    }
}
