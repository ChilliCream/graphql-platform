using System.Text.Json;
using ChilliCream.Nitro.CommandLine.Services;
using HotChocolate.Fusion;

namespace ChilliCream.Nitro.CommandLine.Commands.Fusion;

internal static class FusionCompositionHelpers
{
    public static bool IsSchemaFile(string? fileName)
    {
        if (fileName is null)
        {
            return false;
        }

        return fileName.EndsWith(".graphql", StringComparison.OrdinalIgnoreCase)
            || fileName.EndsWith(".graphqls", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsExtensionsFile(string? fileName)
    {
        if (fileName is null)
        {
            return false;
        }

        var nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
        return nameWithoutExt.EndsWith("-extensions", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsRouterContextFile(string path, string? routerContextFile)
        => routerContextFile is not null
            && string.Equals(
                Path.GetFullPath(path),
                routerContextFile,
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal);

    public static async Task<Dictionary<string, LocalSourceSchema>> ReadSourceSchemasAsync(
        IFileSystem fileSystem,
        string? workingDirectory,
        IReadOnlyList<string> sourceSchemaFiles,
        CancellationToken cancellationToken,
        string? routerContextFile = null)
    {
        var sourceSchemas = new Dictionary<string, LocalSourceSchema>();

        try
        {
            foreach (var sourceSchemaFile in sourceSchemaFiles)
            {
                var (schemaName, sourceText, settings) = await ReadSourceSchemaAsync(
                    fileSystem,
                    workingDirectory,
                    sourceSchemaFile,
                    cancellationToken,
                    routerContextFile);

                var sourceSchema = new LocalSourceSchema(sourceText, settings, urlOverride: null);

                if (!sourceSchemas.TryAdd(schemaName, sourceSchema))
                {
                    settings.Dispose();
                    throw new ExitException(
                        Messages.DuplicateSourceSchemaName(schemaName));
                }
            }

            return sourceSchemas;
        }
        catch
        {
            foreach (var sourceSchema in sourceSchemas.Values)
            {
                sourceSchema.Settings.Dispose();
            }

            throw;
        }
    }

    public static async Task<(string SchemaName, SourceSchemaText SourceText, JsonDocument Settings)> ReadSourceSchemaAsync(
        IFileSystem fileSystem,
        string? workingDirectory,
        string sourceSchemaPath,
        CancellationToken cancellationToken,
        string? routerContextFile = null)
    {
        if (!Path.IsPathRooted(sourceSchemaPath))
        {
            sourceSchemaPath = Path.Combine(
                workingDirectory ?? fileSystem.GetCurrentDirectory(),
                sourceSchemaPath);
        }

        string? schemaFilePath = null;

        if (fileSystem.DirectoryExists(sourceSchemaPath))
        {
            schemaFilePath =
                fileSystem
                    .GetFiles(sourceSchemaPath, "*.graphql*", SearchOption.AllDirectories)
                    .FirstOrDefault(f =>
                    {
                        var name = Path.GetFileName(f);
                        return IsSchemaFile(name)
                            && !IsExtensionsFile(name)
                            && !IsRouterContextFile(f, routerContextFile);
                    });
        }
        else if (fileSystem.FileExists(sourceSchemaPath))
        {
            if (IsExtensionsFile(Path.GetFileName(sourceSchemaPath)))
            {
                throw new ExitException(Messages.SchemaExtensionsFileCannotBeUsedAsSchemaFile(sourceSchemaPath));
            }

            schemaFilePath = sourceSchemaPath;
        }

        if (schemaFilePath is null)
        {
            throw new ExitException(Messages.SchemaFileDoesNotExist(sourceSchemaPath));
        }

        var settingsFilePath = Path.Combine(
            Path.GetDirectoryName(schemaFilePath)!,
            Path.GetFileNameWithoutExtension(schemaFilePath) + "-settings.json");

        if (!fileSystem.FileExists(settingsFilePath))
        {
            throw new ExitException(Messages.SchemaSettingsFileDoesNotExist(settingsFilePath));
        }

        var settings = JsonDocument.Parse(
            await fileSystem.ReadAllBytesAsync(settingsFilePath, cancellationToken));

        if (!settings.RootElement.TryGetProperty("name", out var name)
            || name.ValueKind is not JsonValueKind.String
            || string.IsNullOrWhiteSpace(name.GetString()))
        {
            settings.Dispose();
            throw new ExitException(
                Messages.SourceSchemaSettingsNameInvalid(settingsFilePath));
        }

        var schemaName = name.GetString()!;

        try
        {
            var sourceText = await fileSystem.ReadAllTextAsync(
                schemaFilePath,
                cancellationToken);

            var extensionsFilePath = Path.Combine(
                Path.GetDirectoryName(schemaFilePath)!,
                Path.GetFileNameWithoutExtension(schemaFilePath)
                + "-extensions"
                + Path.GetExtension(schemaFilePath));

            string? extensionsSourceText = null;
            if (fileSystem.FileExists(extensionsFilePath))
            {
                extensionsSourceText = await fileSystem.ReadAllTextAsync(
                    extensionsFilePath,
                    cancellationToken);
            }

            return (
                schemaName,
                new SourceSchemaText(schemaName, sourceText, extensionsSourceText),
                settings);
        }
        catch
        {
            settings.Dispose();
            throw;
        }
    }

    public static async Task<Dictionary<string, LocalSourceSchema>>
        FetchRemoteSourceSchemasAsync(
            IFileSystem fileSystem,
            IReadOnlyList<RemoteSourceSchemaInput> inputs,
            IReadOnlySet<string> reservedSourceSchemaNames,
            HttpClient client,
            CancellationToken cancellationToken)
    {
        var preparedInputs = new List<PreparedRemoteSourceSchema>(inputs.Count);
        var sourceSchemaNames = new HashSet<string>(
            reservedSourceSchemaNames,
            StringComparer.Ordinal);

        try
        {
            foreach (var input in inputs)
            {
                if (!fileSystem.FileExists(input.SettingsFile))
                {
                    throw new ExitException(
                        Messages.SchemaSettingsFileDoesNotExist(input.SettingsFile));
                }

                var settings = JsonDocument.Parse(
                    await fileSystem.ReadAllBytesAsync(
                        input.SettingsFile,
                        cancellationToken));

                if (!settings.RootElement.TryGetProperty("name", out var name)
                    || name.ValueKind is not JsonValueKind.String
                    || string.IsNullOrWhiteSpace(name.GetString()))
                {
                    settings.Dispose();
                    throw new ExitException(
                        Messages.SourceSchemaSettingsNameInvalid(input.SettingsFile));
                }

                var sourceSchemaName = name.GetString()!;

                if (input.Name?.Equals(sourceSchemaName, StringComparison.Ordinal) is false)
                {
                    settings.Dispose();
                    throw new ExitException(Messages.WatchedSourceSchemaNameChanged());
                }

                if (!ApolloFederationSourceSchemaSettings.TryReadVersion(
                    sourceSchemaName,
                    settings.RootElement,
                    out var version,
                    out var errorMessage))
                {
                    settings.Dispose();
                    throw new ExitException(errorMessage);
                }

                if (!sourceSchemaNames.Add(sourceSchemaName))
                {
                    settings.Dispose();
                    throw new ExitException(
                        Messages.DuplicateSourceSchemaName(sourceSchemaName));
                }

                preparedInputs.Add(
                    new PreparedRemoteSourceSchema(
                        input,
                        sourceSchemaName,
                        settings,
                        version));
            }

            var sourceSchemas = new Dictionary<string, LocalSourceSchema>();

            foreach (var input in preparedInputs)
            {
                var sourceText = input.Version is null
                    ? await FetchSchemaDocumentAsync(
                        client,
                        input.Name,
                        input.Input.Endpoint,
                        cancellationToken)
                    : await FetchApolloFederationSchemaAsync(
                        client,
                        input.Name,
                        input.Input.Endpoint,
                        cancellationToken);

                sourceSchemas.Add(
                    input.Name,
                    new LocalSourceSchema(
                        new SourceSchemaText(input.Name, sourceText),
                        input.Settings,
                        urlOverride: null));
            }

            foreach (var input in preparedInputs)
            {
                input.Input.Name ??= input.Name;
            }

            return sourceSchemas;
        }
        catch
        {
            foreach (var input in preparedInputs)
            {
                input.Settings.Dispose();
            }

            throw;
        }
    }

    private static async Task<string> FetchSchemaDocumentAsync(
        HttpClient client,
        string sourceSchemaName,
        Uri endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            return await DefaultSchemaFetcher.FetchAsync(
                client,
                sourceSchemaName,
                endpoint,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
        catch (IOException)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
    }

    private static async Task<string> FetchApolloFederationSchemaAsync(
        HttpClient client,
        string sourceSchemaName,
        Uri endpoint,
        CancellationToken cancellationToken)
    {
        try
        {
            return await ApolloFederationSchemaFetcher.FetchAsync(
                client,
                sourceSchemaName,
                endpoint,
                cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
        catch (IOException)
        {
            throw new ExitException(
                Messages.SourceSchemaTransportFailed(sourceSchemaName));
        }
    }

    private readonly record struct PreparedRemoteSourceSchema(
        RemoteSourceSchemaInput Input,
        string Name,
        JsonDocument Settings,
        ApolloFederationVersion? Version);
}
