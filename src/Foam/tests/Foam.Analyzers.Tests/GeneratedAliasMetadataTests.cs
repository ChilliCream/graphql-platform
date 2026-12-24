using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class GeneratedAliasMetadataTests
{
    [Fact]
    public void ReadManifestId_Should_ReturnNoMatch_When_TheMetadataProviderThrows()
    {
        // arrange
        var reference = new UnreadableReference(MetadataReferenceProperties.Assembly);

        // act
        var id = GeneratedTypeNames.ReadManifestId(reference);

        // assert
        Assert.Equal(Guid.Empty, id);
    }

    private sealed class UnreadableReference(MetadataReferenceProperties properties) : PortableExecutableReference(properties)
    {
        protected override DocumentationProvider CreateDocumentationProvider() => DocumentationProvider.Default;

        protected override Metadata GetMetadataImpl() => throw new InvalidOperationException("Metadata is unavailable.");

        protected override PortableExecutableReference WithPropertiesImpl(MetadataReferenceProperties properties)
            => new UnreadableReference(properties);
    }
}
