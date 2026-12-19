using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Logging.Contracts;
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
    ConnectVersion version,
    ICompositionLog log)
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
                    ApolloTemplateConverter.ConvertBaseUrl(
                        baseUrl, version, bindings, log, source.Name, schema.Name)));
            }

            AddHeaders(arguments, http.Headers, bindings);
            AddMapping(arguments, ArgumentNames.PathSegments, http.Path, bindings, null);
            AddMapping(arguments, ArgumentNames.QueryParams, http.QueryParams, bindings, null);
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
        var map = ApolloMappingConverter.Convert(
            selection, bindings, selectionText, type, log);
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
            ApolloTemplateConverter.ConvertRoute(http.Url, version, bindings, log)));
        AddMapping(arguments, ArgumentNames.Body, http.Body, bindings, null);
        AddMapping(arguments, ArgumentNames.PathSegments, http.Path, bindings, null);
        AddMapping(arguments, ArgumentNames.QueryParams, http.QueryParams, bindings, null);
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
                    ApolloTemplateConverter.ConvertValue(value, version, bindings, log)));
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
        AddMapping(arguments, ArgumentNames.IsSuccess, isSuccess, bindings, null);
        if (errors is null)
        {
            return;
        }

        List<ObjectFieldNode> fields = [];
        if (errors.Message is { } message)
        {
            var value = ConvertMapping(message, bindings, null);
            fields.Add(new ObjectFieldNode(ArgumentNames.Message, value));
        }

        if (errors.Extensions is { } extensions)
        {
            var value = ConvertMapping(extensions, bindings, null);
            fields.Add(new ObjectFieldNode(ArgumentNames.Extensions, value));
        }

        arguments.Add(new ArgumentAssignment(ArgumentNames.Errors, new ObjectValueNode(fields)));
    }

    private void AddMapping(
        List<ArgumentAssignment> arguments,
        string name,
        string? text,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        IType? type)
    {
        if (text is not null)
        {
            arguments.Add(new ArgumentAssignment(name, ConvertMapping(text, bindings, type)));
        }
    }

    private string ConvertMapping(
        string text,
        IReadOnlyDictionary<string, IValueSelectionNode> bindings,
        IType? type)
        => ApolloMappingConverter.Convert(
            ApolloMappingParser.Parse(text, version), bindings, text, type, log);
}
