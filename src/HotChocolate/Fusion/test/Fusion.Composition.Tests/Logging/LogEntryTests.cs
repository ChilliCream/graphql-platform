using System.Collections.Immutable;

namespace HotChocolate.Fusion.Logging;

public sealed class LogEntryTests
{
    [Fact]
    public void ToString_Should_WriteNestedObject_When_ExtensionValueIsDictionary()
    {
        // arrange
        var entry = LogEntryBuilder.New()
            .SetMessage("Message.")
            .SetCode("CODE")
            .SetSeverity(LogSeverity.Error)
            .SetExtensions(
                ImmutableDictionary<string, object?>.Empty
                    .Add("outer", "value")
                    .Add(
                        "nested",
                        ImmutableDictionary<string, object?>.Empty
                            .Add("second", "b")
                            .Add("first", "a")))
            .Build();

        // act
        var json = entry.ToString();

        // assert
        json.MatchInlineSnapshot(
            """
            {
              "message": "Message.",
              "code": "CODE",
              "severity": "Error",
              "extensions": {
                "nested": {
                  "first": "a",
                  "second": "b"
                },
                "outer": "value"
              }
            }
            """);
    }

    [Fact]
    public void ToString_Should_WriteResolution_When_ResolutionIsSet()
    {
        // arrange
        var entry = LogEntryBuilder.New()
            .SetMessage("Message.")
            .SetResolution("Resolution.")
            .SetCode("CODE")
            .SetSeverity(LogSeverity.Error)
            .Build();

        // act
        var json = entry.ToString();

        // assert
        json.MatchInlineSnapshot(
            """
            {
              "message": "Message.",
              "resolution": "Resolution.",
              "code": "CODE",
              "severity": "Error",
              "extensions": {}
            }
            """);
    }
}
