using System.Buffers;
using System.IO.Packaging;
using System.Net.Mime;
using System.Text;
using System.Text.Json;
using HotChocolate.Language;
using HotChocolate.Language.Utilities;
using static ChilliCream.Nitro.CommandLine.FusionCompatibility.FusionAbstractionResources;
using static ChilliCream.Nitro.CommandLine.FusionCompatibility.FusionGraphPackageConstants;
using static HotChocolate.Language.Utf8GraphQLParser;

namespace ChilliCream.Nitro.CommandLine.FusionCompatibility;

/// <summary>
/// <para>
/// A package that contains the Fusion graph document which is used to configure
/// a Fusion GraphQL gateway.
/// </para>
/// <para>
/// Besides the Fusion graph document the package can also contain a schema file and
/// all subgraph configurations it was composed of.
/// </para>
/// </summary>
public sealed class FusionGraphPackage : IDisposable, IAsyncDisposable
{
    private static readonly SyntaxSerializerOptions s_syntaxSerializerOptions =
        new()
        {
            Indented = true,
            PrintWidth = 80
        };

    private readonly Package _package;

    private FusionGraphPackage(Package package)
    {
        _package = package;
    }

    /// <summary>
    /// Opens or creates a Fusion graph package.
    /// </summary>
    /// <param name="stream">
    /// The stream that contains the Fusion graph package.
    /// </param>
    /// <param name="access">
    /// The access mode for the Fusion graph package.
    /// </param>
    /// <returns>The opened Fusion graph package.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="stream"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="access"/> is not <see cref="FileAccess.Read"/> or
    /// <see cref="FileAccess.ReadWrite"/>.
    /// </exception>
    public static FusionGraphPackage Open(
        Stream stream,
        FileAccess access = FileAccess.ReadWrite)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (access != FileAccess.Read && access != FileAccess.ReadWrite)
        {
            throw new ArgumentOutOfRangeException(nameof(access));
        }

