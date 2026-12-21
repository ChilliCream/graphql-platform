using System.Text;
using System.Text.Json;
#if !NET9_0_OR_GREATER
using System.Text.Json.Nodes;
#endif
using ChilliCream.Nitro.Adapters.Mcp.Extensions;
using ChilliCream.Nitro.Adapters.Mcp.Serialization;
using HotChocolate.Adapters.Mcp.Storage;
using HotChocolate.Language;
using HotChocolate.Language.Utilities;

namespace ChilliCream.Nitro.Adapters.Mcp.Packaging;

public sealed class McpFeatureCollectionArchiveTests : IDisposable
{
    private readonly List<Stream> _streamsToDispose = [];

    [Fact]
    public void Create_WithNullStream_ThrowsArgumentNullException()
    {
        // act & Assert
        Assert.Throws<ArgumentNullException>(() => McpFeatureCollectionArchive.Create(null!));
    }

    [Fact]
    public void Open_WithNullStream_ThrowsArgumentNullException()
    {
        // act & Assert
        Assert.Throws<ArgumentNullException>(() => McpFeatureCollectionArchive.Open(default(Stream)!));
    }

    [Fact]
    public void Open_WithNullString_ThrowsArgumentNullException()
    {
        // act & Assert
        Assert.Throws<ArgumentNullException>(() => McpFeatureCollectionArchive.Open(default(string)!));
    }

    [Fact]
    public async Task SetArchiveMetadata_WithValidData_StoresCorrectly()
    {
        // arrange
        await using var stream = CreateStream();
        var metadata = new ArchiveMetadata
        {
            FormatVersion = new Version("2.0.0")
        };

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);

        // Can read immediately within the same session
        var retrieved = await archive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(retrieved);
        Assert.Equal(metadata.FormatVersion, retrieved.FormatVersion);
    }

    [Fact]
    public async Task GetArchiveMetadata_WhenNotSet_ReturnsNull()
    {
        // arrange
        await using var stream = CreateStream();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream);
        var result = await archive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
        Assert.Null(result);
    }

    [Fact]
    public async Task SetArchiveMetadata_WithNullMetadata_ThrowsArgumentNullException()
    {
        // arrange
        await using var stream = CreateStream();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream);
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => archive.SetArchiveMetadataAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CommitAndReopen_PersistsPromptsAndTools()
    {
        // arrange
        await using var stream = CreateStream();
        var metadata = CreateTestMetadata();
        using var promptSettings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var operation = "query GetUsers { users { id name } }"u8.ToArray();
        using var toolSettings = JsonDocument.Parse("""{ "title": "TestTool" }""");
        var viewHtml = "<!-- View HTML -->"u8.ToArray();

        // act - Create and commit
        using (var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
            await archive.AddPromptAsync("GetUsersPrompt", promptSettings, TestContext.Current.CancellationToken);
            await archive.AddToolAsync(
                "GetUsers",
                operation,
                toolSettings,
                viewHtml,
                TestContext.Current.CancellationToken);
            await archive.CommitAsync(TestContext.Current.CancellationToken);
        }

        // assert - Reopen and verify persistence
        stream.Position = 0;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            var retrievedMetadata = await readArchive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(retrievedMetadata);
            Assert.Equal(metadata.FormatVersion, retrievedMetadata.FormatVersion);

            var prompt = await readArchive.TryGetPromptAsync("GetUsersPrompt", TestContext.Current.CancellationToken);
            Assert.NotNull(prompt);
#if NET9_0_OR_GREATER
            Assert.True(JsonElement.DeepEquals(promptSettings.RootElement, prompt.Settings.RootElement));
#else
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(promptSettings.RootElement.GetRawText()),
                    JsonNode.Parse(prompt.Settings.RootElement.GetRawText())));
#endif
            prompt.Dispose();

            using var tool = await readArchive.TryGetToolAsync("GetUsers", TestContext.Current.CancellationToken);
            Assert.NotNull(tool);
            Assert.Equal(operation, tool.Document.ToArray());
            Assert.NotNull(tool.Settings);
#if NET9_0_OR_GREATER
            Assert.True(JsonElement.DeepEquals(toolSettings.RootElement, tool.Settings.RootElement));
