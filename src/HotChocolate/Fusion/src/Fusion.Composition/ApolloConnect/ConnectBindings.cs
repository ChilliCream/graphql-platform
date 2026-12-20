using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Language;
using HotChocolate.Utilities;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Resolves external variable paths in one Apollo source or connector application.
/// </summary>
internal sealed class ConnectBindings(
    ConnectVersion version,
    string? source,
    ConnectRouterContext context)
{
    private readonly ApolloVariableReferences _references = new();
    private readonly Dictionary<string, IValueSelectionNode> _bindings =
        [with(StringComparer.Ordinal)];

    public IReadOnlyDictionary<string, IValueSelectionNode> Values => _bindings;

    public IEnumerable<string[]> ParentPaths => _references.Items
        .Where(item => item.Name == "this")
        .Select(item => item.Keys.Select(key => key.Name).ToArray());

    public IEnumerable<string[]> BatchPaths => _references.Items
        .Where(item => item.Name == "batch")
        .Select(item => item.Keys.Select(key => key.Name).ToArray());

    public void Read(SourceApplication application)
    {
        if (application.Http is { } http)
        {
            ReadTemplate(http.BaseUrl, isBaseUrl: true);
            ReadHeaders(http.Headers);
            ReadMapping(http.Path);
            ReadMapping(http.QueryParams);
        }

        ReadResponse(application.IsSuccess, application.Errors);
        BindExternalVariables();
    }

    public void Read(ConnectApplication application, ApolloMappingDocumentNode selection)
    {
        if (application.Http is { } http)
        {
            ReadTemplate(http.Url);
            ReadHeaders(http.Headers);
            ReadMapping(http.Body);
            ReadMapping(http.Path);
            ReadMapping(http.QueryParams);
        }

        _references.Read(selection);
        ReadResponse(application.IsSuccess, application.Errors);
        BindExternalVariables();
    }

    public void Bind(string apollo, string native)
        => _bindings[apollo] = FieldSelectionMapParser.Parse(native);

    private void ReadHeaders(IEnumerable<ConnectHeader> headers)
    {
        foreach (var header in headers)
        {
            ReadTemplate(header.Value);
        }
    }

    private void ReadResponse(string? isSuccess, ConnectErrors? errors)
    {
        ReadMapping(isSuccess);
        ReadMapping(errors?.Message);
        ReadMapping(errors?.Extensions);
    }

    private void ReadMapping(string? text)
    {
        if (text is not null)
        {
            _references.Read(ApolloMappingParser.Parse(text, version));
        }
    }

    private void ReadTemplate(string? text, bool isBaseUrl = false)
    {
        if (text is not null)
        {
            var parts = ApolloTemplateParser.Parse(text, version);
            foreach (var part in parts.OfType<ApolloTemplateExpression>())
            {
                if (isBaseUrl
                    && source is not null
                    && ApolloTemplateConverter.HasDisallowedVariable(part.Mapping))
                {
                    throw Mapping.ThrowHelper.BaseUrlDisallowedVariable(
                        new ApolloMappingReader(text),
                        part.Start,
                        source);
                }

                _references.Read(part.Mapping);
            }
        }
    }

    private void BindExternalVariables()
    {
        foreach (var (name, keys) in _references.Items)
        {
            switch (name)
            {
                case "args" when keys is [var arg, ..]:
                    if (!arg.Name.IsValidGraphQLName())
                    {
                        throw Mapping.ThrowHelper.InvalidArgumentKey(arg);
                    }

                    Bind($"$args.{arg.Name}", $"$args.{arg.Name}");
                    break;
                case "request" when keys is [{ Name: "headers" }, ..]:
                    Bind("$request.headers", "$context.http.request.headers");
                    break;
                case "status":
                    Bind("$status", "$response.status");
                    break;
                case "response" when keys is [{ Name: "headers" }, ..]:
                    Bind("$response.headers", "$response.headers");
                    break;
                case "config":
                    Bind("$config", source is null ? "$({})" : context.BindConfig(source));
                    break;
                case "env" when keys is [var variable, ..]:
                    Bind(
                        $"$env.{FormatKey(variable.Name)}",
                        context.BindEnvironmentVariable(variable.Name));
                    break;
                case "context":
                    Bind("$context", context.BindContext());
                    break;
            }
        }
    }

    private static string FormatKey(string key)
        => key.Length > 0 && (key[0] == '_' || char.IsAsciiLetter(key[0]))
            && key.All(static c => c == '_' || char.IsAsciiLetterOrDigit(c))
                ? key
                : new HotChocolate.Language.StringValueNode(key).ToString(indented: false);
}
