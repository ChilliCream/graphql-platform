using System.Collections.Immutable;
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
            ReadTemplate(http.Url, isBaseUrl: false);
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
            ReadTemplate(header.Value, isBaseUrl: false);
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

    private void ReadTemplate(string? text, bool isBaseUrl)
    {
        if (text is not null)
        {
            var parts = ApolloTemplateParser.Parse(text, version);
            foreach (var part in parts.OfType<ApolloTemplateExpression>())
            {
                if (isBaseUrl
                    && source is not null
                    && HasDisallowedVariable(part.Mapping))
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

    private static bool HasDisallowedVariable(ApolloMappingDocumentNode mapping)
        => HasDisallowedVariable(mapping, []);

    private static bool HasDisallowedVariable(object? node, ImmutableHashSet<string> locals)
        => node switch
        {
            null => false,
            ApolloVariableNode { Name: { } name } =>
                name is not ("config" or "env") && !locals.Contains(name),
            ApolloMappingDocumentNode document => HasDisallowedVariable(document.Value, locals)
                || HasDisallowedVariable(document.Selection, locals),
            ApolloPathNode path => HasDisallowedVariableInPath(path, locals),
            ApolloExpressionHeadNode head => HasDisallowedVariable(head.Expression, locals),
            ApolloMethodStepNode method => method.Arguments is { } arguments
                && arguments.Any(argument => HasDisallowedVariable(argument, locals)),
            ApolloSelectionListNode selection =>
                selection.Items.Any(item => HasDisallowedVariable(item, locals)),
            ApolloPathSelectionNode selection => HasDisallowedVariable(selection.Path, locals),
            ApolloAliasedValueNode alias => HasDisallowedVariable(alias.Value, locals),
            ApolloAliasedGroupNode group => HasDisallowedVariable(group.Selection, locals),
            ApolloObjectNode obj => HasDisallowedVariable(obj.Selection, locals),
            ApolloArrayNode array => array.Items.Any(item => HasDisallowedVariable(item, locals)),
            ApolloOperatorNode op =>
                op.Operands.Any(operand => HasDisallowedVariable(operand, locals)),
            _ => false
        };

    private static bool HasDisallowedVariableInPath(
        ApolloPathNode path,
        ImmutableHashSet<string> locals)
    {
        if (HasDisallowedVariable(path.Head, locals))
        {
            return true;
        }

        foreach (var step in path.Steps)
        {
            if (step is ApolloMethodStepNode { Name: "as", Arguments: { Length: 1 or 2 } arguments }
                && arguments[0] is ApolloPathNode
                {
                    Head: ApolloVariableNode { Name: { } name },
                    Steps.IsEmpty: true,
                    Selection: null
                })
            {
                if (arguments.Length == 2 && HasDisallowedVariable(arguments[1], locals))
                {
                    return true;
                }

                locals = locals.Add(name);
            }
            else if (HasDisallowedVariable(step, locals))
            {
                return true;
            }
        }

        return HasDisallowedVariable(path.Selection, locals);
    }
}
