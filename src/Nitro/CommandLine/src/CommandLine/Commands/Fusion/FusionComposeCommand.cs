using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ChilliCream.Nitro.CommandLine.Services;
using HotChocolate.Fusion;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Packaging;

namespace ChilliCream.Nitro.CommandLine.Commands.Fusion;

internal sealed class FusionComposeCommand : Command
{
    private const int MaxArchiveOpenAttempts = 50;
    private static readonly TimeSpan s_archiveOpenRetryDelay = TimeSpan.FromMilliseconds(100);

    public FusionComposeCommand() : base("compose")
    {
        Description = "Compose multiple source schemas into a single composite schema.";

        Options.Add(Opt<OptionalSourceSchemaFileListOption>.Instance);
        Options.Add(Opt<OptionalSourceSchemaUrlListOption>.Instance);
        Options.Add(Opt<OptionalSourceSchemaSettingsFileListOption>.Instance);
        Options.Add(Opt<OptionalRouterContextFileOption>.Instance);
        Options.Add(Opt<OptionalFusionArchiveFileOption>.Instance);
        Options.Add(Opt<FusionEnvironmentOption>.Instance);
        Options.Add(Opt<CacheControlMergeBehaviorOption>.Instance);
        Options.Add(Opt<EnableGlobalObjectIdentificationOption>.Instance);
        Options.Add(Opt<EnumValuesMergeBehaviorOption>.Instance);
        Options.Add(Opt<NodeResolutionOption>.Instance);
        Options.Add(Opt<TagMergeBehaviorOption>.Instance);
        Options.Add(Opt<ShareableFieldRuntimeTypeRoutingOption>.Instance);
        Options.Add(Opt<AllowNonResolvableInterfaceObjectsOption>.Instance);
        Options.Add(Opt<IncludeSatisfiabilityPathsOption>.Instance);
        Options.Add(Opt<WatchModeOption>.Instance);
        Options.Add(Opt<WorkingDirectoryOption>.Instance);
        Options.Add(Opt<OptionalExcludeTagListOption>.Instance);
        Options.Add(Opt<OptionalRemoveSourceSchemaListOption>.Instance);

        this.AddGlobalNitroOptions();

        Validators.Add(result =>
        {
            var removeSourceSchemas =
                result.GetValue(Opt<OptionalRemoveSourceSchemaListOption>.Instance);
            var watchMode = result.GetValue(Opt<WatchModeOption>.Instance);

            if (removeSourceSchemas is { Count: > 0 } && watchMode)
            {
                result.AddError(
                    "The '--remove-source-schema' and '--watch' options cannot be combined.");
            }
        });

        this.AddExamples(
            """
            fusion compose \
              --source-schema-file ./products/schema.graphqls \
              --source-schema-url https://reviews.example.com/graphql \
              --source-schema-settings-file ./reviews/schema-settings.json \
              --archive ./gateway.far \
              --env "dev"
            """);

        this.SetActionWithExceptionHandling(ExecuteAsync);
    }

