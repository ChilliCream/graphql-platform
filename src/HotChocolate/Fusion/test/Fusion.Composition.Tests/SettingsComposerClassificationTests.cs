using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion;

public sealed class SettingsComposerClassificationTests
{
    [Fact]
    public void Compose_Should_UseExplicitName_When_OnlySharedPropertiesArePresent()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "products",
              "extensions": { "vendor": { "owner": "{{OWNER}}" } },
              "environments": { "Development": { "OWNER": "platform" } }
            }
            """);
        var buffer = new ArrayBufferWriter<byte>();
        var log = new CompositionLog();

        // act
        new SettingsComposer().Compose(
            buffer,
            [settings.RootElement],
            "Development",
            new Dictionary<string, Uri>(),
            false,
            log);

        // assert
        Encoding.UTF8.GetString(buffer.WrittenSpan).MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "products": {
                  "extensions": {
                    "vendor": {
                      "owner": "platform"
                    }
                  }
                }
              }
            }
            """);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_UseEntryName_When_NamedSettingsContainAnEntry()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "products",
              "extensions": { "vendor": { "owner": "{{OWNER}}" } },
              "environments": { "Development": { "OWNER": "platform" } },
              "crm": {}
            }
            """);
        var buffer = new ArrayBufferWriter<byte>();
        var log = new CompositionLog();

        // act
        new SettingsComposer().Compose(
            buffer,
            [settings.RootElement],
            "Development",
            new Dictionary<string, Uri>(),
            false,
            log);

        // assert
        Encoding.UTF8.GetString(buffer.WrittenSpan).MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "extensions": {
                    "vendor": {
                      "owner": "platform"
                    }
                  }
                }
              }
            }
            """);
        Assert.True(log.IsEmpty);
    }
}
