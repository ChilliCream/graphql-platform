using System.Collections.Immutable;
using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// Represents the collection of errors returned from a specific source schema.
/// This class organizes errors into two categories: root-level errors without field paths and
/// field-specific errors organized by their GraphQL paths using an <see cref="ErrorTrie"/>.
/// </summary>
public sealed class SourceSchemaErrors
{
    /// <summary>
    /// Gets the collection of errors that are not associated with specific GraphQL field paths.
    /// </summary>
    public required ImmutableArray<IError> RootErrors { get; init; }

    /// <summary>
    /// Gets the trie structure containing errors organized by their GraphQL field paths.
    /// </summary>
    public required ErrorTrie Trie { get; init; }

    /// <summary>
    /// Creates a <see cref="SourceSchemaErrors"/> instance from a JSON array of GraphQL errors.
    /// </summary>
    /// <param name="json">
    /// A <see cref="JsonElement"/> representing the "errors" array from a GraphQL response.
    /// </param>
    /// <returns>
    /// A <see cref="SourceSchemaErrors"/> instance containing the parsed errors, or
    /// <c>null</c> if the JSON is not a valid array format.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when an error path contains unsupported element types (only strings and integer are supported).
    /// </exception>
    public static SourceSchemaErrors? From(SourceResultElement json)
    {
        if (json.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        ImmutableArray<IError>.Builder? rootErrors = null;
        var root = new ErrorTrie();
        var errorIndex = 0;

        foreach (var jsonError in json.EnumerateArray())
        {
            var error = CreateError(jsonError);

            if (error is null)
            {
                continue;
            }

            if (error.Path is null)
            {
                rootErrors ??= ImmutableArray.CreateBuilder<IError>();
                rootErrors.Add(error);
                continue;
            }

            root.AddError(error, errorIndex++);
        }

        return new SourceSchemaErrors
        {
            RootErrors = rootErrors?.ToImmutableArray() ?? [],
            Trie = root
        };
    }

    /// <summary>
    /// Creates a <see cref="SourceSchemaErrors"/> instance from errors that were already
    /// materialized, for example when a batched response was split into its items.
    /// </summary>
    /// <param name="errors">The errors that apply to one result.</param>
    internal static SourceSchemaErrors Create(ReadOnlySpan<IError> errors)
    {
        var root = new ErrorTrie();

        for (var i = 0; i < errors.Length; i++)
        {
            root.AddError(errors[i], i);
        }

        return new SourceSchemaErrors { RootErrors = [], Trie = root };
    }

    /// <summary>
    /// Creates the errors of a rejected request with their message and extensions, but without
    /// path and locations. Entries without a message are skipped.
    /// </summary>
    /// <param name="errors">The <c>errors</c> array of the response.</param>
    internal static ImmutableArray<IError> CreateRequestErrors(SourceResultElement errors)
    {
        if (errors.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var requestErrors = ImmutableArray.CreateBuilder<IError>();

        foreach (var jsonError in errors.EnumerateArray())
        {
            var error = CreateError(jsonError, rootName: null, includePath: false);

            if (error is not null)
            {
                requestErrors.Add(error);
            }
        }

        return requestErrors.ToImmutable();
    }

    /// <summary>
    /// Creates an error from a JSON error of a batched response, replacing the leading segment of
    /// its path with <paramref name="rootName"/> so the path reads as if the item had been
    /// requested on its own.
    /// </summary>
    /// <param name="jsonError">The JSON error to read.</param>
    /// <param name="rootName">The response name that replaces the leading path segment.</param>
    internal static IError? CreateRoutedError(SourceResultElement jsonError, string rootName)
        => CreateError(jsonError, rootName, includePath: true);

    private static IError? CreateError(SourceResultElement jsonError)
        => CreateError(jsonError, rootName: null, includePath: true);

    private static IError? CreateError(
        SourceResultElement jsonError,
        string? rootName,
        bool includePath)
    {
        if (jsonError.ValueKind is not JsonValueKind.Object)
        {
            return null;
        }

        if (jsonError.TryGetProperty("message", out var message)
            && message.ValueKind is JsonValueKind.String)
        {
            var errorBuilder = ErrorBuilder.New()
                .SetMessage(message.GetString()!);

            if (includePath
                && jsonError.TryGetProperty("path", out var path)
                && path.ValueKind == JsonValueKind.Array)
            {
                errorBuilder.SetPath(CreatePathFromJson(path, rootName));
            }

            if (jsonError.TryGetProperty("extensions", out var extensions)
                && extensions.ValueKind is JsonValueKind.Object)
            {
                foreach (var property in extensions.EnumerateObject())
                {
                    if (property is { Name: "code", Value.ValueKind: JsonValueKind.String })
                    {
                        var code = property.Value.GetString();
                        errorBuilder.SetCode(code);
                        continue;
                    }

                    var valueMemory = property.Value.GetRawValueAsMemory();

                    errorBuilder.SetExtension(property.Name, new RawJsonValue(valueMemory));
                }
            }

            return errorBuilder.Build();
        }

        return null;
    }

    private static Path CreatePathFromJson(SourceResultElement errorSubPath, string? rootName)
    {
        var path = Path.Root;
        var isFirst = true;

        foreach (var item in errorSubPath.EnumerateArray())
        {
            if (isFirst)
            {
                isFirst = false;

                if (rootName is not null)
                {
                    path = path.Append(rootName);
                    continue;
                }
            }

            path = item switch
            {
                { ValueKind: JsonValueKind.String } nameElement => path.Append(nameElement.GetString()!),
                { ValueKind: JsonValueKind.Number } indexElement => path.Append(indexElement.GetInt32()),
                _ => throw new InvalidOperationException("The error path contains an unsupported element.")
            };
        }

        return path;
    }
}
