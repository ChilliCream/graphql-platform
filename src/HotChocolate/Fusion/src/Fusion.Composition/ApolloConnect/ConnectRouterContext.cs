using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Records the router context fields required by the Apollo bindings of a source schema.
/// </summary>
internal sealed class ConnectRouterContext(MutableSchemaDefinition schema)
{
    public const string AnyType = "fusion__Any";

    private readonly List<RouterContextField> _fields = [];

    public IEnumerable<RouterContextField> Fields => _fields;

    public string BindConfig(string source)
    {
        var name = $"fusion__config_{ToName(schema.Name)}_{ToName(source)}";
        var path = $"$.sourceSchemas.{source}.config";
        return Bind(name, AnyType, RouterContextBinding.FromSettings(path, null));
    }

    public string BindEnvironmentVariable(string variable)
        => Bind(
            $"fusion__env_{ToName(variable)}",
            "String",
            RouterContextBinding.FromEnvironmentVariable(variable));

    public string BindContext()
        => Bind("fusion__context", AnyType, RouterContextBinding.FromRouterContext("$"));

    private string Bind(string name, string type, RouterContextBinding binding)
    {
        _fields.Add(new RouterContextField(
            name,
            new NamedTypeNode(type),
            null,
            binding,
            RouterContextOwner.SourceSchema(schema.Name)));
        return $"$context.{name}";
    }

    private static string ToName(string value)
        => string.Concat(
            value.Select(static c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_'));
}
