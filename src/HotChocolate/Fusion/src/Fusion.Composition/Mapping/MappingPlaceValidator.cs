using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;
using MappingLocation = HotChocolate.Fusion.Language.Location;

namespace HotChocolate.Fusion.Mapping;

internal sealed class MappingPlaceValidator(
    RouterContextDefinition routerContext,
    MutableSchemaDefinition schema,
    MappingPlace place,
    string site,
    SchemaCoordinate coordinate,
    Action<LogEntry> write)
{
    private static readonly HashSet<string> s_functions = new(StringComparer.Ordinal)
    {
        "first", "last", "slice", "size", "entries", "get", "jsonStringify", "jsonParse",
        "joinNotNull", "filter", "find", "match", "eq", "ne", "gt", "gte", "lt", "lte", "in",
        "contains", "or", "and", "not", "add", "sub", "mul", "div", "mod", "parseInt",
        "toString", "split", "trim", "trimStart", "trimEnd", "keysToCamelCase", "keysToCamelCaseDeep"
    };

    public bool UsesExtendedSyntax { get; private set; }

    public bool Validate(string text, bool template)
    {
        _valid = true;
        UsesExtendedSyntax = false;

        try
        {
            if (template)
            {
                foreach (var part in MappingTemplateParser.Parse(text).Parts)
                {
                    if (part is TemplateExpressionNode expression)
                    {
                        Visit(expression.Value);
                    }
                }
            }
            else if (text.Length == 0)
            {
                Report("mapping text", "a mapping cannot be empty", 1, 1, syntax: true);
            }
            else
            {
                Visit(FieldSelectionMapParser.Parse(text));
            }
        }
        catch (FieldSelectionMapSyntaxException ex)
        {
            Report("mapping text", ex.Message, ex.Line, ex.Column, syntax: true);
        }

        return _valid;
    }

    private bool _valid;

    private void Visit(IFieldSelectionMapSyntaxNode node)
    {
        switch (node)
        {
            case PathNode { ContextName.Value: { } rootName } path:
                ValidateRoot(path, rootName);
                break;

            case PathSegmentNode segment when place is MappingPlace.Is:
                if (segment.TypeName is { } typeName)
                {
                    Report($"<{typeName.Value}>", "a type condition must start a map", typeName.Location);
                }

                ValidateArguments(segment.Arguments);
                break;

            case ObjectFieldSelectionNode field when place is MappingPlace.Is:
                ValidateArguments(field.Arguments);
                break;

            case FunctionCallNode call:
                UsesExtendedSyntax = true;
                var name = call.Name.Value;
                var reason = name.StartsWith("fusion__", StringComparison.Ordinal)
                    ? "internal functions cannot be used in authored mappings"
                    : !s_functions.Contains(name)
                        ? "the function is not recognized"
                        : place is MappingPlace.Is
                            ? "a lookup map cannot call functions"
                            : null;

                if (reason is not null)
                {
                    Report($"{name}()", reason, call.Name.Location);
                }

                break;

            case LambdaNode:
                ValidateExtended("=>", "a lookup map cannot use lambdas", node.Location);
                break;

            case CoalesceValueSelectionNode:
                ValidateExtended("??", "a lookup map cannot use null coalescing", node.Location);
                break;

            case LiteralValueSelectionNode:
                ValidateExtended("$( )", "a lookup map cannot select a fixed value", node.Location);
                break;
        }

        foreach (var child in node.GetNodes())
        {
            Visit(child);
        }
    }

    private void ValidateArguments(System.Collections.Immutable.ImmutableArray<Language.ArgumentNode> arguments)
    {
        if (arguments is [{ } first, ..])
        {
            Report("field arguments", "a lookup map cannot pass arguments to a field", first.Location);
        }
    }

    private void ValidateExtended(string construct, string reason, MappingLocation? location)
    {
        UsesExtendedSyntax = true;

        if (place is MappingPlace.Is)
        {
            Report(construct, reason, location);
        }
    }

    private void ValidateRoot(PathNode path, string name)
    {
        if (place is MappingPlace.Is)
        {
            Report($"${name}", "a lookup map cannot read a context or variable", path.Location);
        }

        switch (name)
        {
            case "args":
                if (place is MappingPlace.Require)
                {
                    Report("$args", "a requirement cannot read the field's own arguments", path.Location);
                }

                break;

            case "context":
                UsesExtendedSyntax = true;
                ValidateContextPath(path.PathSegment);
                break;

            case "response":
                if (place is MappingPlace.Require or MappingPlace.Request)
                {
                    Report("$response", "the HTTP response is not available here", path.Location);
                }
                else if (place is MappingPlace.Response)
                {
                    var field = path.PathSegment;
                    if (field.FieldName.Value is not ("status" or "headers"))
                    {
                        Report(field.FieldName.Value, "$response only exposes status and headers", field.Location);
                    }
                    else if (field is { FieldName.Value: "status", PathSegment: { } next })
                    {
                        Report(next.FieldName.Value, "$response.status has no subfields", next.Location);
                    }
                }

                break;

            default:
                if (place is MappingPlace.Request or MappingPlace.Response)
                {
                    Report($"${name}", "connector mappings cannot read a parent context", path.Location);
                }

                break;
        }
    }

    private void ValidateContextPath(PathSegmentNode segment)
    {
        var type = (RouterContextType?)routerContext.Root;

        for (var current = (PathSegmentNode?)segment; current is not null; current = current.PathSegment)
        {
            var name = current.FieldName.Value;
            var field = type?.Fields.FirstOrDefault(f => f.Name == name);
            if (field is null)
            {
                Report(name, $"the router context has no field named '{name}' at this path", current.Location);
                return;
            }

            var typeName = field.Type.NamedType().Name.Value;
            if (typeName == "HttpHeaders")
            {
                return;
            }

            routerContext.TryGetType(typeName, out type);
        }
    }

    private void Report(string construct, string reason, MappingLocation? location)
        => Report(construct, reason, location?.Line ?? 1, location?.Column ?? 1, syntax: false);

    private void Report(string construct, string reason, int line, int column, bool syntax)
    {
        _valid = false;
        write(LogEntryBuilder.New()
            .SetMessage(MappingPlaceValidator_InvalidConstruct, construct, site, schema.Name, coordinate, line, column, reason.TrimEnd('.'))
            .SetCode(syntax ? "MAPPING_INVALID_SYNTAX" : "MAPPING_CONSTRUCT_NOT_ALLOWED")
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetCoordinate(coordinate)
            .SetExtension("line", line)
            .SetExtension("column", column)
            .Build());
    }
}