    private static async Task<int> ExecuteAsync(
        ICommandServices services,
        ParseResult parseResult,
        CancellationToken cancellationToken)
    {
        var console = services.GetRequiredService<INitroConsole>();
        var fileSystem = services.GetRequiredService<IFileSystem>();
        var environmentVariables = services.GetRequiredService<IEnvironmentVariableProvider>();

        var workingDirectory = parseResult.GetValue(Opt<WorkingDirectoryOption>.Instance)
            ?? fileSystem.GetCurrentDirectory();
        var sourceSchemaFiles = parseResult.GetValue(Opt<OptionalSourceSchemaFileListOption>.Instance) ?? [];
        var sourceSchemaUrlValues = parseResult
            .GetResult(Opt<OptionalSourceSchemaUrlListOption>.Instance)?
            .Tokens
            .Select(token => token.Value)
            .ToList() ?? [];
        var sourceSchemaSettingsFiles = parseResult
            .GetResult(Opt<OptionalSourceSchemaSettingsFileListOption>.Instance)?
            .Tokens
            .Select(token => token.Value)
            .ToList() ?? [];
        var routerContextFile = parseResult.GetValue(Opt<OptionalRouterContextFileOption>.Instance);
        var archiveFile = parseResult.GetValue(Opt<OptionalFusionArchiveFileOption>.Instance);
        var environment = parseResult.GetValue(Opt<FusionEnvironmentOption>.Instance);
        var cacheControlMergeBehaviorOption = Opt<CacheControlMergeBehaviorOption>.Instance;
        var cacheControlMergeBehavior = parseResult.Tokens.Any(
            static token => token.Value == CacheControlMergeBehaviorOption.OptionName)
            ? parseResult.GetValue(cacheControlMergeBehaviorOption)
            : null;
        var enableGlobalObjectIdentification = parseResult.GetValue(
            Opt<EnableGlobalObjectIdentificationOption>.Instance);
        var enumValuesMergeBehaviorOption = Opt<EnumValuesMergeBehaviorOption>.Instance;
        var enumValuesMergeBehavior = parseResult.Tokens.Any(
            static token => token.Value == EnumValuesMergeBehaviorOption.OptionName)
            ? parseResult.GetValue(enumValuesMergeBehaviorOption)
            : null;
        var nodeResolutionOption = Opt<NodeResolutionOption>.Instance;
        var nodeResolution = parseResult.Tokens.Any(
            static token => token.Value == NodeResolutionOption.OptionName)
            ? parseResult.GetValue(nodeResolutionOption)
            : null;
        var tagMergeBehaviorOption = Opt<TagMergeBehaviorOption>.Instance;
        var tagMergeBehavior = parseResult.Tokens.Any(
            static token => token.Value == TagMergeBehaviorOption.OptionName)
            ? parseResult.GetValue(tagMergeBehaviorOption)
            : null;
        var shareableFieldRuntimeTypeRoutingOption =
            Opt<ShareableFieldRuntimeTypeRoutingOption>.Instance;
        var shareableFieldRuntimeTypeRouting = parseResult.Tokens.Any(
            static token => token.Value == ShareableFieldRuntimeTypeRoutingOption.OptionName)
            ? parseResult.GetValue(shareableFieldRuntimeTypeRoutingOption)
            : null;
        var allowNonResolvableInterfaceObjects = parseResult.GetValue(
            Opt<AllowNonResolvableInterfaceObjectsOption>.Instance);
        var includeSatisfiabilityPaths = parseResult.GetValue(
            Opt<IncludeSatisfiabilityPathsOption>.Instance);
        var watchMode = parseResult.GetValue(Opt<WatchModeOption>.Instance);
        var tagsToExclude = parseResult.GetValue(Opt<OptionalExcludeTagListOption>.Instance);
        var removeSourceSchemas = parseResult.GetValue(Opt<OptionalRemoveSourceSchemaListOption>.Instance) ?? [];
        archiveFile ??= workingDirectory;

        var remoteSourceSchemaInputs = new List<RemoteSourceSchemaInput>(
            sourceSchemaUrlValues.Count);

        if (sourceSchemaUrlValues.Count != sourceSchemaSettingsFiles.Count)
        {
            throw new ExitException(Messages.SourceSchemaUrlSettingsCountMismatch());
        }

        for (var i = 0; i < sourceSchemaUrlValues.Count; i++)
        {
            var url = sourceSchemaUrlValues[i];
            if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
                || endpoint.Scheme is not ("http" or "https")
                || !string.IsNullOrEmpty(endpoint.UserInfo)
                || !string.IsNullOrEmpty(endpoint.Fragment))
            {
                throw new ExitException(Messages.SourceSchemaUrlInvalid());
            }

            var settingsFile = sourceSchemaSettingsFiles[i];
            if (!Path.IsPathRooted(settingsFile))
            {
                settingsFile = Path.Combine(workingDirectory, settingsFile);
            }

            remoteSourceSchemaInputs.Add(new(endpoint, settingsFile));
        }

