using System.Collections.Immutable;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Language;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;
using MappingArgumentNode = HotChocolate.Fusion.Language.ArgumentNode;
using MappingLocation = HotChocolate.Fusion.Language.Location;

namespace HotChocolate.Fusion.Mapping;

internal sealed class MappingPlaceValidator(
    RouterContextDefinition routerContext,
    MutableSchemaDefinition schema,
    MappingPlace place,
    string site,
    SchemaCoordinate coordinate,
    Action<LogEntry> write,
    bool translated = false)
{
    private static readonly HashSet<string> s_functions =
    [
        with(StringComparer.Ordinal),
        "first", "last", "slice", "size", "entries", "get", "jsonStringify", "jsonParse",
        "joinNotNull", "filter", "find", "match", "eq", "ne", "gt", "gte", "lt", "lte", "in",
        "contains", "or", "and", "not", "add", "sub", "mul", "div", "mod", "parseInt",
        "toString", "split", "trim", "trimStart", "trimEnd", "keysToCamelCase",
        "keysToCamelCaseDeep"
    ];

    private bool _valid;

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
                        Visit(expression.Value, text);
                    }
                }
            }
            else if (text.Length == 0)
            {
                Report("mapping text", "a mapping cannot be empty", 1, 1, syntax: true);
            }
            else
            {
                Visit(FieldSelectionMapParser.Parse(text), text, atMappingRoot: true);
            }
        }
        catch (FieldSelectionMapSyntaxException ex)
        {
            Report("mapping text", ex.Message, ex.Line, ex.Column, syntax: true);
        }

        return _valid;
    }

    private string? Visit(
        IFieldSelectionMapSyntaxNode node,
        string text,
        string? contextType = null,
        bool atMappingRoot = false)
    {
        string? resultType = null;

        switch (node)
        {
            case ListValueSelectionNode
                when atMappingRoot && place is MappingPlace.Is or MappingPlace.Require:
                UsesExtendedSyntax = true;
                Report(
                    "root list",
                    "root lists are only allowed in connector request and response mappings",
                    node.Location);
                return null;

            case PathNode path:
                if (path.ContextName is { } root)
                {
                    ValidateRoot(path, root.Value);
                    contextType = root.Value == "context" ? routerContext.Root.Name : null;
                }

                if (contextType is not null)
                {
                    resultType = ValidateContextPath(path.PathSegment, contextType);
                }

                break;

            case PathObjectValueSelectionNode projection:
                Visit(
                    projection.ObjectValueSelection,
                    text,
                    Visit(projection.Path, text, contextType));
                return null;

            case PathListValueSelectionNode projection:
                Visit(
                    projection.ListValueSelection,
                    text,
                    Visit(projection.Path, text, contextType));
                return null;

            case FunctionCallObjectValueSelectionNode projection:
                Visit(
                    projection.ObjectValueSelection,
                    text,
                    Visit(projection.Receiver, text, contextType));
                return null;

            case FunctionCallListValueSelectionNode projection:
                Visit(
                    projection.ListValueSelection,
                    text,
                    Visit(projection.Receiver, text, contextType));
                return null;

            case PathSegmentNode segment:
                if (segment.IsFieldNameQuoted)
                {
                    ValidateQuotedKey(
                        segment.FieldName.Value,
                        segment.FieldName.Location,
                        readSide: true);
                }

                if (place is MappingPlace.Is)
                {
                    if (segment.TypeName is { } typeName)
                    {
                        Report(
                            $"<{typeName.Value}>",
                            "a type condition must start a map",
                            typeName.Location);
                    }

                    ValidateArguments(segment.Arguments);
                }

                break;

            case ObjectFieldSelectionNode field:
                if (field.IsNameQuoted)
                {
                    ValidateQuotedKey(field.Name.Value, field.Name.Location, readSide: false);
                }

                if (field.ValueSelection is null && contextType is not null)
                {
                    ValidateContextField(contextType, field.Name.Value, field.Name.Location);
                }

                if (place is MappingPlace.Is)
                {
                    ValidateArguments(field.Arguments);
                }

                break;

            case FunctionCallNode call:
                UsesExtendedSyntax = true;
                var name = call.Name.Value;
                // The Apollo connect translation generates calls to the internal functions itself.
                var reason = name.StartsWith("fusion__", StringComparison.Ordinal)
                    ? translated ? null : "internal functions cannot be used in authored mappings"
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
                contextType = null;
                break;

            case CoalesceValueSelectionNode coalesce:
                UsesExtendedSyntax = true;
                if (place is MappingPlace.Is)
                {
                    ReportCoalesceOperators(coalesce, text);
                }

                break;

            case LiteralValueSelectionNode:
                ValidateExtended("$( )", "a lookup map cannot select a fixed value", node.Location);
                break;
        }

        var childAtMappingRoot =
            atMappingRoot && node is ChoiceValueSelectionNode or CoalesceValueSelectionNode;

        foreach (var child in node.GetNodes())
        {
            Visit(child, text, contextType, childAtMappingRoot);
        }

        return resultType;
    }

    private void ReportCoalesceOperators(CoalesceValueSelectionNode node, string text)
    {
        for (var i = 1; i < node.Branches.Length; i++)
        {
            var left = node.Branches[i - 1].Location!;
            var right = node.Branches[i].Location!;
            // The separator is the last ?? before the next branch, even if the left branch contains one.
            var betweenStarts = text.AsSpan(left.Start, right.Start - left.Start);
            var offset = betweenStarts.LastIndexOf("??", StringComparison.Ordinal);
            var line = left.Line;
            var column = left.Column;

            for (var j = 0; j < offset; j++)
            {
                if (betweenStarts[j] is '\r' or '\n')
                {
                    if (betweenStarts[j] == '\r' && betweenStarts[j + 1] == '\n')
                    {
                        j++;
                    }

                    line++;
                    column = 1;
                }
                else
                {
                    column++;
                }
            }

            Report("??", "a lookup map cannot use null coalescing", line, column, syntax: false);
        }
    }

    private void ValidateArguments(ImmutableArray<MappingArgumentNode> arguments)
    {
        if (arguments is [{ } first, ..])
        {
            Report(
                "field arguments",
                "a lookup map cannot pass arguments to a field",
                first.Location);
        }
    }

    private void ValidateQuotedKey(string key, MappingLocation? location, bool readSide)
    {
        UsesExtendedSyntax = true;

        var reason = place switch
        {
            MappingPlace.Is => "a lookup map cannot use quoted keys",
            MappingPlace.Require => "a requirement cannot use quoted keys",
            MappingPlace.Request when readSide => "a request mapping can quote only output keys",
            _ => null
        };

        if (reason is not null)
        {
            Report(key, reason, location);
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
                    Report(
                        "$args",
                        "a requirement cannot read the field's own arguments",
                        path.Location);
                }

                break;

            case "context":
                UsesExtendedSyntax = true;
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
                        Report(
                            field.FieldName.Value,
                            "$response only exposes 'status' and 'headers'",
                            field.Location);
                    }
                    else if (field is { FieldName.Value: "status", PathSegment: { } next })
                    {
                        Report(
                            next.FieldName.Value,
                            "$response.status has no subfields",
                            next.Location);
                    }
                }

                break;

            default:
                if (place is MappingPlace.Request or MappingPlace.Response)
                {
                    Report(
                        $"${name}",
                        "connector mappings cannot read a parent context",
                        path.Location);
                }

                break;
        }
    }

    private string? ValidateContextPath(PathSegmentNode segment, string typeName)
    {
        var currentType = (string?)typeName;

        for (var current = (PathSegmentNode?)segment;
            current is not null && currentType is not null;
            current = current.PathSegment)
        {
            currentType = ValidateContextField(
                currentType,
                current.FieldName.Value,
                current.Location);
        }

        return currentType;
    }

    private string? ValidateContextField(string typeName, string name, MappingLocation? location)
    {
        if (typeName == "HttpHeaders")
        {
            return null;
        }

        var field = routerContext.TryGetType(typeName, out var type)
            ? type.Fields.FirstOrDefault(f => f.Name == name)
            : null;
        if (field is null)
        {
            Report(name, $"the router context has no field named '{name}' at this path", location);
            return null;
        }

        if (!translated && routerContext.GeneratedFields.Contains(field))
        {
            Report(
                name,
                "only mappings generated by the Apollo connect translation can read this field",
                location);
            return null;
        }

        return field.Type.NamedType().Name.Value;
    }

    private void Report(string construct, string reason, MappingLocation? location)
        => Report(construct, reason, location?.Line ?? 1, location?.Column ?? 1, syntax: false);

    private void Report(string construct, string reason, int line, int column, bool syntax)
    {
        _valid = false;
        write(LogEntryBuilder.New()
            .SetMessage(
                MappingPlaceValidator_InvalidConstruct,
                construct,
                site,
                schema.Name,
                coordinate,
                line,
                column,
                reason.TrimEnd('.'))
            .SetCode(
                syntax
                    ? LogEntryCodes.MappingInvalidSyntax
                    : LogEntryCodes.MappingConstructNotAllowed)
            .SetSeverity(LogSeverity.Error)
            .SetSchema(schema)
            .SetCoordinate(coordinate)
            .SetExtension("line", line)
            .SetExtension("column", column)
            .Build());
    }
}
