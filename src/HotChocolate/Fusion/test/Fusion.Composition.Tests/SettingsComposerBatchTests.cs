using System.Buffers;
using System.Text;
using System.Text.Json;
using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion;

public sealed class SettingsComposerBatchTests
{
    [Fact]
    public void Compose_BatchSettings_Should_WriteOneEntryPerSource()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "extensions": {
                "chillicream": {
                  "owner": "{{OWNER}}"
                }
              },
              "environments": {
                "Development": {
                  "OWNER": "platform",
                  "CRM_URL": "https://crm.dev.example.com/api",
                  "BILLING_URL": "https://billing.dev.example.com/api"
                }
              },
              "crm": {
                "transports": {
                  "http": {
                    "url": "{{CRM_URL}}",
                    "timeout": 5000,
                    "maxConcurrentRequests": 10,
                    "maxRequestsPerOperation": 3,
                    "clientName": "crm-client"
                  }
                }
              },
              "billing": {
                "transports": {
                  "http": {
                    "url": "{{BILLING_URL}}",
                    "timeout": 30000,
                    "maxConcurrentRequests": 50,
                    "maxRequestsPerOperation": 8,
                    "clientName": "billing-client"
                  }
                }
              }
            }
            """);

        // act
        var result = Compose([settings], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "transports": {
                    "http": {
                      "url": "https://crm.dev.example.com/api",
                      "timeout": 5000,
                      "maxConcurrentRequests": 10,
                      "maxRequestsPerOperation": 3,
                      "clientName": "crm-client"
                    }
                  },
                  "extensions": {
                    "chillicream": {
                      "owner": "platform"
                    }
                  }
                },
                "billing": {
                  "transports": {
                    "http": {
                      "url": "https://billing.dev.example.com/api",
                      "timeout": 30000,
                      "maxConcurrentRequests": 50,
                      "maxRequestsPerOperation": 8,
                      "clientName": "billing-client"
                    }
                  },
                  "extensions": {
                    "chillicream": {
                      "owner": "platform"
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Compose_BatchSettings_Should_PassConfigThroughUnchanged_When_EntryDefinesConfig()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "environments": {
                "Development": {
                  "REGION": "eu"
                }
              },
              "crm": {
                "config": {
                  "region": "{{REGION}}",
                  "retries": 3
                }
              }
            }
            """);

        // act
        var result = Compose([settings], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "config": {
                    "region": "eu",
                    "retries": 3
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Compose_BatchSettings_Should_PreferEntryExtensions_When_SharedExtensionsOverlap()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "extensions": {
                "chillicream": {
                  "owner": "platform",
                  "tier": "shared"
                },
                "vendor": {
                  "mode": "shared"
                }
              },
              "crm": {
                "extensions": {
                  "chillicream": {
                    "tier": "crm"
                  },
                  "own": true
                }
              },
              "billing": {}
            }
            """);

        // act
        var result = Compose([settings], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "extensions": {
                    "chillicream": {
                      "owner": "platform",
                      "tier": "crm"
                    },
                    "vendor": {
                      "mode": "shared"
                    },
                    "own": true
                  }
                },
                "billing": {
                  "extensions": {
                    "chillicream": {
                      "owner": "platform",
                      "tier": "shared"
                    },
                    "vendor": {
                      "mode": "shared"
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Compose_BatchSettings_Should_WriteNoUrlAndNoWarning_When_EntryHasNoUrl()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "crm": {
                "transports": {
                  "http": {
                    "timeout": 5000
                  }
                }
              },
              "billing": {
                "transports": {
                  "http": {
                    "url": "https://billing.example.com/api",
                    "devUrl": "http://localhost:5002/api"
                  }
                }
              }
            }
            """);
        var log = new CompositionLog();

        // act
        var result = Compose([settings], log, preferDevUrls: true);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "transports": {
                    "http": {
                      "timeout": 5000
                    }
                  }
                },
                "billing": {
                  "transports": {
                    "http": {
                      "url": "http://localhost:5002/api"
                    }
                  }
                }
              }
            }
            """);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_BatchSettings_Should_AcceptTopLevelSchemaName()
    {
        // arrange
        var settings = Parse("""{ "name": "subgraph", "crm": {}, "billing": {} }""");

        // act
        var result = Compose([settings], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {},
                "billing": {}
              }
            }
            """);
    }

    [Fact]
    public void Compose_BatchSettings_Should_Fail_When_TopLevelNameIsMissing()
    {
        // arrange
        var settings = Parse("""{ "crm": {} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("Source schema missing required 'name' property", exception.Message);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("5")]
    [InlineData("\"\"")]
    [InlineData("\"  \"")]
    public void Compose_BatchSettings_Should_Fail_When_TopLevelNameIsInvalid(string name)
    {
        // arrange
        var settings = Parse($$"""{ "name": {{name}}, "crm": {} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("Source schema 'name' property cannot be empty", exception.Message);
    }

    [Fact]
    public void Compose_BatchSettings_Should_Fail_When_TopLevelTransportsCombinesWithEntries()
    {
        // arrange
        var settings = Parse("""{ "name": "subgraph", "transports": {}, "crm": {} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("'transports' cannot be used as an entry name in a batch settings file.", exception.Message);
    }

    [Theory]
    [InlineData("transports", "{}")]
    [InlineData("config", "{}")]
    public void Compose_BatchSettings_Should_Throw_When_EntryNameIsReserved(string name, string value)
    {
        // arrange
        var settings = Parse($$"""{ "name": "subgraph", "crm": {}, "{{name}}": {{value}} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal(
            $"'{name}' cannot be used as an entry name in a batch settings file.",
            exception.Message);
    }

    [Fact]
    public void Compose_BatchSettings_Should_Throw_When_EntryIsDefinedInTwoDocuments()
    {
        // arrange
        var first = Parse("""{ "name": "subgraph", "crm": {}, "billing": {} }""");
        var second = Parse("""{ "name": "subgraph", "crm": {} }""");

        // act
        void Act() => Compose([first, second], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("The settings entry 'crm' is defined more than once.", exception.Message);
    }

    [Fact]
    public void Compose_BatchSettings_Should_Throw_When_EntryNameMatchesSingleConfigName()
    {
        // arrange
        var single = Parse("""{ "name": "crm" }""");
        var batch = Parse("""{ "name": "subgraph", "crm": {} }""");

        // act
        void Act() => Compose([single, batch], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("The settings entry 'crm' is defined more than once.", exception.Message);
    }

    [Fact]
    public void Compose_BatchSettings_Should_Throw_When_EntryIsNotAnObject()
    {
        // arrange
        var settings = Parse("""{ "name": "subgraph", "crm": "https://crm.example.com" }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("The settings entry 'crm' must be an object.", exception.Message);
    }

    [Fact]
    public void Compose_Should_ComposeSingleAndBatchDocumentsTogether_When_BothFormsAreGiven()
    {
        // arrange
        var single = Parse(
            """
            {
              "name": "products",
              "transports": {
                "http": {
                  "url": "https://products.example.com/graphql"
                }
              }
            }
            """);
        var batch = Parse(
            """
            {
              "name": "subgraph",
              "crm": {
                "transports": {
                  "http": {
                    "url": "https://crm.example.com/api"
                  }
                }
              }
            }
            """);

        // act
        var result = Compose([single, batch], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "products": {
                  "transports": {
                    "http": {
                      "url": "https://products.example.com/graphql"
                    }
                  }
                },
                "crm": {
                  "transports": {
                    "http": {
                      "url": "https://crm.example.com/api"
                    }
                  }
                }
              }
            }
            """);
    }

    [Fact]
    public void Compose_Should_ThrowMissingName_When_OnlySharedPropertiesArePresent()
    {
        // arrange
        var settings = Parse("""{ "extensions": {}, "environments": {} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("Source schema missing required 'name' property", exception.Message);
    }

    [Fact]
    public void TryResolveVariables_Should_UseSharedEnvironments_When_SettingsAreBatch()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "environments": {
                "Development": {
                  "CRM_URL": "https://crm.dev.example.com"
                }
              },
              "crm": {}
            }
            """);

        // act
        var resolved = SettingsComposer.TryResolveVariables(
            "{{CRM_URL}}/api",
            settings,
            "Development",
            out var value);

        // assert
        Assert.True(resolved);
        Assert.Equal("https://crm.dev.example.com/api", value);
    }

    [Fact]
    public void TryRead_Should_Succeed_When_SettingsAreBatch()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "subgraph",
              "extensions": {
                "vendor": {
                  "mode": "test"
                }
              },
              "crm": {
                "transports": {
                  "http": {
                    "url": "https://crm.example.com/api"
                  }
                }
              }
            }
            """);
        var log = new CompositionLog();

        // act
        var success = SourceSchemaSettingsReader.TryRead("crm", settings, log, out var result);

        // assert
        Assert.True(success);
        Assert.Equal("subgraph", result.Settings.Name);
        Assert.False(result.Options.IsApolloFederationV1);
        Assert.Null(result.RuntimeSettings);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void TryRead_Should_ReturnVersionAndName_When_BatchVersionIsSet()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "subgraph",
              "version": "1.0.0",
              "parser": { "enableSchemaValidation": false },
              "preprocessor": { "inferShareable": true },
              "satisfiability": {
                "ignoredNonAccessibleFields": { "Query.items": ["Query.items.id"] }
              },
              "crm": {
                "transports": { "http": { "url": "https://crm.example.com/api" } }
              }
            }
            """);
        var log = new CompositionLog();

        // act
        var success = SourceSchemaSettingsReader.TryRead("crm", settings, log, out var result);

        // assert
        Assert.True(success);
        Assert.Equal("subgraph", result.Settings.Name);
        Assert.Equal(new Version(1, 0, 0), result.Options.Version);
    }

    [Fact]
    public void TryRead_Should_ReturnParserAndPreprocessorOptions_When_ConfiguredInBatch()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "subgraph",
              "version": "1.0.0",
              "parser": { "enableSchemaValidation": false },
              "preprocessor": { "inferShareable": true },
              "satisfiability": {
                "ignoredNonAccessibleFields": { "Query.items": ["Query.items.id"] }
              },
              "crm": {
                "transports": { "http": { "url": "https://crm.example.com/api" } }
              }
            }
            """);
        var log = new CompositionLog();

        // act
        var success = SourceSchemaSettingsReader.TryRead("crm", settings, log, out var result);

        // assert
        Assert.True(success);
        Assert.False(result.Options.Parser.EnableSchemaValidation);
        Assert.True(result.Options.Preprocessor.InferShareable);
    }

    [Fact]
    public void TryRead_Should_ReturnSatisfiabilityOptions_When_ConfiguredInBatch()
    {
        // arrange
        using var settings = JsonDocument.Parse(
            """
            {
              "name": "subgraph",
              "version": "1.0.0",
              "parser": { "enableSchemaValidation": false },
              "preprocessor": { "inferShareable": true },
              "satisfiability": {
                "ignoredNonAccessibleFields": { "Query.items": ["Query.items.id"] }
              },
              "crm": {
                "transports": { "http": { "url": "https://crm.example.com/api" } }
              }
            }
            """);
        var log = new CompositionLog();

        // act
        var success = SourceSchemaSettingsReader.TryRead("crm", settings, log, out var result);

        // assert
        Assert.True(success);
        Assert.Equal(
            ["Query.items.id"],
            Assert.Contains("Query.items", result.Settings.Satisfiability!.IgnoredNonAccessibleFields!));
    }

    [Fact]
    public void Compose_Should_OmitSchemaOptions_When_BatchOptionsAreConfigured()
    {
        // arrange
        var settings = Parse(
            """
            {
              "name": "subgraph",
              "version": "1.0.0",
              "parser": { "enableSchemaValidation": false },
              "preprocessor": { "inferShareable": true },
              "satisfiability": {
                "ignoredNonAccessibleFields": { "Query.items": ["Query.items.id"] }
              },
              "crm": {
                "transports": { "http": { "url": "https://crm.example.com/api" } }
              }
            }
            """);

        // act
        var result = Compose([settings], new CompositionLog());

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {
                  "transports": {
                    "http": {
                      "url": "https://crm.example.com/api"
                    }
                  }
                }
              }
            }
            """);
    }

    [Theory]
    [InlineData("version", "\"1.0.0\"")]
    [InlineData("parser", "{}")]
    [InlineData("preprocessor", "{}")]
    [InlineData("satisfiability", "{}")]
    public void Compose_Should_Throw_When_BatchEntryDefinesSchemaLevelOption(
        string name,
        string value)
    {
        // arrange
        var settings = Parse($$"""{ "name": "subgraph", "crm": { "{{name}}": {{value}} } }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal(
            $"'{name}' is a schema-level option and cannot be set in the settings entry 'crm'.",
            exception.Message);
    }

    [Theory]
    [InlineData("parser", "transports")]
    [InlineData("parser", "config")]
    [InlineData("parser", "extensions")]
    [InlineData("preprocessor", "transports")]
    [InlineData("preprocessor", "config")]
    [InlineData("preprocessor", "extensions")]
    [InlineData("satisfiability", "transports")]
    [InlineData("satisfiability", "config")]
    [InlineData("satisfiability", "extensions")]
    public void Compose_Should_Throw_When_BatchSchemaOptionContainsEntryFields(string name, string field)
    {
        // arrange
        var settings = Parse($$"""{ "name": "subgraph", "crm": {}, "{{name}}": { "{{field}}": {} } }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal($"'{name}' cannot be used as an entry name in a batch settings file.", exception.Message);
    }

    [Theory]
    [InlineData("version", "{\"name\":\"x\"}")]
    [InlineData("version", "{}")]
    [InlineData("parser", "{\"name\":\"x\"}")]
    [InlineData("preprocessor", "{\"name\":\"x\"}")]
    [InlineData("satisfiability", "{\"name\":\"x\"}")]
    public void Compose_Should_Throw_When_BatchSchemaOptionContainsUnknownFields(string name, string value)
    {
        // arrange
        var settings = Parse($$"""{ "name": "subgraph", "crm": {}, "{{name}}": {{value}} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal($"'{name}' cannot be used as an entry name in a batch settings file.", exception.Message);
    }

    [Theory]
    [InlineData("parser")]
    [InlineData("preprocessor")]
    [InlineData("satisfiability")]
    public void TryRead_Should_UseDefaults_When_BatchOptionIsEmpty(string name)
    {
        // arrange
        using var settings = JsonDocument.Parse($$"""{ "name": "crm", "crm": {}, "{{name}}": {} }""");
        using var defaults = JsonDocument.Parse("""{ "name": "crm", "crm": {} }""");
        var log = new CompositionLog();

        // act
        var success = SourceSchemaSettingsReader.TryRead("crm", settings, log, out var result);
        SourceSchemaSettingsReader.TryRead("crm", defaults, log, out var defaultResult);
        var satisfiability = new Options.SatisfiabilityOptions();
        var defaultSatisfiability = new Options.SatisfiabilityOptions();
        result.Settings.Satisfiability?.MergeInto(satisfiability);
        defaultResult.Settings.Satisfiability?.MergeInto(defaultSatisfiability);
        var composed = Compose([settings.RootElement], log);

        // assert
        Assert.True(success);
        Assert.Equal("crm", result.Settings.Name);
        Assert.Equivalent(defaultResult.Options, result.Options, strict: true);
        Assert.Equivalent(defaultSatisfiability, satisfiability, strict: true);
        composed.MatchInlineSnapshot(
            """
            {
              "sourceSchemas": {
                "crm": {}
              }
            }
            """);
        Assert.True(log.IsEmpty);
    }

    [Fact]
    public void Compose_Should_ReportMissingName_When_DocumentHasOnlyReservedProperties()
    {
        // arrange
        var settings = Parse("""{ "version": "1.0.0", "parser": {} }""");

        // act
        void Act() => Compose([settings], new CompositionLog());

        // assert
        var exception = Assert.Throws<InvalidOperationException>(Act);
        Assert.Equal("Source schema missing required 'name' property", exception.Message);
    }

    private static string Compose(
        JsonElement[] sourceSchemaSettings,
        CompositionLog compositionLog,
        bool preferDevUrls = false)
    {
        var buffer = new ArrayBufferWriter<byte>();

        new SettingsComposer().Compose(
            buffer,
            sourceSchemaSettings,
            "Development",
            new Dictionary<string, Uri>(),
            preferDevUrls,
            compositionLog);

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static JsonElement Parse(string json)
        => JsonDocument.Parse(json).RootElement;
}