        var compositionSettings = new CompositionSettings
        {
            Merger = new CompositionSettings.MergerSettings
            {
                CacheControlMergeBehavior = cacheControlMergeBehavior,
                EnableGlobalObjectIdentification = enableGlobalObjectIdentification,
                EnumValuesMergeBehavior = enumValuesMergeBehavior,
                NodeResolution = nodeResolution,
                TagMergeBehavior = tagMergeBehavior
            },
            Satisfiability = new CompositionSettings.SatisfiabilitySettings
            {
                IncludeSatisfiabilityPaths = includeSatisfiabilityPaths
            },
            Preprocessor = new CompositionSettings.PreprocessorSettings
            {
                ExcludeByTag = tagsToExclude?.ToHashSet()
            },
            ApolloFederationCompatibility =
                new CompositionSettings.ApolloFederationCompatibilitySettings
                {
                    AllowNonResolvableInterfaceObjects =
                        allowNonResolvableInterfaceObjects,
                    ShareableFieldRuntimeTypeRouting = shareableFieldRuntimeTypeRouting
                }
        };

        if (fileSystem.DirectoryExists(archiveFile))
        {
            archiveFile = Path.Combine(archiveFile, "gateway.far");
        }
        else if (!Path.IsPathRooted(archiveFile))
        {
            archiveFile = Path.Combine(workingDirectory, archiveFile);
        }

        string? routerContextSourceText = null;

        if (routerContextFile is not null)
        {
            routerContextFile = Path.GetFullPath(Path.Combine(workingDirectory, routerContextFile));

            if (!fileSystem.FileExists(routerContextFile))
            {
                throw new ExitException($"Router context file '{routerContextFile}' does not exist.");
            }

            routerContextSourceText = await fileSystem.ReadAllTextAsync(routerContextFile, cancellationToken);
        }

        if (sourceSchemaFiles.Count == 0
            && remoteSourceSchemaInputs.Count == 0
            && removeSourceSchemas.Count == 0)
        {
            sourceSchemaFiles.AddRange(
                fileSystem.GetFiles(workingDirectory, "*.graphql*", SearchOption.AllDirectories)
                    .Where(f => FusionCompositionHelpers.IsSchemaFile(Path.GetFileName(f))
                        && !IsRouterContextFile(f, routerContextFile)));
        }
        else
        {
            for (var i = 0; i < sourceSchemaFiles.Count; i++)
            {
                var sourceSchemaFile = sourceSchemaFiles[i];
                if (!Path.IsPathRooted(sourceSchemaFile))
                {
                    sourceSchemaFiles[i] = Path.Combine(workingDirectory, sourceSchemaFile);
                }
            }
        }

        using var httpClient = remoteSourceSchemaInputs.Count > 0
            ? services.GetRequiredService<IHttpClientFactory>()
                .CreateClient("fusion-composition")
            : null;

        if (watchMode)
        {
            return await WatchComposeAsync(
                console,
                fileSystem,
                environmentVariables,
                workingDirectory,
                sourceSchemaFiles,
                remoteSourceSchemaInputs,
                archiveFile,
                environment,
                compositionSettings,
                routerContextFile,
                routerContextSourceText,
                httpClient,
                cancellationToken);
        }