        var package = Package.Open(stream, FileMode.OpenOrCreate, access);
        return new FusionGraphPackage(package);
    }

    /// <summary>
    /// Opens or creates a Fusion graph package.
    /// </summary>
    /// <param name="path">
    /// The path to the Fusion graph package.
    /// </param>
    /// <param name="access">
    /// The access mode for the Fusion graph package.
    /// </param>
    /// <returns>The opened Fusion graph package.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="path"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="access"/> is not <see cref="FileAccess.Read"/> or
    /// <see cref="FileAccess.ReadWrite"/>.
    /// </exception>
    public static FusionGraphPackage Open(
        string path,
        FileAccess access = FileAccess.ReadWrite)
    {
        ArgumentNullException.ThrowIfNull(path);

        if (access != FileAccess.Read && access != FileAccess.ReadWrite)
        {
            throw new ArgumentOutOfRangeException(nameof(access));
        }

        var mode = access == FileAccess.Read
            ? FileMode.Open
            : FileMode.OpenOrCreate;
        var package = Package.Open(path, mode, access);
        return new FusionGraphPackage(package);
    }

    /// <summary>
    /// Gets the Fusion graph document to configure a Fusion GraphQL Gateway.
    /// </summary>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// The Fusion graph document.
    /// </returns>
    /// <exception cref="FusionGraphPackageException">
    /// The package is not readable or the package does not contain a Fusion graph document.
    /// </exception>
    public Task<DocumentNode> GetFusionGraphAsync(
        CancellationToken cancellationToken = default)
    {
        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(FusionId))
        {
            throw new FusionGraphPackageException(FusionGraphPackage_NoFusionGraphDoc);
        }

        var relationship = _package.GetRelationship(FusionId);
        var part = _package.GetPart(relationship.TargetUri);
        return ReadSchemaPartAsync(part, cancellationToken);
    }

    /// <summary>
    /// Adds a Fusion graph document to the package or
    /// replaces the Fusion graph document in the package.
    /// </summary>
    /// <param name="document">
    /// The Fusion graph document.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// A <see cref="Task"/> representing the asynchronous operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="document"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="FusionGraphPackageException">
    /// The Fusion graph package must be opened in read/write mode to update contents.
    /// </exception>
    public Task SetFusionGraphAsync(
        DocumentNode document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (_package.FileOpenAccess != FileAccess.ReadWrite)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotWrite);
        }

        if (_package.RelationshipExists(FusionId))
        {
            var relationship = _package.GetRelationship(FusionId);
            _package.DeletePart(relationship.TargetUri);
            _package.DeleteRelationship(relationship.Id);
        }

        return WriteSchemaPartAsync(
            FusionFileName,
            FusionKind,
            FusionId,
            document,
            cancellationToken);
    }

    public Task<JsonDocument> GetFusionGraphSettingsAsync(
        CancellationToken cancellationToken = default)
    {
        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(FusionSettingsId))
        {
            return Task.FromResult(
                JsonDocument.Parse(
                    """
                    {
                      "fusionTypePrefix" : null,
                      "fusionTypeSelf": false
                    }
                    """));
        }

        var relationship = _package.GetRelationship(FusionSettingsId);
        var part = _package.GetPart(relationship.TargetUri);
        return ReadJsonPartAsync(part, cancellationToken);
    }

    internal async Task<ReadOnlyMemory<byte>?> TryGetFusionGraphSettingsRawAsync(
        CancellationToken cancellationToken = default)
    {
        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(FusionSettingsId))
        {
            return null;
        }

        var relationship = _package.GetRelationship(FusionSettingsId);
        var part = _package.GetPart(relationship.TargetUri);
        return await ReadPartRawBytesAsync(part, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<ReadOnlyMemory<byte>?> TryGetSubgraphConfigurationRawAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(name))
        {
            return null;
        }

        var relationship = _package.GetRelationship(name);
        var rootPart = _package.GetPart(relationship.TargetUri);
        return await ReadPartRawBytesAsync(rootPart, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ReadOnlyMemory<byte>> ReadPartRawBytesAsync(
        PackagePart part,
        CancellationToken ct)
    {
        var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var buffer = new ArrayBufferWriter<byte>();
        int read;

        do
        {
            read = await stream.ReadAsync(buffer.GetMemory(256), ct).ConfigureAwait(false);
            buffer.Advance(read);
        } while (read > 0);

        return buffer.WrittenMemory;
    }

    public Task SetFusionGraphSettingsAsync(
        JsonDocument document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (_package.FileOpenAccess != FileAccess.ReadWrite)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotWrite);
        }

        if (_package.RelationshipExists(FusionSettingsId))
        {
            var relationship = _package.GetRelationship(FusionSettingsId);
            _package.DeletePart(relationship.TargetUri);
            _package.DeleteRelationship(relationship.Id);
        }

        return WriteJsonPartAsync(
            FusionSettingsFileName,
            FusionSettingsKind,
            FusionSettingsId,
            document,
            cancellationToken);
    }

    /// <summary>
    /// Gets the schema document that represents the public schema
    /// the Fusion GraphQL Gateway will expose.
    /// </summary>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// The schema document.
    /// </returns>
    /// <exception cref="FusionGraphPackageException">
    /// The package is not readable or the package does not contain a schema document.
    /// </exception>
    public Task<DocumentNode> GetSchemaAsync(
        CancellationToken cancellationToken = default)
    {
        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(
                FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(SchemaId))
        {
            throw new FusionGraphPackageException(
                "This package does not contain a schema document.");
        }

        var relationship = _package.GetRelationship(SchemaId);
        var part = _package.GetPart(relationship.TargetUri);
        return ReadSchemaPartAsync(part, cancellationToken);
    }

    /// <summary>
    /// Adds a schema document to the package or replaces the schema document in the package.
    /// </summary>
    /// <param name="document">
    /// The schema document.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// A <see cref="Task"/> representing the asynchronous operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="document"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="FusionGraphPackageException">
    /// The Fusion graph package must be opened in read/write mode to update contents.
    /// </exception>
    public Task SetSchemaAsync(
        DocumentNode document,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);

        if (_package.FileOpenAccess != FileAccess.ReadWrite)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotWrite);
        }

        if (_package.RelationshipExists(SchemaId))
        {
            var relationship = _package.GetRelationship(SchemaId);
            _package.DeletePart(relationship.TargetUri);
            _package.DeleteRelationship(relationship.Id);
        }

        return WriteSchemaPartAsync(
            SchemaFileName,
            SchemaKind,
            SchemaId,
            document,
            cancellationToken);
    }

    /// <summary>
    /// Gets the subgraph configurations that Fusion GraphQL document is composed of.
    /// </summary>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// The subgraph configurations.
    /// </returns>
    /// <exception cref="FusionGraphPackageException">
    /// The package is not readable or the package does not contain any subgraph configurations.
    /// </exception>
    public async Task<IReadOnlyList<SubgraphConfiguration>> GetSubgraphConfigurationsAsync(
        CancellationToken cancellationToken = default)
    {
        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        var configurations = new List<SubgraphConfiguration>();

        foreach (var relationship in _package.GetRelationshipsByType(SubgraphConfigKind))
        {
            var part = _package.GetPart(relationship.TargetUri);
            var configuration = await ReadSubgraphConfigurationAsync(part, cancellationToken)
                .ConfigureAwait(false);
            configurations.Add(configuration);
        }

        return configurations;
    }

    /// <summary>
    /// Trues to get a subgraph configuration by name.
    /// </summary>
    /// <param name="name">
    /// The name of the subgraph configuration.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// The subgraph configuration or <c>null</c> if the subgraph configuration does not exist.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="name"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="FusionGraphPackageException">
    /// The package is not readable.
    /// </exception>
    public Task<SubgraphConfiguration?> TryGetSubgraphConfigurationAsync(
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(name);

        if ((_package.FileOpenAccess & FileAccess.Read) != FileAccess.Read)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotRead);
        }

        if (!_package.RelationshipExists(name))
        {
            return Task.FromResult<SubgraphConfiguration?>(null);
        }

        var relationship = _package.GetRelationship(name);
        var part = _package.GetPart(relationship.TargetUri);
        return ReadSubgraphConfigurationAsync(part, cancellationToken)!;
    }

    /// <summary>
    /// Adds a subgraph configuration to the package or
    /// replaces the subgraph configuration in the package.
    /// </summary>
    /// <param name="configuration">
    /// The subgraph configuration.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// A <see cref="Task"/> representing the asynchronous operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="configuration"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="FusionGraphPackageException">
    /// The Fusion graph package must be opened in read/write mode to update contents.
    /// </exception>
    public async Task SetSubgraphConfigurationAsync(
        SubgraphConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (_package.FileOpenAccess != FileAccess.ReadWrite)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotWrite);
        }

        await RemoveSubgraphConfigurationAsync(configuration.Name, cancellationToken)
            .ConfigureAwait(false);

        await WriteSubgraphConfigurationAsync(configuration, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Removes a subgraph configuration from the package.
    /// </summary>
    /// <param name="subgraphName">
    /// The name of the subgraph configuration to remove.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <returns>
    /// A <see cref="Task"/> representing the asynchronous operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="subgraphName"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="FusionGraphPackageException">
    /// The Fusion graph package must be opened in read/write mode to update contents.
    /// </exception>
    public Task RemoveSubgraphConfigurationAsync(
        string subgraphName,
#pragma warning disable RCS1163 // Unused parameter
        CancellationToken cancellationToken = default)
#pragma warning restore RCS1163 // Unused parameter
    {
        ArgumentNullException.ThrowIfNull(subgraphName);

        if (_package.FileOpenAccess != FileAccess.ReadWrite)
        {
            throw new FusionGraphPackageException(FusionGraphPackage_CannotWrite);
        }

        if (_package.RelationshipExists(subgraphName))
        {
            var rootRel = _package.GetRelationship(subgraphName);
            var rootPart = _package.GetPart(rootRel.TargetUri);

            foreach (var relationship in rootPart.GetRelationships())
            {
                _package.DeletePart(relationship.TargetUri);
            }

            _package.DeleteRelationship(subgraphName);
            _package.DeletePart(rootPart.Uri);
        }

        _package.Flush();

        return Task.CompletedTask;
    }

    private static async Task<DocumentNode> ReadSchemaPartAsync(
        PackagePart schemaPart,
        CancellationToken ct)
    {
        var stream = schemaPart.GetStream(FileMode.Open, FileAccess.Read);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var buffer = new ArrayBufferWriter<byte>();
        int read;

        do
        {
            read = await stream.ReadAsync(buffer.GetMemory(256), ct).ConfigureAwait(false);
            buffer.Advance(read);
        } while (read > 0);

        return Parse(buffer.WrittenSpan);
    }

    private async Task WriteSchemaPartAsync(
        string fileName,
        string relKind,
        string relId,
        DocumentNode document,
        CancellationToken ct)
    {
        var uri = PackUriHelper.CreatePartUri(new Uri(fileName, UriKind.Relative));
        var part = _package.CreatePart(uri, SchemaMediaType);

        var stream = part.GetStream(FileMode.Create);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var sourceText = Encoding.UTF8.GetBytes(document.ToString(s_syntaxSerializerOptions));
        await stream.WriteAsync(sourceText, ct).ConfigureAwait(false);

        _package.CreateRelationship(part.Uri, TargetMode.Internal, relKind, relId);
        _package.Flush();
    }

    private static async Task<JsonDocument> ReadJsonPartAsync(
        PackagePart schemaPart,
        CancellationToken ct)
    {
        var options = new JsonDocumentOptions { MaxDepth = 16, CommentHandling = JsonCommentHandling.Skip };
        var stream = schemaPart.GetStream(FileMode.Open, FileAccess.Read);
        await using var streamDisposal = stream.ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, options, ct).ConfigureAwait(false);
    }

    private async Task WriteJsonPartAsync(
        string fileName,
        string relKind,
        string relId,
        JsonDocument document,
        CancellationToken ct)
    {
        var uri = PackUriHelper.CreatePartUri(new Uri(fileName, UriKind.Relative));
        var part = _package.CreatePart(uri, JsonMediaType);

        var options = new JsonWriterOptions { Indented = true, MaxDepth = 16 };
        var stream = part.GetStream(FileMode.Create);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var writer = new Utf8JsonWriter(stream, options);
        await using var writerDisposal = writer.ConfigureAwait(false);
        document.WriteTo(writer);
        await writer.FlushAsync(ct).ConfigureAwait(false);

        _package.CreateRelationship(part.Uri, TargetMode.Internal, relKind, relId);
        _package.Flush();
    }

    private async Task<SubgraphConfiguration> ReadSubgraphConfigurationAsync(
        PackagePart rootPart,
        CancellationToken ct)
    {
        var config = await ReadSubgraphConfigurationJsonPartAsync(rootPart, ct)
            .ConfigureAwait(false);
        var schema = await ReadSubgraphSchemaPartAsync(rootPart, ct).ConfigureAwait(false);
        var extensions = await ReadSubgraphExtensionPartsAsync(rootPart, ct).ConfigureAwait(false);

        return new SubgraphConfiguration(
            config.Name,
            schema.ToString(true),
            extensions.Select(t => t.ToString(s_syntaxSerializerOptions)).ToArray(),
            config.Clients,
            config.Extensions);
    }

    private async Task<SubgraphConfigJson> ReadSubgraphConfigurationJsonPartAsync(
        PackagePart rootPart,
        CancellationToken ct)
    {
        var stream = rootPart.GetStream(FileMode.Open, FileAccess.Read);
        await using var streamDisposal = stream.ConfigureAwait(false);
        return await SubgraphConfigJsonSerializer.ParseAsync(stream, ct).ConfigureAwait(false);
    }

    private async Task<DocumentNode> ReadSubgraphSchemaPartAsync(
        PackagePart rootPart,
        CancellationToken ct)
    {
        var relationship = rootPart.GetRelationship(SchemaId);
        var part = _package.GetPart(relationship.TargetUri);
        return await ReadSchemaPartAsync(part, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<DocumentNode>> ReadSubgraphExtensionPartsAsync(
        PackagePart rootPart,
        CancellationToken ct)
    {
        var extensions = new List<DocumentNode>();

        foreach (var relationship in rootPart.GetRelationshipsByType(ExtensionKind))
        {
            var part = _package.GetPart(relationship.TargetUri);
            var extension = await ReadSchemaPartAsync(part, ct).ConfigureAwait(false);
            extensions.Add(extension);
        }

        return extensions;
    }

    private async Task WriteSubgraphConfigurationAsync(
        SubgraphConfiguration configuration,
        CancellationToken ct)
    {
        var schema = Parse(configuration.Schema);
        var extensions = configuration.Extensions.Select(Parse).ToList();

        var root = await WriteSubgraphConfigurationJsonPartAsync(configuration, ct)
            .ConfigureAwait(false);
        await WriteSubgraphSchemaPartAsync(configuration.Name, root, schema, ct)
            .ConfigureAwait(false);
        await WriteSubgraphExtensionPartsAsync(configuration.Name, root, extensions, ct)
            .ConfigureAwait(false);
        _package.Flush();
    }

    private async Task<PackagePart> WriteSubgraphConfigurationJsonPartAsync(
        SubgraphConfiguration configuration,
        CancellationToken ct)
    {
        var config = new SubgraphConfigJson(
            configuration.Name,
            configuration.Clients,
            configuration.ConfigurationExtensions);

        var path = $"{configuration.Name}/{SubgraphConfigFileName}";
        var uri = PackUriHelper.CreatePartUri(new Uri(path, UriKind.Relative));
        var part = _package.CreatePart(uri, MediaTypeNames.Application.Json);

        var stream = part.GetStream(FileMode.Create);
        await using var streamDisposal = stream.ConfigureAwait(false);
        await SubgraphConfigJsonSerializer.FormatAsync(config, stream, ct).ConfigureAwait(false);

        _package.CreateRelationship(part.Uri, TargetMode.Internal, SubgraphConfigKind, config.Name);

        return part;
    }

    private async Task WriteSubgraphSchemaPartAsync(
        string subgraphName,
        PackagePart root,
        DocumentNode document,
        CancellationToken ct)
    {
        var path = $"{subgraphName}/{SchemaFileName}";
        var uri = PackUriHelper.CreatePartUri(new Uri(path, UriKind.Relative));
        var part = _package.CreatePart(uri, SchemaMediaType);

        var stream = part.GetStream(FileMode.Create);
        await using var streamDisposal = stream.ConfigureAwait(false);
        var sourceText = Encoding.UTF8.GetBytes(document.ToString(s_syntaxSerializerOptions));
        await stream.WriteAsync(sourceText, ct).ConfigureAwait(false);

        root.CreateRelationship(part.Uri, TargetMode.Internal, SchemaKind, SchemaId);
    }

    private async Task WriteSubgraphExtensionPartsAsync(
        string subgraphName,
        PackagePart root,
        IReadOnlyList<DocumentNode> extensions,
        CancellationToken ct)
    {
        for (var i = 0; i < extensions.Count; i++)
        {
            var extension = extensions[i];
            var path = $"{subgraphName}/schema.extension.{i}.graphql";
            var uri = PackUriHelper.CreatePartUri(new Uri(path, UriKind.Relative));
            var part = _package.CreatePart(uri, SchemaMediaType);

            var stream = part.GetStream(FileMode.Create);
            await using var streamDisposal = stream.ConfigureAwait(false);
            var sourceText = Encoding.UTF8.GetBytes(extension.ToString(s_syntaxSerializerOptions));
            await stream.WriteAsync(sourceText, ct).ConfigureAwait(false);

            root.CreateRelationship(part.Uri, TargetMode.Internal, ExtensionKind);
        }
    }

    /// <summary>
    /// Disposes the package.
    /// </summary>
    public void Dispose() => _package.Close();

    /// <summary>
    /// Disposes the package.
    /// </summary>
    /// <returns>
    /// A <see cref="ValueTask"/> representing the asynchronous operation.
    /// </returns>
    public ValueTask DisposeAsync()
    {
        _package.Close();
        return default;
    }
}