#else
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(toolSettings.RootElement.GetRawText()),
                    JsonNode.Parse(tool.Settings.RootElement.GetRawText())));
#endif
            Assert.Equal(viewHtml, tool.ViewHtml?.ToArray());
        }
    }

    [Fact]
    public async Task UpdateMode_CanAddNewPromptsToExistingArchive()
    {
        // arrange
        await using var stream = CreateStream();
        var metadata = CreateTestMetadata();
        using var settings1 = JsonDocument.Parse("""{ "messages": [] }""");
        using var settings2 = JsonDocument.Parse("""{ "messages": [] }""");
        const string name1 = "Prompt1";
        const string name2 = "Prompt2";

        // act - Create initial archive
        using (var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
            await archive.AddPromptAsync(name1, settings1, TestContext.Current.CancellationToken);
            await archive.CommitAsync(TestContext.Current.CancellationToken);
        }

        // act - Update existing archive
        stream.Position = 0;
        using (var updateArchive = McpFeatureCollectionArchive.Open(stream, McpFeatureCollectionArchiveMode.Update, leaveOpen: true))
        {
            await updateArchive.AddPromptAsync(name2, settings2, TestContext.Current.CancellationToken);
            await updateArchive.CommitAsync(TestContext.Current.CancellationToken);
        }

        // assert - Verify both prompts exist
        stream.Position = 0;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            var prompt1 = await readArchive.TryGetPromptAsync(name1, TestContext.Current.CancellationToken);
            Assert.NotNull(prompt1);
#if NET9_0_OR_GREATER
            Assert.True(JsonElement.DeepEquals(settings1.RootElement, prompt1.Settings.RootElement));
#else
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(settings1.RootElement.GetRawText()),
                    JsonNode.Parse(prompt1.Settings.RootElement.GetRawText())));
#endif
            prompt1.Dispose();

            var prompt2 = await readArchive.TryGetPromptAsync(name2, TestContext.Current.CancellationToken);
            Assert.NotNull(prompt2);
#if NET9_0_OR_GREATER
            Assert.True(JsonElement.DeepEquals(settings2.RootElement, prompt2.Settings.RootElement));
#else
            Assert.True(
                JsonNode.DeepEquals(
                    JsonNode.Parse(settings2.RootElement.GetRawText()),
                    JsonNode.Parse(prompt2.Settings.RootElement.GetRawText())));