        return await ComposeAsync(
            console,
            fileSystem,
            environmentVariables,
            workingDirectory,
            sourceSchemaFiles,
            remoteSourceSchemaInputs,
            archiveFile,
            environment,
            compositionSettings,
            routerContextFile,
            routerContextSourceText,
            httpClient,
            watchedSourceSchemaNames: null,
            removeSourceSchemas,
            cancellationToken);
    }

    private static async Task<int> WatchComposeAsync(
        INitroConsole console,
        IFileSystem fileSystem,
        IEnvironmentVariableProvider environmentVariables,
        string workingDirectory,
        List<string> sourceSchemaFiles,
        List<RemoteSourceSchemaInput> remoteSourceSchemaInputs,
        string archiveFile,
        string? environment,
        CompositionSettings compositionSettings,
        string? routerContextFile,
        string? routerContextSourceText,
        HttpClient? httpClient,
        CancellationToken cancellationToken)
    {
        console.WriteLine("🔍 Starting watch mode...");
        var watchedSourceSchemaNames = new HashSet<string>(StringComparer.Ordinal);

        // Initial composition
        var initialResult = await ComposeAsync(
            console,
            fileSystem,
            environmentVariables,
            workingDirectory,
            sourceSchemaFiles,
            remoteSourceSchemaInputs,
            archiveFile,
            environment,
            compositionSettings,
            routerContextFile,
            routerContextSourceText,
            httpClient,
            watchedSourceSchemaNames,
            [],
            cancellationToken);

        if (initialResult != 0)
        {
            return initialResult;
        }

        // Queues at most one pending composition request while one is running.
        var compositionChannel = Channel.CreateBounded<string>(
            new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });

        // start the composition processor task
        var compositionTask = ProcessCompositionRequestsAsync(
            compositionChannel.Reader,
            console,
            fileSystem,
            environmentVariables,
            workingDirectory,
            sourceSchemaFiles,
            remoteSourceSchemaInputs,
            archiveFile,
            environment,
            compositionSettings,
            routerContextFile,
            routerContextSourceText,
            httpClient,
            watchedSourceSchemaNames,
            cancellationToken);

        var sourceSchemaFileWatchers = new List<FileSystemWatcher>();

        foreach (var sourceSchemaPath in sourceSchemaFiles)
        {
            if (fileSystem.DirectoryExists(sourceSchemaPath))
            {
                CreateSourceSchemaWatcher(
                    sourceSchemaFileWatchers,
                    fileSystem,
                    sourceSchemaPath,
                    compositionChannel.Writer);
            }
            else if (FusionCompositionHelpers.IsSchemaFile(sourceSchemaPath))
            {
                var sourceSchemaDirectory = Path.GetDirectoryName(sourceSchemaPath)!;
                CreateSourceSchemaWatcher(
                    sourceSchemaFileWatchers,
                    fileSystem,
                    sourceSchemaDirectory,
                    compositionChannel.Writer);
            }
            else
            {
                console.Error.WriteErrorLine($"❌ The path '{sourceSchemaPath}' does not exist.");
                return 1;
            }
        }

        foreach (var remoteSourceSchemaInput in remoteSourceSchemaInputs)
        {
            CreateRemoteSourceSchemaSettingsWatcher(
                sourceSchemaFileWatchers,
                remoteSourceSchemaInput.SettingsFile,
                compositionChannel.Writer);
        }

        console.WriteLine($"👀 Watching for changes in {workingDirectory}");
        console.WriteLine("Press Ctrl+C to stop watching...");

        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            console.WriteLine("\n🛑 Watch mode stopped.");
        }
        finally
        {
            compositionChannel.Writer.Complete();

            foreach (var watcher in sourceSchemaFileWatchers)
            {
                watcher.Dispose();
            }

            try
            {
                await compositionTask;
            }
            catch (OperationCanceledException)
            {
                // expected when cancellation is requested
            }
        }

        return 0;
    }

    private static void CreateSourceSchemaWatcher(
        List<FileSystemWatcher> watchers,
        IFileSystem fileSystem,
        string sourceSchemaDirectory,
        ChannelWriter<string> writer)
    {
        var schemaFileWatcher = new FileSystemWatcher(sourceSchemaDirectory);
        schemaFileWatcher.Filter = "*.*";

        schemaFileWatcher.NotifyFilter = NotifyFilters.CreationTime | NotifyFilters.LastWrite | NotifyFilters.FileName;
        schemaFileWatcher.Changed += (_, e) => OnSourceSchemaFileChanged(e);
        schemaFileWatcher.Created += (_, e) => OnSourceSchemaFileChanged(e);
        schemaFileWatcher.Deleted += (_, e) => OnSourceSchemaFileChanged(e);
        schemaFileWatcher.Renamed += (_, e) => OnSourceSchemaFileChanged(e);
        schemaFileWatcher.EnableRaisingEvents = true;

        watchers.Add(schemaFileWatcher);

        void OnSourceSchemaFileChanged(FileSystemEventArgs e)
        {
            var extension = Path.GetExtension(e.Name)?.ToLower();
            var fileName = Path.GetFileNameWithoutExtension(e.Name);
            var directoryName = Path.GetDirectoryName(e.FullPath)!;

            if (extension is ".json")
            {
                if (fileName?.EndsWith("-settings") == true)
                {
                    var schemaName = fileName[..^"-settings".Length];
                    var schemaFilePath = Path.Combine(directoryName, schemaName + ".graphql");

                    if (fileSystem.FileExists(schemaFilePath))
                    {
                        TriggerComposition($"Settings of schema `{schemaFilePath}` were modified.");
                    }
                    else if (fileSystem.FileExists(schemaFilePath + "s"))
                    {
                        TriggerComposition(
                            $"Source schema settings file {e.ChangeType.ToString().ToLower()}: {e.FullPath}");
                    }
                }
            }
            else if (extension is ".graphql" or ".graphqls")
            {
                var settingsFile = Path.Combine(directoryName, $"{fileName}-settings.json");
                if (fileSystem.FileExists(settingsFile))
                {
                    TriggerComposition($"Source schema file {e.ChangeType.ToString().ToLower()}: {e.FullPath}");
                }
            }
        }

        void TriggerComposition(string reason)
            => writer.TryWrite(reason);
    }

    private static void CreateRemoteSourceSchemaSettingsWatcher(
        List<FileSystemWatcher> watchers,
        string sourceSchemaSettingsFile,
        ChannelWriter<string> writer)
    {
        var watcher = new FileSystemWatcher(
            Path.GetDirectoryName(sourceSchemaSettingsFile)!,
            Path.GetFileName(sourceSchemaSettingsFile))
        {
            NotifyFilter = NotifyFilters.CreationTime
                | NotifyFilters.LastWrite
                | NotifyFilters.FileName,
            EnableRaisingEvents = true
        };

        watcher.Changed += (_, e) => TriggerComposition(e);
        watcher.Created += (_, e) => TriggerComposition(e);
        watcher.Deleted += (_, e) => TriggerComposition(e);
        watcher.Renamed += (_, e) => TriggerComposition(e);
        watchers.Add(watcher);

        void TriggerComposition(FileSystemEventArgs eventArgs)
            => writer.TryWrite(
                "Source schema settings file "
                + $"{eventArgs.ChangeType.ToString().ToLowerInvariant()}: {eventArgs.FullPath}");
    }

    private static async Task ProcessCompositionRequestsAsync(
        ChannelReader<string> reader,
        INitroConsole console,
        IFileSystem fileSystem,
        IEnvironmentVariableProvider environmentVariables,
        string workingDirectory,
        List<string> sourceSchemaFiles,
        List<RemoteSourceSchemaInput> remoteSourceSchemaInputs,
        string archiveFile,
        string? environment,
        CompositionSettings compositionSettings,
        string? routerContextFile,
        string? routerContextSourceText,
        HttpClient? httpClient,
        HashSet<string> watchedSourceSchemaNames,
        CancellationToken cancellationToken)
    {
        var lastComposition = DateTime.MinValue;

        await foreach (var reason in reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                // Debounce rapid file changes (wait at least 500ms between compositions)
                var now = DateTime.UtcNow;
                var timeSinceLastComposition = now - lastComposition;

                if (timeSinceLastComposition.TotalMilliseconds < 500)
                {
                    var delayTime = 500 - (int)timeSinceLastComposition.TotalMilliseconds;
                    await Task.Delay(delayTime, cancellationToken);
                }

                lastComposition = DateTime.UtcNow;

                console.WriteLine($"\n🔄 {reason}");

                // Add a small delay to ensure file operations are complete
                await Task.Delay(200, cancellationToken);

                await ComposeAsync(
                    console,
                    fileSystem,
                    environmentVariables,
                    workingDirectory,
                    sourceSchemaFiles,
                    remoteSourceSchemaInputs,
                    archiveFile,
                    environment,
                    compositionSettings,
                    routerContextFile,
                    routerContextSourceText,
                    httpClient,
                    watchedSourceSchemaNames,
                    [],
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                console.Error.WriteErrorLine($"❌ Error during recomposition: {ex.Message}");
            }
            finally
            {
                console.WriteLine("👀 Watching for changes...");
            }
        }
    }

    private static async Task<int> ComposeAsync(
        INitroConsole console,
        IFileSystem fileSystem,
        IEnvironmentVariableProvider environmentVariables,
        string workingDirectory,
        List<string> sourceSchemaFiles,
        List<RemoteSourceSchemaInput> remoteSourceSchemaInputs,
        string archiveFile,
        string? environment,
        CompositionSettings compositionSettings,
        string? routerContextFile,
        string? routerContextSourceText,
        HttpClient? httpClient,
        HashSet<string>? watchedSourceSchemaNames,
        IReadOnlyList<string> removeSourceSchemas,
        CancellationToken cancellationToken)
    {
        environment ??= environmentVariables.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Development";
        var ownedSettings = new List<JsonDocument>();

        try
        {
            IReadOnlyList<string> compositionFiles = routerContextFile is null
                ? sourceSchemaFiles
                : sourceSchemaFiles.Select(ResolveSourceSchemaFile).ToArray();

            var sourceSchemas = await FusionCompositionHelpers.ReadSourceSchemasAsync(
                fileSystem,
                workingDirectory,
                compositionFiles,
                cancellationToken);
            ownedSettings.AddRange(sourceSchemas.Values.Select(value => value.Settings));

            if (watchedSourceSchemaNames is { Count: > 0 })
            {
                var remoteSourceSchemaNames = remoteSourceSchemaInputs
                    .Select(input => input.Name)
                    .Where(static name => name is not null)
                    .ToHashSet(StringComparer.Ordinal);
                var expectedLocalSourceSchemaNames = watchedSourceSchemaNames
                    .Where(name => !remoteSourceSchemaNames.Contains(name))
                    .ToHashSet(StringComparer.Ordinal);

                if (!expectedLocalSourceSchemaNames.SetEquals(sourceSchemas.Keys))
                {
                    throw new ExitException(Messages.WatchedSourceSchemaNameChanged());
                }
            }

            if (remoteSourceSchemaInputs.Count > 0)
            {
                var remoteSourceSchemas = await FusionCompositionHelpers
                    .FetchRemoteSourceSchemasAsync(
                        fileSystem,
                        remoteSourceSchemaInputs,
                        sourceSchemas.Keys.ToHashSet(StringComparer.Ordinal),
                        httpClient!,
                        cancellationToken);
                ownedSettings.AddRange(
                    remoteSourceSchemas.Values.Select(value => value.Settings));

                foreach (var (sourceSchemaName, sourceSchema) in remoteSourceSchemas)
                {
                    if (!sourceSchemas.TryAdd(sourceSchemaName, sourceSchema))
                    {
                        throw new ExitException(
                            Messages.DuplicateSourceSchemaName(sourceSchemaName));
                    }
                }
            }

            if (watchedSourceSchemaNames is not null)
            {
                if (watchedSourceSchemaNames.Count == 0)
                {
                    watchedSourceSchemaNames.UnionWith(sourceSchemas.Keys);
                }
                else if (!watchedSourceSchemaNames.SetEquals(sourceSchemas.Keys))
                {
                    throw new ExitException(Messages.WatchedSourceSchemaNameChanged());
                }
            }

            using var archive = await OpenOrCreateArchiveAsync(
                fileSystem,
                archiveFile,
                cancellationToken);

            if (removeSourceSchemas.Count > 0)
            {
                var sourceSchemaNames = await archive.GetSourceSchemaNamesAsync(cancellationToken);
                var existing = sourceSchemaNames.ToHashSet(StringComparer.Ordinal);

                var missingSourceSchema =
                    removeSourceSchemas.FirstOrDefault(name => !existing.Contains(name));

                if (missingSourceSchema is not null)
                {
                    console.Error.WriteErrorLine(
                        Messages.SourceSchemaDoesNotExistInArchive(missingSourceSchema, archiveFile));
                    return 1;
                }

                foreach (var name in removeSourceSchemas)
                {
                    await archive.RemoveSourceSchemaConfigurationAsync(name, cancellationToken);
                }
            }

            var compositionLog = new CompositionLog();

            var result = await CompositionHelper.ComposeAsync(
                compositionLog,
                sourceSchemas,
                archive,
                environment,
                preferDevUrls: false,
                compositionSettings,
                legacyArchive: null,
                cancellationToken,
                routerContextSourceText);

            WriteCompositionLog(
                compositionLog,
                console.Out,
                writeAsGraphQLComments: false);

            if (!compositionLog.IsEmpty)
            {
                console.Out.WriteLine();
            }

            if (result.IsFailure)
            {
                foreach (var error in result.Errors)
                {
                    console.Error.WriteErrorLine(error.Message);
                }

                return 1;
            }

            console.WriteLine($"✅ Composite schema written to '{archiveFile}'.");

            return 0;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            console.Error.WriteErrorLine(e.Message.EscapeMarkup());
            return 1;
        }
        finally
        {
            foreach (var settings in ownedSettings)
            {
                settings.Dispose();
            }
        }

        string ResolveSourceSchemaFile(string input)
        {
            var path = Path.Combine(workingDirectory, input);
            if (!fileSystem.DirectoryExists(path))
            {
                return input;
            }

            var schemaFile = fileSystem.GetFiles(path, "*.graphql*", SearchOption.AllDirectories)
                .FirstOrDefault(f => FusionCompositionHelpers.IsSchemaFile(Path.GetFileName(f))
                    && !FusionCompositionHelpers.IsExtensionsFile(Path.GetFileName(f))
                    && !IsRouterContextFile(f, routerContextFile));

            return schemaFile is null
                ? throw new ExitException(Messages.SchemaFileDoesNotExist(path))
                : Path.GetFullPath(schemaFile);
        }
    }

    private static bool IsRouterContextFile(string path, string? routerContextFile)
        => routerContextFile is not null
            && string.Equals(
                Path.GetFullPath(path),
                routerContextFile,
                OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal);

    /// <summary>
    /// Opens the archive for update, or creates it when it does not exist. An attempt
    /// that fails with an <see cref="IOException"/>, such as a sharing violation from a
    /// concurrent reader, is retried at a fixed delay; after
    /// <see cref="MaxArchiveOpenAttempts"/> attempts the exception propagates.
    /// </summary>
    private static async Task<FusionArchive> OpenOrCreateArchiveAsync(
        IFileSystem fileSystem,
        string archiveFile,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return fileSystem.FileExists(archiveFile) || File.Exists(archiveFile)
                    ? FusionArchive.Open(archiveFile, mode: FusionArchiveMode.Update)
                    : FusionArchive.Create(archiveFile);
            }
            catch (IOException) when (attempt < MaxArchiveOpenAttempts)
            {
                // Retry: the archive is briefly locked by a concurrent reader.
            }

            await Task.Delay(s_archiveOpenRetryDelay, cancellationToken);
        }
    }

    public static void WriteCompositionLog(
        CompositionLog compositionLog,
        IAnsiConsole output,
        bool writeAsGraphQLComments)
    {
        Console.OutputEncoding = Encoding.UTF8;

        foreach (var entry in compositionLog)
        {
            var emoji = entry.Severity switch
            {
                LogSeverity.Error => "❌",
                LogSeverity.Info => "ℹ️",
                LogSeverity.Warning => "⚠️",
                _ => throw new InvalidOperationException()
            };

            var abbreviatedSeverity = entry.Severity switch
            {
                LogSeverity.Error => "ERR",
                LogSeverity.Info => "INF",
                LogSeverity.Warning => "WRN",
                _ => throw new InvalidOperationException()
            };

            var message = $"{emoji} [{abbreviatedSeverity}] {FormatMultilineMessage(entry.Message)} ({entry.Code})";

            if (entry.ExtensionsFormatter is not null)
            {
                message +=
                    Environment.NewLine
                    + "   "
                    + FormatMultilineMessage(entry.ExtensionsFormatter.Invoke(entry.Extensions));
            }

            if (writeAsGraphQLComments)
            {
                message = $"# {message.Replace(Environment.NewLine, Environment.NewLine + "# ")}";
            }

            output.WriteLine(message);
        }
    }

    /// <summary>
    /// Indents every line after the first by three spaces, preserving the first line.
    /// </summary>
    private static string FormatMultilineMessage(string message)
    {
        var lines = message.Split(Environment.NewLine);

        if (lines.Length <= 1)
        {
            return message;
        }

        return string.Join(Environment.NewLine + "   ", lines);
    }
}
