using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;
using IValueSelectionNode = HotChocolate.Fusion.Language.IValueSelectionNode;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Converts normalized Apollo connector applications into native directive arguments.
/// </summary>
internal sealed class ConnectDirectiveTranslator(
    MutableSchemaDefinition schema,
    ConnectVersion version)
{
    public Directive TranslateSource(
        SourceApplication source,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
    {
        List<ArgumentAssignment> arguments = [];
        if (source.Name is { } name)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Name, name));
        }

        if (source.Http is { } http)
        {
            if (http.BaseUrl is { } baseUrl && source.Name is not null)
            {
                arguments.Add(new ArgumentAssignment(
                    ArgumentNames.BaseUrl,
                    ApolloTemplateConverter.ConvertValue(baseUrl, version, bindings)));
            }

            AddHeaders(arguments, http.Headers, bindings);
            AddMapping(arguments, ArgumentNames.PathSegments, http.Path, bindings);
            AddMapping(arguments, ArgumentNames.QueryParams, http.QueryParams, bindings);
        }

        AddResponse(arguments, source.IsSuccess, source.Errors, bindings);
        return new Directive(schema.DirectiveDefinitions[DirectiveNames.HttpSource], arguments);
    }

    public Directive TranslateConnector(
        ConnectApplication connector,
        string selectionText,
        ApolloMappingDocumentNode selection,
        IOutputType type,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
    {
        var map = ApolloMappingConverter.Convert(selection, bindings, selectionText, type);
        List<ArgumentAssignment> arguments = [new(ArgumentNames.Selection, map)];
        if (connector.Http is not { } http)
        {
            return new Directive(schema.DirectiveDefinitions[DirectiveNames.Map], arguments);
        }

        if (connector.Source is { } source)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Source, source));
        }

        arguments.Add(new ArgumentAssignment(
            ArgumentNames.Method,
            new EnumValueNode(http.Method.ToString().ToUpperInvariant())));
        arguments.Add(new ArgumentAssignment(
            ArgumentNames.Route,
            ApolloTemplateConverter.ConvertRoute(http.Url, version, bindings)));
        AddMapping(arguments, ArgumentNames.Body, http.Body, bindings);
        AddMapping(arguments, ArgumentNames.PathSegments, http.Path, bindings);
        AddMapping(arguments, ArgumentNames.QueryParams, http.QueryParams, bindings);
        AddHeaders(arguments, http.Headers, bindings);
        AddResponse(arguments, connector.IsSuccess, connector.Errors, bindings);
        return new Directive(schema.DirectiveDefinitions[DirectiveNames.Http], arguments);
    }

    private void AddHeaders(
        List<ArgumentAssignment> arguments,
        IReadOnlyList<ConnectHeader> headers,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
    {
        if (headers.Count == 0)
        {
            return;
        }

        List<IValueNode> entries = [];
        foreach (var header in headers)
        {
            List<ObjectFieldNode> fields = [];
            if (header.Name is { } name)
            {
                fields.Add(new ObjectFieldNode(ArgumentNames.Name, name));
            }

            if (header.From is { } from)
            {
                fields.Add(new ObjectFieldNode(ArgumentNames.From, from));
            }

            if (header.Value is { } value)
            {
                fields.Add(new ObjectFieldNode(
                    ArgumentNames.Value,
                    ApolloTemplateConverter.ConvertValue(value, version, bindings)));
            }

            entries.Add(new ObjectValueNode(fields));
        }

        arguments.Add(new ArgumentAssignment(ArgumentNames.Headers, new ListValueNode(entries)));
    }

    private void AddResponse(
        List<ArgumentAssignment> arguments,
        string? isSuccess,
        ConnectErrors? errors,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
    {
        AddMapping(arguments, ArgumentNames.IsSuccess, isSuccess, bindings);
        if (errors is null)
        {
            return;
        }

        List<ObjectFieldNode> fields = [];
        if (errors.Message is { } message)
        {
            var value = ConvertMapping(message, bindings);
            fields.Add(new ObjectFieldNode(ArgumentNames.Message, value));
        }

        if (errors.Extensions is { } extensions)
        {
            var value = ConvertMapping(extensions, bindings);
            fields.Add(new ObjectFieldNode(ArgumentNames.Extensions, value));
        }

        arguments.Add(new ArgumentAssignment(ArgumentNames.Errors, new ObjectValueNode(fields)));
    }

    private void AddMapping(
        List<ArgumentAssignment> arguments,
        string name,
        string? text,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
    {
        if (text is not null)
        {
            arguments.Add(new ArgumentAssignment(name, ConvertMapping(text, bindings)));
        }
    }

    private string ConvertMapping(
        string text,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings)
        => ApolloMappingConverter.Convert(
            ApolloMappingParser.Parse(text, version), bindings, text, null);
}