#endif
            prompt2.Dispose();
        }
    }

    [Fact]
    public async Task TryGetTool_WithNonExistentTool_ReturnsNull()
    {
        // arrange
        await using var stream = CreateStream();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);
        var found = await archive.TryGetToolAsync("non-existent", TestContext.Current.CancellationToken);
        Assert.Null(found);
    }

    [Fact]
    public async Task AddPrompt_WithValidData_StoresCorrectly()
    {
        // arrange
        await using var stream = CreateStream();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken);

        // assert - Can read immediately within the same session
        var prompt = await archive.TryGetPromptAsync("GetUsersPrompt", TestContext.Current.CancellationToken);

        Assert.NotNull(prompt);
        Assert.Equal("Test Prompt", prompt.Settings.RootElement.GetProperty("title").GetString());

        prompt.Dispose();
    }

    [Fact]
    public async Task AddPrompt_WithMultiplePrompts_StoresAll()
    {
        // arrange
        await using var stream = CreateStream();
        using var settings1 = JsonDocument.Parse("""{ "title": "TestPrompt1" }""");
        using var settings2 = JsonDocument.Parse("""{ "title": "TestPrompt2" }""");
        using var settings3 = JsonDocument.Parse("""{ "title": "TestPrompt3" }""");
        var metadata = CreateTestMetadata();
        const string name1 = "GetUsersPrompt1";
        const string name2 = "GetUsersPrompt2";
        const string name3 = "GetUsersPrompt3";

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync(name1, settings1, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync(name2, settings2, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync(name3, settings3, TestContext.Current.CancellationToken);

        // assert
        var prompt1 = await archive.TryGetPromptAsync(name1, TestContext.Current.CancellationToken);
        var prompt2 = await archive.TryGetPromptAsync(name2, TestContext.Current.CancellationToken);
        var prompt3 = await archive.TryGetPromptAsync(name3, TestContext.Current.CancellationToken);

        Assert.NotNull(prompt1);
        Assert.Equal("TestPrompt1", prompt1.Settings.RootElement.GetProperty("title").GetString());

        Assert.NotNull(prompt2);
        Assert.Equal("TestPrompt2", prompt2.Settings.RootElement.GetProperty("title").GetString());

        Assert.NotNull(prompt3);
        Assert.Equal("TestPrompt3", prompt3.Settings.RootElement.GetProperty("title").GetString());

        prompt1.Dispose();
        prompt2.Dispose();
        prompt3.Dispose();
    }

    [Fact]
    public async Task AddPrompt_WithoutMetadata_ThrowsInvalidOperationException()
    {
        // arrange
        await using var stream = CreateStream();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddPrompt_WithNullSettings_ThrowsArgumentNullException()
    {
        // arrange
        await using var stream = CreateStream();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => archive.AddPromptAsync("GetUsersPrompt", null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TryGetPrompt_WhenNotExists_ReturnsNull()
    {
        // arrange
        await using var stream = CreateStream();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);

        var prompt = await archive.TryGetPromptAsync("Nonexistent", TestContext.Current.CancellationToken);

        // assert
        Assert.Null(prompt);
    }

    [Fact]
    public async Task AddPrompt_CommitAndReopen_PersistsPrompts()
    {
        // arrange
        await using var stream = CreateStream();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var metadata = CreateTestMetadata();

        // act - Create and commit
        using (var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
            await archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken);
            await archive.CommitAsync(TestContext.Current.CancellationToken);
        }

        // assert - Reopen and verify persistence
        stream.Position = 0;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            var prompt = await readArchive.TryGetPromptAsync("GetUsersPrompt", TestContext.Current.CancellationToken);

            Assert.NotNull(prompt);
            Assert.Equal("Test Prompt", prompt.Settings.RootElement.GetProperty("title").GetString());

            prompt.Dispose();
        }
    }

    [Fact]
    public async Task AddPrompt_WithComplexSettings_PreservesJsonStructure()
    {
        // arrange
        await using var stream = CreateStream();
        const string settingsJson = """
            {
                "messages": [
                    {
                        "role": "user",
                        "content": {
                            "type": "text",
                            "text": "Find products related to \"{searchQuery}\" in the product catalog."
                        }
                    }
                ]
            }
            """;
        using var settings = JsonDocument.Parse(settingsJson);
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken);

        // assert
        var prompt = await archive.TryGetPromptAsync("GetUsersPrompt", TestContext.Current.CancellationToken);

        Assert.NotNull(prompt);
        var retrievedSettings = prompt.Settings.RootElement;
        var messages = retrievedSettings.GetProperty("messages");
        Assert.Equal(1, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        var content = messages[0].GetProperty("content");
        Assert.Equal("text", content.GetProperty("type").GetString());
        Assert.Equal(
            "Find products related to \"{searchQuery}\" in the product catalog.",
            content.GetProperty("text").GetString());

        prompt.Dispose();
    }

    [Fact]
    public async Task AddTool_WithValidData_StoresCorrectly()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = "query GetUsers { users { id name } }"u8.ToArray();
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("GetUsers", operation, null, null, TestContext.Current.CancellationToken);

        // assert - Can read immediately within the same session
        using var tool = await archive.TryGetToolAsync("GetUsers", TestContext.Current.CancellationToken);

        Assert.NotNull(tool);
        Assert.Equal(operation, tool.Document.ToArray());
    }

    [Fact]
    public async Task AddTool_WithMultipleTools_StoresAll()
    {
        // arrange
        await using var stream = CreateStream();
        var operation1 = "query GetUsers { users { id name } }"u8.ToArray();
        var operation2 = "mutation CreateUser($input: CreateUserInput!) { createUser(input: $input) { id } }"u8.ToArray();
        var operation3 = "mutation DeleteUser($id: ID!) { deleteUser(id: $id) }"u8.ToArray();
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("GetUsers", operation1, null, null, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("CreateUser", operation2, null, null, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("DeleteUser", operation3, null, null, TestContext.Current.CancellationToken);

        // assert
        using var tool1 = await archive.TryGetToolAsync("GetUsers", TestContext.Current.CancellationToken);
        using var tool2 = await archive.TryGetToolAsync("CreateUser", TestContext.Current.CancellationToken);
        using var tool3 = await archive.TryGetToolAsync("DeleteUser", TestContext.Current.CancellationToken);

        Assert.NotNull(tool1);
        Assert.Equal(operation1, tool1.Document.ToArray());

        Assert.NotNull(tool2);
        Assert.Equal(operation2, tool2.Document.ToArray());

        Assert.NotNull(tool3);
        Assert.Equal(operation3, tool3.Document.ToArray());
    }

    [Fact]
    public async Task AddTool_WithoutMetadata_ThrowsInvalidOperationException()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = "query { users { id } }"u8.ToArray();
        using var settings = JsonDocument.Parse("""{ "title": "TestTool" }""");

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => archive.AddToolAsync("GetUsers", operation, settings, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddTool_WithEmptyDocument_ThrowsArgumentOutOfRangeException()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = ReadOnlyMemory<byte>.Empty;
        using var settings = JsonDocument.Parse("""{ "title": "TestTool" }""");

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => archive.AddToolAsync("GetUsers", operation, settings, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TryGetTool_WhenNotExists_ReturnsNull()
    {
        // arrange
        await using var stream = CreateStream();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);

        var tool = await archive.TryGetToolAsync("NonExistent", TestContext.Current.CancellationToken);

        // assert
        Assert.Null(tool);
    }

    [Fact]
    public async Task AddTool_CommitAndReopen_PersistsTools()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = "query GetUserById($id: ID!) { userById(id: $id) { id name email } }"u8.ToArray();
        using var settings = JsonDocument.Parse("""{ "title": "TestTool" }""");
        var metadata = CreateTestMetadata();

        // act - Create and commit
        using (var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
            await archive.AddToolAsync("GetUserById", operation, settings, null, TestContext.Current.CancellationToken);
            await archive.CommitAsync(TestContext.Current.CancellationToken);
        }

        // assert - Reopen and verify persistence
        stream.Position = 0;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            using var tool = await readArchive.TryGetToolAsync("GetUserById", TestContext.Current.CancellationToken);

            Assert.NotNull(tool);
            Assert.Equal(operation, tool.Document.ToArray());
            Assert.Equal("TestTool", tool.Settings?.RootElement.GetProperty("title").GetString());
        }
    }

    [Fact]
    public async Task AddPromptsAndTools_Together_StoresSeparately()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = "query GetUser($id: ID!) { userById(id: $id) { ...UserFields } }"u8.ToArray();
        using var promptSettings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync("GetUserPrompt", promptSettings, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("GetUser", operation, null, null, TestContext.Current.CancellationToken);

        // assert - Prompts
        var prompt = await archive.TryGetPromptAsync("GetUserPrompt", TestContext.Current.CancellationToken);

        Assert.NotNull(prompt);
#if NET9_0_OR_GREATER
        Assert.True(JsonElement.DeepEquals(prompt.Settings.RootElement, prompt.Settings.RootElement));
#else
        Assert.True(
            JsonNode.DeepEquals(
                JsonNode.Parse(prompt.Settings.RootElement.GetRawText()),
                JsonNode.Parse(prompt.Settings.RootElement.GetRawText())));
#endif

        // assert - Tools
        using var tool = await archive.TryGetToolAsync("GetUser", TestContext.Current.CancellationToken);

        Assert.NotNull(tool);
        Assert.Equal(operation, tool.Document.ToArray());

        prompt.Dispose();
    }

    [Fact]
    public async Task AddPrompt_WithDuplicateKey_ThrowsInvalidOperationException()
    {
        // arrange
        await using var stream = CreateStream();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var metadata = CreateTestMetadata();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => archive.AddPromptAsync("GetUsersPrompt", settings, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddTool_WithDuplicateName_ThrowsInvalidOperationException()
    {
        // arrange
        await using var stream = CreateStream();
        var operation = "query GetUsers { users { id } }"u8.ToArray();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var metadata = CreateTestMetadata();

        // act & Assert
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("GetUsers", operation, settings, null, TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => archive.AddToolAsync("GetUsers", operation, settings, null, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("GetUsersPrompt")]
    [InlineData("CreateUserPrompt")]
    [InlineData("UpdateUserPrompt")]
    [InlineData("DeleteUserPrompt")]
    public async Task AddPrompt_WithValidNames_Succeeds(string name)
    {
        // arrange
        await using var stream = CreateStream();
        using var settings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");

        // act & Assert - Should not throw
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(CreateTestMetadata(), TestContext.Current.CancellationToken);
        await archive.AddPromptAsync(name, settings, TestContext.Current.CancellationToken);

        var prompt = await archive.TryGetPromptAsync(name, TestContext.Current.CancellationToken);
        Assert.NotNull(prompt);
        prompt.Dispose();
    }

    [Fact]
    public async Task GetArchiveMetadata_ReturnsPromptNamesAndToolNames()
    {
        // arrange
        await using var stream = CreateStream();
        using var promptSettings = JsonDocument.Parse("""{ "title": "Test Prompt" }""");
        var operation = "query GetUsers { users { id } }"u8.ToArray();
        var metadata = CreateTestMetadata();

        // act
        using var archive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true);
        await archive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
        await archive.AddPromptAsync("GetUsersPrompt", promptSettings, TestContext.Current.CancellationToken);
        await archive.AddToolAsync("GetUsers", operation, null, null, TestContext.Current.CancellationToken);

        // assert
        var retrievedMetadata = await archive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(retrievedMetadata);
        Assert.Contains("GetUsersPrompt", retrievedMetadata.Prompts);
        Assert.Contains("GetUsers", retrievedMetadata.Tools);
    }

    [Fact]
    public async Task Serialized_Prompt_Should_Be_Parseable_As_Prompt_Definition()
    {
        // arrange
        await using var stream = CreateStream();

        var settings = new McpPromptSettings
        {
            Title = "Search Products",
            Description = "Search for products in the catalog based on a search query.",
            Arguments =
            [
                new McpPromptSettingsArgument
                {
                    Name = "searchQuery",
                    Title = "Search Query",
                    Description = "The search query to find relevant products.",
                    Required = true
                }
            ],
            Icons =
            [
                new McpPromptSettingsIcon
                {
                    Source = new Uri("https://example.com/icon.png"),
                    MimeType = "image/png",
                    Sizes = ["64x64", "128x128"],
                    Theme = "light"
                }
            ],
            Messages =
            [
                new McpPromptSettingsMessage
                {
                    Role = "user",
                    Content = new McpPromptSettingsTextContent
                    {
                        Text = "Find products related to \"{searchQuery}\" in the product catalog."
                    }
                }
            ]
        };
        var promptDefinition = PromptDefinition.Create("TestPrompt", settings);

        using var settingsJson = McpPromptSettingsSerializer.Format(settings);

        var metadata = CreateTestMetadata();

        // act
        using (var writeArchive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await writeArchive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);
            await writeArchive.AddPromptAsync("TestPrompt", settingsJson, TestContext.Current.CancellationToken);
            await writeArchive.CommitAsync(TestContext.Current.CancellationToken);
        }

        stream.Position = 0;

        PromptDefinition parsedDefinition;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            var readMetadata = await readArchive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
            var promptName = readMetadata!.Prompts[0];
            using var prompt = await readArchive.TryGetPromptAsync(promptName, TestContext.Current.CancellationToken);

            var readSettings = McpPromptSettingsSerializer.Parse(prompt!.Settings);

            parsedDefinition = PromptDefinition.Create("TestPrompt", readSettings);
        }

        // assert
        Assert.Equal(promptDefinition.Name, parsedDefinition.Name);
        Assert.Equal(promptDefinition.Title, parsedDefinition.Title);
        Assert.Equal(promptDefinition.Description, parsedDefinition.Description);
        Assert.Equal(promptDefinition.Messages.Length, parsedDefinition.Messages.Length);

        for (var i = 0; i < promptDefinition.Arguments?.Length; i++)
        {
            Assert.Equal(promptDefinition.Arguments?[i].Name, parsedDefinition.Arguments?[i].Name);
            Assert.Equal(promptDefinition.Arguments?[i].Title, parsedDefinition.Arguments?[i].Title);
            Assert.Equal(promptDefinition.Arguments?[i].Description, parsedDefinition.Arguments?[i].Description);
            Assert.Equal(promptDefinition.Arguments?[i].Required, parsedDefinition.Arguments?[i].Required);
        }

        for (var i = 0; i < promptDefinition.Icons?.Length; i++)
        {
            Assert.Equal(promptDefinition.Icons?[i].Source, parsedDefinition.Icons?[i].Source);
            Assert.Equal(promptDefinition.Icons?[i].MimeType, parsedDefinition.Icons?[i].MimeType);
            Assert.Equal(promptDefinition.Icons?[i].Sizes, parsedDefinition.Icons?[i].Sizes);
            Assert.Equal(promptDefinition.Icons?[i].Theme, parsedDefinition.Icons?[i].Theme);
        }

        for (var i = 0; i < promptDefinition.Messages.Length; i++)
        {
            Assert.Equal(promptDefinition.Messages[i].Role, parsedDefinition.Messages[i].Role);
            if (promptDefinition.Messages[i].Content is TextContentBlockDefinition originalTextContent
                && parsedDefinition.Messages[i].Content is TextContentBlockDefinition parsedTextContent)
            {
                Assert.Equal(originalTextContent.Text, parsedTextContent.Text);
            }
            else
            {
                Assert.Fail("Message content types do not match.");
            }
        }
    }

    [Fact]
    public async Task Serialized_Tool_Should_Be_Parseable_As_Tool_Definition()
    {
        // arrange
        await using var stream = CreateStream();

        var document = Utf8GraphQLParser.Parse(
            "query GetUserById($id: ID!) { userById(id: $id) { id name email } }"u8.ToArray());
        var settings = new McpToolSettings
        {
            Title = "Get User By ID",
            Icons =
            [
                new McpToolSettingsIcon
                {
                    Source = new Uri("https://example.com/tool-icon.png"),
                    MimeType = "image/png",
                    Sizes = ["64x64", "128x128"],
                    Theme = "dark"
                }
            ],
            Annotations = new McpToolSettingsAnnotations
            {
                DestructiveHint = false,
                IdempotentHint = true,
                OpenWorldHint = false
            },
            View = new McpToolSettingsMcpAppView
            {
                Csp = new McpToolSettingsCsp
                {
                    BaseUriDomains = ["https://example.com"],
                    ConnectDomains = ["https://example.com"],
                    FrameDomains = ["https://example.com"],
                    ResourceDomains = ["https://example.com"]
                },
                Domain = "example.com",
                Permissions = new McpToolSettingsPermissions
                {
                    Camera = true,
                    ClipboardWrite = false,
                    Geolocation = true,
                    Microphone = false
                },
                PrefersBorder = true
            },
            Visibility = [McpAppViewVisibility.Model]
        };
        const string viewHtml = "<!-- View HTML -->";
        var toolDefinition = OperationToolDefinition.From(document, "TestTool", settings, viewHtml);

        using var settingsJson = McpToolSettingsSerializer.Format(settings);

        var metadata = CreateTestMetadata();

        // act
        using (var writeArchive = McpFeatureCollectionArchive.Create(stream, leaveOpen: true))
        {
            await writeArchive.SetArchiveMetadataAsync(metadata, TestContext.Current.CancellationToken);

            var ms = new MemoryStream();
            await toolDefinition.Document.PrintToAsync(ms, cancellationToken: TestContext.Current.CancellationToken);
            await writeArchive.AddToolAsync(
                toolDefinition.Name,
                ms.ToArray(),
                settingsJson,
                Encoding.UTF8.GetBytes(viewHtml),
                TestContext.Current.CancellationToken);
            await writeArchive.CommitAsync(TestContext.Current.CancellationToken);
        }

        stream.Position = 0;

        OperationToolDefinition parsedDefinition;
        using (var readArchive = McpFeatureCollectionArchive.Open(stream, leaveOpen: true))
        {
            var readMetadata = await readArchive.GetArchiveMetadataAsync(TestContext.Current.CancellationToken);
            var toolName = readMetadata!.Tools[0];
            using var tool = await readArchive.TryGetToolAsync(toolName, TestContext.Current.CancellationToken);

            var readDocument = Utf8GraphQLParser.Parse(tool!.Document.Span);
            var readSettings = tool.Settings is null ? null : McpToolSettingsSerializer.Parse(tool.Settings);

            var viewHtmlString =
                tool.ViewHtml is { } viewHtmlMemory
                    ? Encoding.UTF8.GetString(viewHtmlMemory.Span)
                    : null;
            parsedDefinition =
                OperationToolDefinition.From(readDocument, toolName, readSettings, viewHtmlString);
        }

        // assert
        Assert.Equal(toolDefinition.Document.ToString(), parsedDefinition.Document.ToString());
        Assert.Equal(toolDefinition.Name, parsedDefinition.Name);
        Assert.Equal(toolDefinition.Title, parsedDefinition.Title);
        Assert.Equal(toolDefinition.Icons?.Length, parsedDefinition.Icons?.Length);

        for (var i = 0; i < toolDefinition.Icons?.Length; i++)
        {
            Assert.Equal(toolDefinition.Icons?[i].Source, parsedDefinition.Icons?[i].Source);
            Assert.Equal(toolDefinition.Icons?[i].MimeType, parsedDefinition.Icons?[i].MimeType);
            Assert.Equal(toolDefinition.Icons?[i].Sizes, parsedDefinition.Icons?[i].Sizes);
            Assert.Equal(toolDefinition.Icons?[i].Theme, parsedDefinition.Icons?[i].Theme);
        }

        Assert.Equal(toolDefinition.DestructiveHint, parsedDefinition.DestructiveHint);
        Assert.Equal(toolDefinition.IdempotentHint, parsedDefinition.IdempotentHint);
        Assert.Equal(toolDefinition.OpenWorldHint, parsedDefinition.OpenWorldHint);
        Assert.Equal(toolDefinition.View?.Html, parsedDefinition.View?.Html);
        Assert.Equal(
            toolDefinition.View?.Csp?.BaseUriDomains,
            parsedDefinition.View?.Csp?.BaseUriDomains);
        Assert.Equal(
            toolDefinition.View?.Csp?.ConnectDomains,
            parsedDefinition.View?.Csp?.ConnectDomains);
        Assert.Equal(
            toolDefinition.View?.Csp?.FrameDomains,
            parsedDefinition.View?.Csp?.FrameDomains);
        Assert.Equal(
            toolDefinition.View?.Csp?.ResourceDomains,
            parsedDefinition.View?.Csp?.ResourceDomains);
        Assert.Equal(toolDefinition.View?.Domain, parsedDefinition.View?.Domain);
        Assert.Equal(
            toolDefinition.View?.Permissions?.Camera,
            parsedDefinition.View?.Permissions?.Camera);
        Assert.Equal(
            toolDefinition.View?.Permissions?.ClipboardWrite,
            parsedDefinition.View?.Permissions?.ClipboardWrite);
        Assert.Equal(
            toolDefinition.View?.Permissions?.Geolocation,
            parsedDefinition.View?.Permissions?.Geolocation);
        Assert.Equal(
            toolDefinition.View?.Permissions?.Microphone,
            parsedDefinition.View?.Permissions?.Microphone);
        Assert.Equal(
            toolDefinition.View?.PrefersBorder,
            parsedDefinition.View?.PrefersBorder);
        Assert.Equal(
            toolDefinition.Visibility,
            parsedDefinition.Visibility);
    }

    private MemoryStream CreateStream()
    {
        var stream = new MemoryStream();
        _streamsToDispose.Add(stream);
        return stream;
    }

    private static ArchiveMetadata CreateTestMetadata()
    {
        return new ArchiveMetadata
        {
            FormatVersion = new Version("1.0.0")
        };
    }

    public void Dispose()
    {
        foreach (var stream in _streamsToDispose)
        {
            stream.Dispose();
        }
    }
}
