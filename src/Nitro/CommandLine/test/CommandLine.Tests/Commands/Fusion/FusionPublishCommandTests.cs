using System.Text.Json;
using ChilliCream.Nitro.Client;
using ChilliCream.Nitro.Client.FusionConfiguration;
using ChilliCream.Nitro.CommandLine.FusionCompatibility;
using HotChocolate.Fusion;
using HotChocolate.Fusion.Packaging;
using Moq;

namespace ChilliCream.Nitro.CommandLine.Tests.Commands.Fusion;

public sealed class FusionPublishCommandTests(NitroCommandFixture fixture) : FusionCommandTestBase(fixture)
{
    [Fact]
    public async Task Help_ReturnsSuccess()
    {
        // arrange & act
        var result = await ExecuteCommandAsync("fusion", "publish", "--help");

        // assert
        result.AssertHelpOutput(
            """
            Description:
              Publish a Fusion configuration to a stage.

            Usage:
              nitro fusion publish [command] [options]

            Options:
              --api-id <api-id> (REQUIRED)                   The ID of the API [env: NITRO_API_ID]
              --tag <tag> (REQUIRED)                         The tag of the schema version to deploy [env: NITRO_TAG]
              --stage <stage> (REQUIRED)                     The name of the stage [env: NITRO_STAGE]
              -s, --source-schema <source-schema>            One or more source schemas that should be included in the composition. Source schemas can either be just a name ('example') or a name and a version ('example@1.0.0'). If no version is specified the value of the '--tag' option is taken as the source schema version.
              -f, --source-schema-file <source-schema-file>  One or more paths to a source schema file (.graphqls) or directory containing a source schema file
              -a, --archive <archive>                        The path to a Fusion archive file [env: NITRO_FUSION_CONFIG_FILE]
              --legacy-v1-archive <legacy-v1-archive>        The path to a Fusion v1 archive file. This option is only intended to be used during the migration from Fusion v1 to Fusion v2+.
              --force                                        Skip confirmation prompts for deletes and overwrites
              --wait-for-approval                            Wait for the deployment to be approved before completing [env: NITRO_WAIT_FOR_APPROVAL]
              -w, --working-directory <working-directory>    Set the working directory for the command
              --cloud-url <cloud-url>                        The URL of the Nitro backend (only needed for self-hosted or dedicated deployments) [env: NITRO_CLOUD_URL]
              --api-key <api-key>                            The API key or PAT used for authentication [env: NITRO_API_KEY]
              --output <json>                                The output format (enables non-interactive mode) [env: NITRO_OUTPUT_FORMAT]
              -?, -h, --help                                 Show help and usage information

            Commands:
              begin     Begin a configuration publish. This command will request a deployment slot.
              start     Start a Fusion configuration publish.
              validate  Validate a Fusion configuration against the schema and clients.
              cancel    Cancel a Fusion configuration publish.
              commit    Commit a Fusion configuration publish.

            Example:
              nitro fusion publish \
                --api-id "<api-id>" \
                --stage "dev" \
                --tag "v1" \
                --source-schema products \
                --source-schema reviews
            """);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task NoSession_Or_ApiKey_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);
        SetupNoAuthentication();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.AssertError(
            """
            This command requires an authenticated user. Either specify '--api-key' or run 'nitro login'.
            """);
    }

    #region Option Validation

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task MissingRequiredOptions_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Option '--api-id' is required.
            Option '--tag' is required.
            Option '--stage' is required.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task No_Archive_Or_SourceSchemaFile_Or_SourceSchema_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Missing one of the required options '--source-schema', '--source-schema-file', or '--archive'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task Archive_And_SourceSchemaFile_And_SourceSchema_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile,
            "--source-schema-file",
            SourceSchemaFile,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            The options '--source-schema', '--source-schema-file', and '--archive' are mutually exclusive.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WaitForApproval_And_Force_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema,
            "--wait-for-approval",
            "--force");

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            The '--force' and '--wait-for-approval' options are mutually exclusive.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    #endregion

    #region Archive

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WithArchive_FileDoesNotExist_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.AssertError(
            """
            Archive file '/some/working/directory/fusion.far' does not exist.
            """);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WithArchive_And_LegacyArchive_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertError(
            """
            The options '--archive' and '--legacy-v1-archive' are mutually exclusive.
            """);
    }

    [Fact]
    public async Task WithArchive_ReturnsSuccess()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertFusionSchema(schema);
    }

    [Fact]
    public async Task WithArchive_WithEnvVars_ReturnsSuccess()
    {
        // arrange
        SetupEnvironmentVariable(EnvironmentVariables.ApiId, ApiId);
        SetupEnvironmentVariable(EnvironmentVariables.Stage, Stage);
        SetupEnvironmentVariable(EnvironmentVariables.Tag, Tag);
        SetupEnvironmentVariable(EnvironmentVariables.FusionConfigFile, ArchiveFile);

        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync("fusion", "publish");

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertFusionSchema(schema);
    }

    [Theory]
    [MemberData(nameof(GetRequestDeploymentSlotErrors))]
    public async Task WithArchive_RequestDeploymentSlotHasErrors_ReturnsError(
        IBeginFusionConfigurationPublish_BeginFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation(waitForApproval: false, errors: error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_RequestDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetClaimDeploymentSlotErrors))]
    public async Task WithArchive_ClaimDeploymentSlotHasError_ReturnsError(
        IStartFusionConfigurationPublish_StartFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_ClaimDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetValidationErrors))]
    public async Task WithArchive_ValidationHasErrors_ReturnsError(
        IValidateFusionConfigurationPublish_ValidateFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_ValidationThrows_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_WaitForApproval_NoBreakingChanges_ReturnsSuccess()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--archive",
            ArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertFusionSchema(schema);
    }

    [Fact]
    public async Task WithArchive_BreakingChanges_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration failed validation.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_BreakingChanges_ReleasesDeploymentSlot()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        Assert.Equal(1, result.ExitCode);
        FusionConfigurationClientMock.Verify(
            x => x.ReleaseDeploymentSlotAsync(RequestId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task WithArchive_BreakingChanges_ReleaseFailure_PreservesValidationError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration failed validation.
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Something unexpected happened.
            This is the error that caused the publishing process to fail in the first place:
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_BreakingChanges_Force_ReturnsSuccess()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--force",
            "--archive",
            ArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── ! Force push is enabled.
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertFusionSchema(schema);
    }

    [Fact]
    public async Task WithArchive_WaitForApproval_BreakingChanges_Approved_ReturnsSuccess()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreateProcessingTaskApprovedEvent(),
            CreatePublishingSuccessEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--archive",
            ArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   ├── Your request has been approved.
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertFusionSchema(schema);
    }

    [Fact]
    public async Task WithArchive_WaitForApproval_BreakingChanges_NotApproved_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupReleaseDeploymentSlotMutation();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreatePublishingFailedEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   └── ✕ Fusion configuration version was rejected.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetUploadErrors))]
    public async Task WithArchive_UploadHasErrors_ReturnsError(
        ICommitFusionConfigurationPublish_CommitFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_UploadThrows_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_PublishingFailedWithErrors_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(CreatePublishingFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Fusion configuration version was rejected.
            │       ├── Invalid GraphQL schema
            │       │   └── Field 'Query.foo' has no type. (SCHEMA_ERROR)
            │       └── An error occurred.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithArchive_ReleaseDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Something unexpected happened.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetReleaseDeploymentSlotErrors))]
    public async Task WithArchive_ReleaseDeploymentSlotHasErrors_ReturnsError(
        ICancelFusionConfigurationPublish_CancelFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation(error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--archive",
            ArchiveFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            $"""
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            {expectedErrorMessage}
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    #endregion

    #region Source Schema File

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WithSourceSchemaFile_FileDoesNotExist_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertError(
            """
            Schema file '/some/working/directory/products/schema.graphqls' does not exist.
            """);
    }

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WithSourceSchemaFile_And_LegacyArchive_FileDoesNotExist_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertError(
            """
            Legacy archive file '/some/working/directory/fusion-v1.fgp' does not exist.
            """);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task Publish_Should_ComposeOntoTheStage_When_TheStageHoldsAConnectorConfiguration()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownloadByNitroRule(await CreateConnectorArchiveAsync());
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        Assert.Equal(
            [WellKnownVersions.ConnectorGatewayFormatVersion],
            await archive.GetSupportedGatewayFormatsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(
            ["products", "weather"],
            await archive.GetSourceSchemaNamesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Publish_Should_WriteOnlyGatewayFormat2_0_When_TheConnectorSchemaIsReplacedWithoutConnectors()
    {
        // arrange
        SetupSourceSchemaFile(
            "weather/schema.graphqls",
            "weather/schema-settings.json",
            "weather",
            "type Query { temperature: String }");
        SetupStageCompositionSettings();
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownloadByNitroRule(await CreateConnectorArchiveAsync());
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            "weather/schema.graphqls");

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        Assert.Equal(
            [WellKnownVersions.LatestGatewayFormatVersion],
            await archive.GetSupportedGatewayFormatsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(
            ["weather"],
            await archive.GetSourceSchemaNamesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Publish_Should_NotKeepTheGatewayFormatsOfTheStageArchive_When_NoSchemaHasAConnector()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupEmptyFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var configuration = await archive.TryGetGatewayConfigurationAsync(
            WellKnownVersions.LatestGatewayFormatVersion,
            TestContext.Current.CancellationToken);
        Assert.Equal(
            [WellKnownVersions.LatestGatewayFormatVersion],
            await archive.GetSupportedGatewayFormatsAsync(TestContext.Current.CancellationToken));
        Assert.Equal(WellKnownVersions.LatestGatewayFormatVersion, configuration?.Version);
    }

    [Fact]
    public async Task WithSourceSchemaFile_NullStageCompositionSettings_ArchiveSettingsPreserved()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupFusionConfigurationDownloadWithCompositionSettings(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "enableGlobalObjectIdentification": false,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(settings);
        settings.RootElement.ToString().MatchInlineSnapshot(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "defaultListSize": null,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": false,
                "enumValuesMergeBehavior": null,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
    }

    [Fact]
    public async Task WithSourceSchemaFile_PartialStageCompositionSettings_OnlyOverridesProvidedSettings()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings(
            new StageCompositionSettings
            {
                ExcludeByTag = ["fromStage"],
                TagMergeBehavior = CompositionDirectiveMergeBehavior.IncludePrivate
            });
        SetupFusionConfigurationDownloadWithCompositionSettings(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "enableGlobalObjectIdentification": false,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(settings);
        settings.RootElement.ToString().MatchInlineSnapshot(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromStage"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "defaultListSize": null,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": false,
                "enumValuesMergeBehavior": null,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "IncludePrivate"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
    }

    [Fact]
    public async Task WithSourceSchemaFile_StageCompositionSettings_OverridesArchiveSettings()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings(
            new StageCompositionSettings
            {
                AllowNonResolvableInterfaceObjects = true,
                DefaultListSize = 25,
                EnumValuesMergeBehavior = CompositionEnumValuesMergeBehavior.Union,
                ShareableFieldRuntimeTypeRouting = CompositionShareableFieldRuntimeTypeRouting.CommonRuntimeTypes
            });
        SetupFusionConfigurationDownloadWithCompositionSettings(
            """
            {
              "merger": {
                "defaultListSize": 10,
                "enumValuesMergeBehavior": "Strict"
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": false,
                "shareableFieldRuntimeTypeRouting": "SourceLocal"
              }
            }
            """);
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(settings);
        settings.RootElement.ToString().MatchInlineSnapshot(
            """
            {
              "preprocessor": {
                "excludeByTag": null
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": null,
                "defaultListSize": 25,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": null,
                "enumValuesMergeBehavior": "Union",
                "nodeResolution": null,
                "removeUnreferencedDefinitions": null,
                "tagMergeBehavior": null
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": true,
                "shareableFieldRuntimeTypeRouting": "CommonRuntimeTypes"
              }
            }
            """);
    }

    [Fact]
    public async Task WithSourceSchemaFile_StageCompositionSettingsThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupStageCompositionSettingsException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Failed to download the composition settings from stage 'dev': Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✕ Failed to download the composition settings from stage 'dev'.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_StageCompositionSettingsPersistedOperationRejected_ProducesWarning()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupStageCompositionSettingsPersistedOperationRejected();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   ├── ! Failed to download the composition settings from stage 'dev': If you are targeting a self-hosted instance, make sure it is running the latest version.
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_FarInRegistry_WithLegacyArchive_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFarInRegistryWithLegacyArchiveSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_FgpInRegistry_NoLocalLegacyArchive_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupLegacyFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Stage 'dev' currently has a Fusion v1 archive but no '--legacy-v1-archive' was provided. The server-stored Fusion v1 archive may be outdated and cannot be used as the composition base. Please provide a local Fusion v1 archive via '--legacy-v1-archive'.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✕ Failed to download the existing Fusion configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_LocalLegacyArchive_FgpInRegistry_NewSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetMigratedLegacyArchiveSchemaAsync(capturedStream);
        AssertMigratedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_LocalLegacyArchive_FgpInRegistry_OverridingSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile(
            SourceSchemaReviewsFile,
            SourceSchemaReviewsSettingsFile,
            SourceSchemaReviews);
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaReviewsFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetOverriddenLegacyArchiveSchemaAsync(capturedStream);
        AssertOverriddenFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_LocalLegacyArchive_NoArchiveInRegistry_NewSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetMigratedLegacyArchiveSchemaAsync(capturedStream);
        AssertMigratedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_LocalLegacyArchive_NoArchiveInRegistry_OverridingSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile(
            SourceSchemaReviewsFile,
            SourceSchemaReviewsSettingsFile,
            SourceSchemaReviews);
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaReviewsFile,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetOverriddenLegacyArchiveSchemaAsync(capturedStream);
        AssertOverriddenFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ExistingRequestId_ReusesSlotAndSkipsClaim()
    {
        // arrange
        SetupFusionPublishingStateCache(RequestId);
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Reusing existing publication request. (ID: request-id)
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
        FusionConfigurationClientMock.Verify(
            x => x.RequestDeploymentSlotAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<SourceSchemaVersion[]?>(),
                It.IsAny<bool>(),
                It.IsAny<SourceMetadata?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        FusionConfigurationClientMock.Verify(
            x => x.ClaimDeploymentSlotAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyFusionPublishingStateCacheDeleted();
    }

    [Fact]
    public async Task WithSourceSchemaFile_WithEnvVars_ReturnsSuccess()
    {
        // arrange
        SetupEnvironmentVariable(EnvironmentVariables.ApiId, ApiId);
        SetupEnvironmentVariable(EnvironmentVariables.Stage, Stage);
        SetupEnvironmentVariable(EnvironmentVariables.Tag, Tag);

        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Theory]
    [MemberData(nameof(GetRequestDeploymentSlotErrors))]
    public async Task WithSourceSchemaFile_RequestDeploymentSlotHasErrors_ReturnsError(
        IBeginFusionConfigurationPublish_BeginFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation(waitForApproval: false, errors: error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_RequestDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetClaimDeploymentSlotErrors))]
    public async Task WithSourceSchemaFile_ClaimDeploymentSlotHasError_ReturnsError(
        IStartFusionConfigurationPublish_StartFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ClaimDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ConfigurationDownloadThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownloadException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✕ Failed to download the existing Fusion configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_CompositionErrors_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFileWithInvalidSchema();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Source schema validation failed.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✕ Failed to compose new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.

            ## Composition log

            ❌ [ERR] The @require directive on argument 'Query.field(arg:)' in schema 'products' contains invalid syntax in the 'field' argument. (REQUIRE_INVALID_SYNTAX)
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetValidationErrors))]
    public async Task WithSourceSchemaFile_ValidationHasErrors_ReturnsError(
        IValidateFusionConfigurationPublish_ValidateFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ValidationThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_BreakingChanges_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration failed validation.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_BreakingChanges_Force_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--force",
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── ! Force push is enabled.
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_WaitForApproval_NoBreakingChanges_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_WaitForApproval_BreakingChanges_Approved_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreateProcessingTaskApprovedEvent(),
            CreatePublishingSuccessEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   ├── Your request has been approved.
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchemaFile_WaitForApproval_BreakingChanges_NotApproved_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreatePublishingFailedEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   └── ✕ Fusion configuration version was rejected.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetUploadErrors))]
    public async Task WithSourceSchemaFile_UploadHasErrors_ReturnsError(
        ICommitFusionConfigurationPublish_CommitFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_UploadThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_PublishingFailedWithErrors_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(CreatePublishingFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Fusion configuration version was rejected.
            │       ├── Invalid GraphQL schema
            │       │   └── Field 'Query.foo' has no type. (SCHEMA_ERROR)
            │       └── An error occurred.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchemaFile_ReleaseDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Something unexpected happened.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetReleaseDeploymentSlotErrors))]
    public async Task WithSourceSchemaFile_ReleaseDeploymentSlotHasErrors_ReturnsError(
        ICancelFusionConfigurationPublish_CancelFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaFile();
        SetupRequestDeploymentSlotMutation();
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation(error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema-file",
            SourceSchemaFile);

        // assert
        result.StdErr.MatchInlineSnapshot(
            $"""
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            {expectedErrorMessage}
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    #endregion

    #region Source Schema

    [Theory]
    [InlineData(InteractionMode.Interactive)]
    [InlineData(InteractionMode.NonInteractive)]
    [InlineData(InteractionMode.JsonOutput)]
    public async Task WithSourceSchema_And_LegacyArchive_FileDoesNotExist_ReturnsError(InteractionMode mode)
    {
        // arrange
        SetupInteractionMode(mode);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertError(
            """
            Legacy archive file '/some/working/directory/fusion-v1.fgp' does not exist.
            """);
    }

    [Fact]
    public async Task WithSourceSchema_SourceSchemaDoesNotExist_ReturnsError()
    {
        // arrange
        SetupMissingSourceSchemaDownload();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Could not find source schema 'products' with version 'v1'.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✕ Could not find source schema 'products' with version 'v1'.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_SourceSchemaDownloadThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownloadException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✕ Failed to download source schemas.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_FarInRegistry_WithLegacyArchive_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFarInRegistryWithLegacyArchiveSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_FgpInRegistry_NoLocalLegacyArchive_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupLegacyFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Stage 'dev' currently has a Fusion v1 archive but no '--legacy-v1-archive' was provided. The server-stored Fusion v1 archive may be outdated and cannot be used as the composition base. Please provide a local Fusion v1 archive via '--legacy-v1-archive'.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✕ Failed to download the existing Fusion configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_LocalLegacyArchive_FgpInRegistry_NewSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetMigratedLegacyArchiveSchemaAsync(capturedStream);
        AssertMigratedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_LocalLegacyArchive_FgpInRegistry_OverridingSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupReviewsSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaReviewsVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchemaReviews,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetOverriddenLegacyArchiveSchemaAsync(capturedStream);
        AssertOverriddenFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_LocalLegacyArchive_NoArchiveInRegistry_NewSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetMigratedLegacyArchiveSchemaAsync(capturedStream);
        AssertMigratedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_LocalLegacyArchive_NoArchiveInRegistry_OverridingSourceSchema_ReturnsSuccess()
    {
        // arrange
        SetupReviewsSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupLegacyArchiveFile();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaReviewsVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupMissingFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchemaReviews,
            "--legacy-v1-archive",
            LegacyArchiveFile);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ! There is no existing configuration on 'dev', using --legacy-v1-archive instead.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetOverriddenLegacyArchiveSchemaAsync(capturedStream);
        AssertOverriddenFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_ExistingRequestId_ReusesSlotAndSkipsClaim()
    {
        // arrange
        SetupFusionPublishingStateCache(RequestId);
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Reusing existing publication request. (ID: request-id)
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
        FusionConfigurationClientMock.Verify(
            x => x.RequestDeploymentSlotAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<SourceSchemaVersion[]?>(),
                It.IsAny<bool>(),
                It.IsAny<SourceMetadata?>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        FusionConfigurationClientMock.Verify(
            x => x.ClaimDeploymentSlotAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        VerifyFusionPublishingStateCacheDeleted();
    }

    [Fact]
    public async Task WithSourceSchema_WithEnvVars_ReturnsSuccess()
    {
        // arrange
        SetupEnvironmentVariable(EnvironmentVariables.ApiId, ApiId);
        SetupEnvironmentVariable(EnvironmentVariables.Stage, Stage);
        SetupEnvironmentVariable(EnvironmentVariables.Tag, Tag);

        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_WithExplicitSourceSchemaVersion_ReturnsSuccess()
    {
        // arrange
        const string sourceSchemaVersion = "1.2.3";
        SetupSourceSchemaDownload(version: sourceSchemaVersion);
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(
            sourceSchemaVersions: [new SourceSchemaVersion(SourceSchema, sourceSchemaVersion)]);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema + "@" + sourceSchemaVersion);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Theory]
    [MemberData(nameof(GetRequestDeploymentSlotErrors))]
    public async Task WithSourceSchema_RequestDeploymentSlotHasErrors_ReturnsError(
        IBeginFusionConfigurationPublish_BeginFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(waitForApproval: false, sourceSchemaVersions: SourceSchemaVersions, errors: error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_RequestDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   └── ✕ Failed to request a deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetClaimDeploymentSlotErrors))]
    public async Task WithSourceSchema_ClaimDeploymentSlotHasError_ReturnsError(
        IStartFusionConfigurationPublish_StartFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_ClaimDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_CompositionErrors_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownloadWithInvalidSchema();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Source schema validation failed.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✕ Failed to compose new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.

            ## Composition log

            ❌ [ERR] The @require directive on argument 'Query.field(arg:)' in schema 'products' contains invalid syntax in the 'field' argument. (REQUIRE_INVALID_SYNTAX)
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_ConfigurationDownloadThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownloadException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✕ Failed to download the existing Fusion configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_NullStageCompositionSettings_ArchiveSettingsPreserved()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupFusionConfigurationDownloadWithCompositionSettings(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "enableGlobalObjectIdentification": false,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(settings);
        settings.RootElement.ToString().MatchInlineSnapshot(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "defaultListSize": null,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": false,
                "enumValuesMergeBehavior": null,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
    }

    [Fact]
    public async Task WithSourceSchema_PartialStageCompositionSettings_OnlyOverridesProvidedSettings()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings(
            new StageCompositionSettings
            {
                ExcludeByTag = ["fromStage"],
                TagMergeBehavior = CompositionDirectiveMergeBehavior.IncludePrivate
            });
        SetupFusionConfigurationDownloadWithCompositionSettings(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromArchive"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "enableGlobalObjectIdentification": false,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "Include"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        Assert.Equal(0, result.ExitCode);
        using var archive = FusionArchive.Open(capturedStream);
        using var settings = await archive.GetCompositionSettingsAsync(
            TestContext.Current.CancellationToken);
        Assert.NotNull(settings);
        settings.RootElement.ToString().MatchInlineSnapshot(
            """
            {
              "preprocessor": {
                "excludeByTag": [
                  "fromStage"
                ]
              },
              "merger": {
                "addFusionDefinitions": null,
                "cacheControlMergeBehavior": "Include",
                "defaultListSize": null,
                "maxFieldCost": null,
                "maxTypeCost": null,
                "enforceCostLimits": null,
                "skipCostAnalyzer": null,
                "maxResponseSize": null,
                "costPlanCacheSize": null,
                "caseBudget": null,
                "caseBudgetExceededBehavior": null,
                "enableGlobalObjectIdentification": false,
                "enumValuesMergeBehavior": null,
                "nodeResolution": null,
                "removeUnreferencedDefinitions": false,
                "tagMergeBehavior": "IncludePrivate"
              },
              "satisfiability": {
                "includeSatisfiabilityPaths": null
              },
              "apolloFederationCompatibility": {
                "allowNonResolvableInterfaceObjects": null,
                "shareableFieldRuntimeTypeRouting": null
              }
            }
            """);
    }

    [Fact]
    public async Task WithSourceSchema_StageCompositionSettingsThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupStageCompositionSettingsException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Failed to download the composition settings from stage 'dev': Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✕ Failed to download the composition settings from stage 'dev'.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_StageCompositionSettingsPersistedOperationRejected_ProducesWarning()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupStageCompositionSettingsPersistedOperationRejected();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   ├── ! Failed to download the composition settings from stage 'dev': If you are targeting a self-hosted instance, make sure it is running the latest version.
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Theory]
    [MemberData(nameof(GetValidationErrors))]
    public async Task WithSourceSchema_ValidationHasErrors_ReturnsError(
        IValidateFusionConfigurationPublish_ValidateFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_ValidationThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);
        ;

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   └── ✕ Failed to validate the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_BreakingChanges_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration failed validation.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_BreakingChanges_Force_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription(
            CreateValidationInProgressEvent(),
            CreateValidationFailedEventWithErrors());
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--force",
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── ! Force push is enabled.
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✕ Fusion configuration failed validation.
            │       ├── GraphQL schema changes
            │       │   ├── ✕ Directive foo was modified
            │       │   │   ├── ✓ Directive location FieldDefinition added
            │       │   │   └── ✕ Directive location Field removed
            │       │   ├── ✕ Object type Foo was modified
            │       │   │   ├── ✓ Field Foo.bar of type String! was added
            │       │   │   └── ✕ Field Foo.baz of type Int! was removed
            │       │   ├── ! Enum Status was modified
            │       │   │   ├── ! Enum value Status.ACTIVE was added
            │       │   │   └── ✕ Enum value Status.DELETED was removed
            │       │   ├── ✓ Type system member NewType was added.
            │       │   └── ✕ Type system member OldType was removed.
            │       ├── Invalid GraphQL schema
            │       │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │       ├── Client 'TestClient' (ID: client-1)
            │       │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │       │       └── foo (10:10)
            │       ├── OpenAPI collection 'petstore' (ID: collection-1)
            │       │   └── Endpoint 'GET /fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │       │   └── Tool 'Fail'
            │       │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │       ├── An unexpected error occurred.
            │       ├── The validation timed out.
            │       └── The request did not become ready in time.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_WaitForApproval_NoBreakingChanges_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true, sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_WaitForApproval_BreakingChanges_Approved_ReturnsSuccess()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true, sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        var capturedStream = SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreateProcessingTaskApprovedEvent(),
            CreatePublishingSuccessEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema",
            SourceSchema);

        // assert
        result.AssertSuccess(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   ├── Your request has been approved.
            │   └── ✓ Uploaded configuration.
            └── ✓ Published configuration 'v1' to 'dev'.
            """);
        var schema = await GetFusionSchemaAsync(capturedStream);
        AssertComposedFusionSchema(schema);
    }

    [Fact]
    public async Task WithSourceSchema_WaitForApproval_BreakingChanges_NotApproved_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(waitForApproval: true, sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupReleaseDeploymentSlotMutation();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(
            CreateWaitForApprovalEventWithErrors(),
            CreatePublishingFailedEvent());

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--wait-for-approval",
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Uploading configuration to 'dev'
            │   ├── ! Failed validation.
            │   │   ├── Invalid GraphQL schema
            │   │   │   └── There is no object type implementing interface 'InterfaceWithoutImplementation'. (SCHEMA_INTERFACE_NO_IMPL)
            │   │   ├── Client 'TestClient' (ID: client-1)
            │   │   │   └── Operation '6D12E4A815C50C504695E548EAF680BC8F337AC87E763E5689C685522A01BC59' (Deployed tags: 1.0.0)
            │   │   │       └── foo (10:10)
            │   │   ├── OpenAPI collection 'petstore' (ID: collection-1)
            │   │   │   └── Endpoint 'GET /fail'
            │   │   │       └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   │   └── MCP Feature Collection 'mcp-collection' (ID: mcp-1)
            │   │       └── Tool 'Fail'
            │   │           └── The field 'person' does not exist on the type 'Query'. (1:14)
            │   ├── ⏳ Waiting for approval. Approve in Nitro to continue.
            │   └── ✕ Fusion configuration version was rejected.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetUploadErrors))]
    public async Task WithSourceSchema_UploadHasErrors_ReturnsError(
        ICommitFusionConfigurationPublish_CommitFusionConfigurationPublish_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation(error);
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(expectedErrorMessage);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_UploadThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutationException();
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Failed to upload the new configuration.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_PublishingFailedWithErrors_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupStageCompositionSettings();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        SetupFusionConfigurationDownload();
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation();
        SetupFusionConfigurationUploadSubscription(CreatePublishingFailedEventWithErrors());
        SetupReleaseDeploymentSlotMutation();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration version was rejected.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✓ Claimed deployment slot.
            ├── Downloading existing configuration from 'dev'
            │   └── ✓ Downloaded existing configuration from 'dev'.
            ├── Composing new configuration
            │   └── ✓ Composed new configuration.
            ├── Validating configuration against 'dev'
            │   ├── Validating...
            │   └── ✓ Fusion configuration passed validation.
            ├── Uploading configuration to 'dev'
            │   └── ✕ Fusion configuration version was rejected.
            │       ├── Invalid GraphQL schema
            │       │   └── Field 'Query.foo' has no type. (SCHEMA_ERROR)
            │       └── An error occurred.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task WithSourceSchema_ReleaseDeploymentSlotThrows_ReturnsError()
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutationException();

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Something unexpected happened.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Theory]
    [MemberData(nameof(GetReleaseDeploymentSlotErrors))]
    public async Task WithSourceSchema_ReleaseDeploymentSlotHasErrors_ReturnsError(
        ICancelFusionConfigurationPublish_CancelFusionConfigurationComposition_Errors error,
        string expectedErrorMessage)
    {
        // arrange
        SetupSourceSchemaDownload();
        SetupRequestDeploymentSlotMutation(sourceSchemaVersions: SourceSchemaVersions);
        SetupRequestDeploymentSlotSubscription();
        // Note: We throw during the publishing process to trigger the finally block where the slot is released.
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation(error);

        // act
        var result = await ExecuteCommandAsync(
            "fusion",
            "publish",
            "--api-id",
            ApiId,
            "--stage",
            Stage,
            "--tag",
            Tag,
            "--source-schema",
            SourceSchema);

        // assert
        result.StdErr.MatchInlineSnapshot(
            $"""
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            {expectedErrorMessage}
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        result.StdOut.MatchInlineSnapshot(
            """
            Publishing new Fusion configuration version 'v1' of API 'api-1' to stage 'dev'
            ├── Downloading 1 source schema(s)
            │   └── ✓ Downloaded 1 source schema(s).
            ├── Requesting deployment slot
            │   ├── Publication request created. (ID: request-id)
            │   └── ✓ Deployment slot ready.
            ├── Claiming deployment slot
            │   └── ✕ Failed to claim the deployment slot.
            └── ✕ Failed to publish a new Fusion configuration version.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    #endregion

    private void AssertFusionSchema(string schema)
    {
        schema.MatchInlineSnapshot(
            """
            schema {
              query: Query
            }

            type Query
              @fusion__type(schema: REVIEWS) {
              cachedField: String
                @cacheControl(maxAge: 60, scope: PUBLIC)
                @fusion__field(schema: REVIEWS)
              tag1Field: String
                @fusion__field(schema: REVIEWS)
              tag2Field: String
                @fusion__field(schema: REVIEWS)
            }

            enum CacheControlScope
              @fusion__type(schema: REVIEWS) {
              "The value to cache is specific to a single user."
              PRIVATE
                @fusion__enumValue(schema: REVIEWS)
              "The value to cache is not tied to a single user."
              PUBLIC
                @fusion__enumValue(schema: REVIEWS)
            }

            "The fusion__Schema enum is a generated type used within an execution schema document to refer to a source schema in a type-safe manner."
            enum fusion__Schema {
              REVIEWS
                @fusion__schema_metadata(name: "reviews")
            }

            "The fusion__FieldDefinition scalar is used to represent a GraphQL field definition specified in the GraphQL spec."
            scalar fusion__FieldDefinition

            "The fusion__FieldSelectionMap scalar is used to represent the FieldSelectionMap type specified in the GraphQL Federation Spec."
            scalar fusion__FieldSelectionMap

            "The fusion__FieldSelectionPath scalar is used to represent a path of field names relative to the Query type."
            scalar fusion__FieldSelectionPath

            "The fusion__FieldSelectionSet scalar is used to represent a GraphQL selection set. To simplify the syntax, the outermost selection set is not wrapped in curly braces."
            scalar fusion__FieldSelectionSet

            directive @cacheControl(inheritMaxAge: Boolean maxAge: Int scope: CacheControlScope sharedMaxAge: Int vary: [String]) on OBJECT | FIELD_DEFINITION | INTERFACE | UNION

            "The @fusion__cost directive specifies cost metadata for each source schema."
            directive @fusion__cost("The name of the source schema that defined the cost metadata." schema: fusion__Schema! "The weight defined in the source schema." weight: String!) repeatable on SCALAR | OBJECT | FIELD_DEFINITION | ARGUMENT_DEFINITION | ENUM | INPUT_FIELD_DEFINITION

            "The @fusion__enumValue directive specifies which source schema provides an enum value."
            directive @fusion__enumValue("The name of the source schema that provides the specified enum value." schema: fusion__Schema!) repeatable on ENUM_VALUE

            "The @fusion__field directive specifies which source schema provides a field in a composite type and what execution behavior it has."
            directive @fusion__field("Indicates that this field is only partially provided and must be combined with `provides`." partial: Boolean! = false "A selection set of fields this field provides in the composite schema." provides: fusion__FieldSelectionSet "The name of the source schema that originally provided this field." schema: fusion__Schema! "The field type in the source schema if it differs in nullability or structure." sourceType: String) repeatable on FIELD_DEFINITION

            "The @fusion__implements directive specifies on which source schema an interface is implemented by an object or interface type."
            directive @fusion__implements("The name of the interface type." interface: String! "The name of the source schema on which the annotated type implements the specified interface." schema: fusion__Schema!) repeatable on OBJECT | INTERFACE

            "The @fusion__inaccessible directive is used to prevent specific type system members from being accessible through the client-facing composite schema, even if they are accessible in the underlying source schemas."
            directive @fusion__inaccessible on SCALAR | OBJECT | FIELD_DEFINITION | ARGUMENT_DEFINITION | INTERFACE | UNION | ENUM | ENUM_VALUE | INPUT_OBJECT | INPUT_FIELD_DEFINITION

            "The @fusion__inputField directive specifies which source schema provides an input field in a composite input type."
            directive @fusion__inputField("The name of the source schema that originally provided this input field." schema: fusion__Schema! "The field type in the source schema if it differs in nullability or structure." sourceType: String) repeatable on ARGUMENT_DEFINITION | INPUT_FIELD_DEFINITION

            "The @fusion__listSize directive specifies list size metadata for each source schema."
            directive @fusion__listSize("The assumed size of the list as defined in the source schema." assumedSize: Int "The single slicing argument requirement of the list as defined in the source schema." requireOneSlicingArgument: Boolean "The name of the source schema that defined the list size metadata." schema: fusion__Schema! "The sized fields of the list as defined in the source schema." sizedFields: [String!] "The slicing argument default value of the list as defined in the source schema." slicingArgumentDefaultValue: Int "The slicing arguments of the list as defined in the source schema." slicingArguments: [String!]) repeatable on FIELD_DEFINITION

            "The @fusion__lookup directive specifies how the distributed executor can resolve data for an entity type from a source schema by a stable key."
            directive @fusion__lookup("The GraphQL field definition in the source schema that can be used to look up the entity." field: fusion__FieldDefinition! "Is the lookup meant as an entry point or just to provide more data." internal: Boolean! = false "A selection set on the annotated entity type that describes the stable key for the lookup." key: fusion__FieldSelectionSet! "The map describes how the key values are resolved from the annotated entity type." map: [fusion__FieldSelectionMap!]! "The path to the lookup field relative to the Query type." path: fusion__FieldSelectionPath "The name of the source schema where the annotated entity type can be looked up from." schema: fusion__Schema!) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__requires directive specifies if a field has requirements on a source schema."
            directive @fusion__requires("The GraphQL field definition in the source schema that this field depends on." field: fusion__FieldDefinition! "The map describes how the argument values for the source schema are resolved from the arguments of the field exposed in the client-facing composite schema and from required data relative to the current type." map: [fusion__FieldSelectionMap]! "A selection set on the annotated field that describes its requirements." requirements: fusion__FieldSelectionSet! "The name of the source schema where this field has requirements to data on other source schemas." schema: fusion__Schema!) repeatable on FIELD_DEFINITION

            "The @fusion__schema_metadata directive is used to provide additional metadata for a source schema."
            directive @fusion__schema_metadata("The name of the source schema." name: String!) on ENUM_VALUE

            "The @fusion__type directive specifies which source schemas provide parts of a composite type."
            directive @fusion__type("The name of the source schema that originally provided part of the annotated type." schema: fusion__Schema!) repeatable on SCALAR | OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT

            "The @fusion__unionMember directive specifies which source schema provides a member type of a union."
            directive @fusion__unionMember("The name of the member type." member: String! "The name of the source schema that provides the specified member type." schema: fusion__Schema!) repeatable on UNION

            """);
    }

    private void AssertMigratedFusionSchema(string schema)
    {
        schema.MatchInlineSnapshot(
            """
            schema
              @fusion__execution(
                nodeResolution: GATEWAY
                shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
              ) {
              query: Query
            }

            type Query @fusion__type(schema: PRODUCTS) @fusion__type(schema: REVIEWS) {
              cachedField: String
                @cacheControl(maxAge: 60, scope: PUBLIC)
                @fusion__field(schema: REVIEWS)
              field: String! @fusion__field(schema: PRODUCTS)
              node(id: ID! @fusion__inputField(schema: REVIEWS)): Node
                @fusion__field(schema: REVIEWS)
              tag1Field: String @fusion__field(schema: REVIEWS)
              tag2Field: String @fusion__field(schema: REVIEWS)
            }

            type Review implements Node
              @fusion__type(schema: REVIEWS)
              @fusion__implements(schema: REVIEWS, interface: "Node") {
              body: String @fusion__field(schema: REVIEWS)
              id: ID! @fusion__field(schema: REVIEWS)
            }

            interface Node
              @fusion__type(schema: REVIEWS)
              @fusion__lookup(
                schema: REVIEWS
                key: "id"
                field: "node(id: ID!): Node"
                map: ["id"]
                path: null
                internal: false
              ) {
              id: ID! @fusion__field(schema: REVIEWS)
            }

            enum CacheControlScope @fusion__type(schema: REVIEWS) {
              "The value to cache is not tied to a single user."
              PUBLIC @fusion__enumValue(schema: REVIEWS)
              "The value to cache is specific to a single user."
              PRIVATE @fusion__enumValue(schema: REVIEWS)
            }

            enum fusion__CaseBudgetExceededBehavior {
              EVALUATE_PER_REQUEST
              OVERESTIMATE
            }

            enum fusion__NodeResolution {
              GATEWAY
              SOURCE_SCHEMA
            }

            "The fusion__Schema enum is a generated type used within an execution schema document to refer to a source schema in a type-safe manner."
            enum fusion__Schema {
              PRODUCTS @fusion__schema_metadata(name: "products")
              REVIEWS @fusion__schema_metadata(name: "reviews")
            }

            enum fusion__ShareableFieldRuntimeTypeRouting {
              SOURCE_LOCAL
              COMMON_RUNTIME_TYPES
            }

            "The fusion__FieldDefinition scalar is used to represent a GraphQL field definition specified in the GraphQL spec."
            scalar fusion__FieldDefinition

            "The fusion__FieldSelectionMap scalar is used to represent the FieldSelectionMap type specified in the GraphQL Federation Spec."
            scalar fusion__FieldSelectionMap

            "The fusion__FieldSelectionPath scalar is used to represent a path of field names relative to the Query type."
            scalar fusion__FieldSelectionPath

            "The fusion__FieldSelectionSet scalar is used to represent a GraphQL selection set. To simplify the syntax, the outermost selection set is not wrapped in curly braces."
            scalar fusion__FieldSelectionSet

            directive @cacheControl(
              inheritMaxAge: Boolean
              maxAge: Int
              scope: CacheControlScope
              sharedMaxAge: Int
              vary: [String]
            ) on OBJECT | FIELD_DEFINITION | INTERFACE | UNION

            "The @fusion__context directive specifies that the values of a type set a named context in a source schema."
            directive @fusion__context(
              "The name of the context."
              name: String!
              "The name of the source schema in which the type sets the context."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__cost directive specifies cost metadata for each source schema."
            directive @fusion__cost(
              "The name of the source schema that defined the cost metadata."
              schema: fusion__Schema!
              "The weight defined in the source schema."
              weight: String!
            ) repeatable on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | ENUM
              | INPUT_FIELD_DEFINITION

            directive @fusion__cost_options(
              caseBudget: Int
              caseBudgetExceededBehavior: fusion__CaseBudgetExceededBehavior
              costPlanCacheSize: Int
              defaultListSize: Int
              enforceCostLimits: Boolean
              maxFieldCost: Float
              maxResponseSize: Float
              maxTypeCost: Float
              skipAnalyzer: Boolean
            ) on SCHEMA

            "The @fusion__enumValue directive specifies which source schema provides an enum value."
            directive @fusion__enumValue(
              "The name of the source schema that provides the specified enum value."
              schema: fusion__Schema!
            ) repeatable on ENUM_VALUE

            directive @fusion__eventStream(
              broker: String
              cursorArgument: String
              cursorField: String
              message: fusion__FieldSelectionSet!
              schema: fusion__Schema!
              topics: [String!]
            ) on FIELD_DEFINITION

            directive @fusion__execution(
              nodeResolution: fusion__NodeResolution! = GATEWAY
              shareableFieldRuntimeTypeRouting: fusion__ShareableFieldRuntimeTypeRouting! = SOURCE_LOCAL
            ) on SCHEMA

            "The @fusion__field directive specifies which source schema provides a field in a composite type and what execution behavior it has."
            directive @fusion__field(
              "Indicates that this field is only partially provided and must be combined with `provides`."
              partial: Boolean! = false
              "A selection set of fields this field provides in the composite schema."
              provides: fusion__FieldSelectionSet
              "The name of the source schema that originally provided this field."
              schema: fusion__Schema!
              "Indicates that the source field was declared as external before connector preprocessing."
              sourceExternal: Boolean! = false
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on FIELD_DEFINITION

            "The @fusion__gateway_field directive marks a field that is implemented by the gateway itself rather than resolved from an underlying source schema, such as the global object identification node field."
            directive @fusion__gateway_field on FIELD_DEFINITION

            "The @fusion__implements directive specifies on which source schema an interface is implemented by an object or interface type."
            directive @fusion__implements(
              "The name of the interface type."
              interface: String!
              "The name of the source schema on which the annotated type implements the specified interface."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE

            "The @fusion__inaccessible directive is used to prevent specific type system members from being accessible through the client-facing composite schema, even if they are accessible in the underlying source schemas."
            directive @fusion__inaccessible on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | INTERFACE
              | UNION
              | ENUM
              | ENUM_VALUE
              | INPUT_OBJECT
              | INPUT_FIELD_DEFINITION

            "The @fusion__inputField directive specifies which source schema provides an input field in a composite input type."
            directive @fusion__inputField(
              "The name of the source schema that originally provided this input field."
              schema: fusion__Schema!
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on ARGUMENT_DEFINITION | INPUT_FIELD_DEFINITION

            "The @fusion__interfaceObject directive specifies the source schemas that expose an interface as an @interfaceObject stand-in, so values of the interface produced by those schemas are opaque."
            directive @fusion__interfaceObject(
              "The name of the source schema that exposes this interface as an @interfaceObject stand-in."
              schema: fusion__Schema!
            ) repeatable on INTERFACE

            "The @fusion__listSize directive specifies list size metadata for each source schema."
            directive @fusion__listSize(
              "The assumed size of the list as defined in the source schema."
              assumedSize: Int
              "The single slicing argument requirement of the list as defined in the source schema."
              requireOneSlicingArgument: Boolean
              "The name of the source schema that defined the list size metadata."
              schema: fusion__Schema!
              "The sized fields of the list as defined in the source schema."
              sizedFields: [String!]
              "The slicing argument default value of the list as defined in the source schema."
              slicingArgumentDefaultValue: Int
              "The slicing arguments of the list as defined in the source schema."
              slicingArguments: [String!]
            ) repeatable on FIELD_DEFINITION

            "The @fusion__lookup directive specifies how the distributed executor can resolve data for an entity type from a source schema by a stable key."
            directive @fusion__lookup(
              "The GraphQL field definition in the source schema that can be used to look up the entity."
              field: fusion__FieldDefinition!
              "Is the lookup meant as an entry point or just to provide more data."
              internal: Boolean! = false
              "A selection set on the annotated entity type that describes the stable key for the lookup."
              key: fusion__FieldSelectionSet!
              "The map describes how the key values are resolved from the annotated entity type."
              map: [fusion__FieldSelectionMap!]!
              "The path to the lookup field relative to the Query type."
              path: fusion__FieldSelectionPath
              "The name of the source schema where the annotated entity type can be looked up from."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__policy directive carries the merged policy requirement of a type system member. The authenticated, scopes and policies parts are independent and all must be satisfied."
            directive @fusion__policy(
              "Whether the member requires an authenticated user."
              authenticated: Boolean! = false
              "The alternative policy groups, of which one must be fully satisfied. Each group is a set of policy names that must all pass."
              policies: [[String!]!]
              "The alternative scope groups, of which one must be fully granted. Each group is a set of scopes that must all be present."
              scopes: [[String!]!]
            ) on SCALAR | OBJECT | FIELD_DEFINITION | INTERFACE | ENUM

            "The @fusion__requires directive specifies if a field has requirements on a source schema."
            directive @fusion__requires(
              "The GraphQL field definition in the source schema that this field depends on."
              field: fusion__FieldDefinition!
              "The map describes how the argument values for the source schema are resolved from the arguments of the field exposed in the client-facing composite schema and from required data relative to the current type."
              map: [fusion__FieldSelectionMap]!
              "A selection set on the annotated field that describes its requirements."
              requirements: fusion__FieldSelectionSet
              "The name of the source schema where this field has requirements to data on other source schemas."
              schema: fusion__Schema!
            ) repeatable on FIELD_DEFINITION

            "The @fusion__schema_metadata directive is used to provide additional metadata for a source schema."
            directive @fusion__schema_metadata(
              allowNonResolvableInterfaceObjects: Boolean
              kind: String
              "The name of the source schema."
              name: String!
            ) on ENUM_VALUE

            "The @fusion__type directive specifies which source schemas provide parts of a composite type."
            directive @fusion__type(
              "The name of the source schema that originally provided part of the annotated type."
              schema: fusion__Schema!
            ) repeatable on SCALAR | OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT

            "The @fusion__unionMember directive specifies which source schema provides a member type of a union."
            directive @fusion__unionMember(
              "The name of the member type."
              member: String!
              "The name of the source schema that provides the specified member type."
              schema: fusion__Schema!
            ) repeatable on UNION

            """);
    }

    private void AssertOverriddenFusionSchema(string schema)
    {
        schema.MatchInlineSnapshot(
            """
            schema
              @fusion__execution(
                nodeResolution: GATEWAY
                shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
              ) {
              query: Query
            }

            type Query @fusion__type(schema: REVIEWS) {
              field: String! @fusion__field(schema: REVIEWS)
            }

            enum fusion__CaseBudgetExceededBehavior {
              EVALUATE_PER_REQUEST
              OVERESTIMATE
            }

            enum fusion__NodeResolution {
              GATEWAY
              SOURCE_SCHEMA
            }

            "The fusion__Schema enum is a generated type used within an execution schema document to refer to a source schema in a type-safe manner."
            enum fusion__Schema {
              REVIEWS @fusion__schema_metadata(name: "reviews")
            }

            enum fusion__ShareableFieldRuntimeTypeRouting {
              SOURCE_LOCAL
              COMMON_RUNTIME_TYPES
            }

            "The fusion__FieldDefinition scalar is used to represent a GraphQL field definition specified in the GraphQL spec."
            scalar fusion__FieldDefinition

            "The fusion__FieldSelectionMap scalar is used to represent the FieldSelectionMap type specified in the GraphQL Federation Spec."
            scalar fusion__FieldSelectionMap

            "The fusion__FieldSelectionPath scalar is used to represent a path of field names relative to the Query type."
            scalar fusion__FieldSelectionPath

            "The fusion__FieldSelectionSet scalar is used to represent a GraphQL selection set. To simplify the syntax, the outermost selection set is not wrapped in curly braces."
            scalar fusion__FieldSelectionSet

            "The @fusion__context directive specifies that the values of a type set a named context in a source schema."
            directive @fusion__context(
              "The name of the context."
              name: String!
              "The name of the source schema in which the type sets the context."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__cost directive specifies cost metadata for each source schema."
            directive @fusion__cost(
              "The name of the source schema that defined the cost metadata."
              schema: fusion__Schema!
              "The weight defined in the source schema."
              weight: String!
            ) repeatable on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | ENUM
              | INPUT_FIELD_DEFINITION

            directive @fusion__cost_options(
              caseBudget: Int
              caseBudgetExceededBehavior: fusion__CaseBudgetExceededBehavior
              costPlanCacheSize: Int
              defaultListSize: Int
              enforceCostLimits: Boolean
              maxFieldCost: Float
              maxResponseSize: Float
              maxTypeCost: Float
              skipAnalyzer: Boolean
            ) on SCHEMA

            "The @fusion__enumValue directive specifies which source schema provides an enum value."
            directive @fusion__enumValue(
              "The name of the source schema that provides the specified enum value."
              schema: fusion__Schema!
            ) repeatable on ENUM_VALUE

            directive @fusion__eventStream(
              broker: String
              cursorArgument: String
              cursorField: String
              message: fusion__FieldSelectionSet!
              schema: fusion__Schema!
              topics: [String!]
            ) on FIELD_DEFINITION

            directive @fusion__execution(
              nodeResolution: fusion__NodeResolution! = GATEWAY
              shareableFieldRuntimeTypeRouting: fusion__ShareableFieldRuntimeTypeRouting! = SOURCE_LOCAL
            ) on SCHEMA

            "The @fusion__field directive specifies which source schema provides a field in a composite type and what execution behavior it has."
            directive @fusion__field(
              "Indicates that this field is only partially provided and must be combined with `provides`."
              partial: Boolean! = false
              "A selection set of fields this field provides in the composite schema."
              provides: fusion__FieldSelectionSet
              "The name of the source schema that originally provided this field."
              schema: fusion__Schema!
              "Indicates that the source field was declared as external before connector preprocessing."
              sourceExternal: Boolean! = false
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on FIELD_DEFINITION

            "The @fusion__gateway_field directive marks a field that is implemented by the gateway itself rather than resolved from an underlying source schema, such as the global object identification node field."
            directive @fusion__gateway_field on FIELD_DEFINITION

            "The @fusion__implements directive specifies on which source schema an interface is implemented by an object or interface type."
            directive @fusion__implements(
              "The name of the interface type."
              interface: String!
              "The name of the source schema on which the annotated type implements the specified interface."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE

            "The @fusion__inaccessible directive is used to prevent specific type system members from being accessible through the client-facing composite schema, even if they are accessible in the underlying source schemas."
            directive @fusion__inaccessible on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | INTERFACE
              | UNION
              | ENUM
              | ENUM_VALUE
              | INPUT_OBJECT
              | INPUT_FIELD_DEFINITION

            "The @fusion__inputField directive specifies which source schema provides an input field in a composite input type."
            directive @fusion__inputField(
              "The name of the source schema that originally provided this input field."
              schema: fusion__Schema!
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on ARGUMENT_DEFINITION | INPUT_FIELD_DEFINITION

            "The @fusion__interfaceObject directive specifies the source schemas that expose an interface as an @interfaceObject stand-in, so values of the interface produced by those schemas are opaque."
            directive @fusion__interfaceObject(
              "The name of the source schema that exposes this interface as an @interfaceObject stand-in."
              schema: fusion__Schema!
            ) repeatable on INTERFACE

            "The @fusion__listSize directive specifies list size metadata for each source schema."
            directive @fusion__listSize(
              "The assumed size of the list as defined in the source schema."
              assumedSize: Int
              "The single slicing argument requirement of the list as defined in the source schema."
              requireOneSlicingArgument: Boolean
              "The name of the source schema that defined the list size metadata."
              schema: fusion__Schema!
              "The sized fields of the list as defined in the source schema."
              sizedFields: [String!]
              "The slicing argument default value of the list as defined in the source schema."
              slicingArgumentDefaultValue: Int
              "The slicing arguments of the list as defined in the source schema."
              slicingArguments: [String!]
            ) repeatable on FIELD_DEFINITION

            "The @fusion__lookup directive specifies how the distributed executor can resolve data for an entity type from a source schema by a stable key."
            directive @fusion__lookup(
              "The GraphQL field definition in the source schema that can be used to look up the entity."
              field: fusion__FieldDefinition!
              "Is the lookup meant as an entry point or just to provide more data."
              internal: Boolean! = false
              "A selection set on the annotated entity type that describes the stable key for the lookup."
              key: fusion__FieldSelectionSet!
              "The map describes how the key values are resolved from the annotated entity type."
              map: [fusion__FieldSelectionMap!]!
              "The path to the lookup field relative to the Query type."
              path: fusion__FieldSelectionPath
              "The name of the source schema where the annotated entity type can be looked up from."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__policy directive carries the merged policy requirement of a type system member. The authenticated, scopes and policies parts are independent and all must be satisfied."
            directive @fusion__policy(
              "Whether the member requires an authenticated user."
              authenticated: Boolean! = false
              "The alternative policy groups, of which one must be fully satisfied. Each group is a set of policy names that must all pass."
              policies: [[String!]!]
              "The alternative scope groups, of which one must be fully granted. Each group is a set of scopes that must all be present."
              scopes: [[String!]!]
            ) on SCALAR | OBJECT | FIELD_DEFINITION | INTERFACE | ENUM

            "The @fusion__requires directive specifies if a field has requirements on a source schema."
            directive @fusion__requires(
              "The GraphQL field definition in the source schema that this field depends on."
              field: fusion__FieldDefinition!
              "The map describes how the argument values for the source schema are resolved from the arguments of the field exposed in the client-facing composite schema and from required data relative to the current type."
              map: [fusion__FieldSelectionMap]!
              "A selection set on the annotated field that describes its requirements."
              requirements: fusion__FieldSelectionSet
              "The name of the source schema where this field has requirements to data on other source schemas."
              schema: fusion__Schema!
            ) repeatable on FIELD_DEFINITION

            "The @fusion__schema_metadata directive is used to provide additional metadata for a source schema."
            directive @fusion__schema_metadata(
              allowNonResolvableInterfaceObjects: Boolean
              kind: String
              "The name of the source schema."
              name: String!
            ) on ENUM_VALUE

            "The @fusion__type directive specifies which source schemas provide parts of a composite type."
            directive @fusion__type(
              "The name of the source schema that originally provided part of the annotated type."
              schema: fusion__Schema!
            ) repeatable on SCALAR | OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT

            "The @fusion__unionMember directive specifies which source schema provides a member type of a union."
            directive @fusion__unionMember(
              "The name of the member type."
              member: String!
              "The name of the source schema that provides the specified member type."
              schema: fusion__Schema!
            ) repeatable on UNION

            """);
    }

    private static async Task<string> GetFarInRegistryWithLegacyArchiveSchemaAsync(MemoryStream capturedStream)
    {
        using var archive = FusionArchive.Open(capturedStream);

        var schema = await GetFusionSchemaAsync(archive);

        await AssertEmbeddedLegacyArchiveAsync(archive);

        return schema;
    }

    private static async Task<string> GetMigratedLegacyArchiveSchemaAsync(MemoryStream capturedStream)
    {
        using var archive = FusionArchive.Open(capturedStream);

        var schema = await GetFusionSchemaAsync(archive);

        var sourceSchemaNames = await archive.GetSourceSchemaNamesAsync();
        var names = sourceSchemaNames.ToArray();
        Assert.Equal(
            new[] { SourceSchemaReviews, SourceSchema }.OrderBy(x => x),
            names.OrderBy(x => x));

        var products = await archive.TryGetSourceSchemaConfigurationAsync(SourceSchema);
        Assert.NotNull(products);
        Assert.Equal(
            """{"name":"products"}""",
            JsonSerializer.Serialize(products.Settings.RootElement));

        var reviews = await archive.TryGetSourceSchemaConfigurationAsync(SourceSchemaReviews);
        Assert.NotNull(reviews);
        Assert.Equal(
            """{"version":"1.0.0","name":"reviews"}""",
            JsonSerializer.Serialize(reviews.Settings.RootElement));

        await AssertEmbeddedLegacyArchiveAsync(archive);

        return schema;
    }

    private static async Task<string> GetOverriddenLegacyArchiveSchemaAsync(MemoryStream capturedStream)
    {
        using var archive = FusionArchive.Open(capturedStream);

        var schema = await GetFusionSchemaAsync(archive);

        var sourceSchemaNames = await archive.GetSourceSchemaNamesAsync();
        var names = sourceSchemaNames.ToArray();
        Assert.Equal(new[] { SourceSchemaReviews }, names);

        var reviews = await archive.TryGetSourceSchemaConfigurationAsync(SourceSchemaReviews);
        Assert.NotNull(reviews);
        Assert.Equal(
            """{"name":"reviews"}""",
            JsonSerializer.Serialize(reviews.Settings.RootElement));

        await AssertEmbeddedLegacyArchiveAsync(archive);

        return schema;
    }

    private static async Task AssertEmbeddedLegacyArchiveAsync(FusionArchive archive)
    {
        await using var stream = await archive.TryGetLegacyArchiveFileAsync();
        Assert.NotNull(stream);
        await using var package = FusionGraphPackage.Open(stream, FileAccess.Read);
        var configs = await package.GetSubgraphConfigurationsAsync();
        Assert.Equal(
            new[] { SourceSchemaReviews },
            configs.Select(c => c.Name).ToArray());
    }

    private void AssertComposedFusionSchema(string schema)
    {
        schema.MatchInlineSnapshot(
            """
            schema
              @fusion__execution(
                nodeResolution: GATEWAY
                shareableFieldRuntimeTypeRouting: SOURCE_LOCAL
              ) {
              query: Query
            }

            type Query @fusion__type(schema: PRODUCTS) @fusion__type(schema: REVIEWS) {
              cachedField: String
                @cacheControl(maxAge: 60, scope: PUBLIC)
                @fusion__field(schema: REVIEWS)
              field: String! @fusion__field(schema: PRODUCTS)
              node(id: ID! @fusion__inputField(schema: REVIEWS)): Node
                @fusion__field(schema: REVIEWS)
              tag1Field: String @fusion__field(schema: REVIEWS)
              tag2Field: String @fusion__field(schema: REVIEWS)
            }

            type Review implements Node
              @fusion__type(schema: REVIEWS)
              @fusion__implements(schema: REVIEWS, interface: "Node") {
              body: String @fusion__field(schema: REVIEWS)
              id: ID! @fusion__field(schema: REVIEWS)
            }

            interface Node @fusion__type(schema: REVIEWS) {
              id: ID! @fusion__field(schema: REVIEWS)
            }

            enum CacheControlScope @fusion__type(schema: REVIEWS) {
              "The value to cache is not tied to a single user."
              PUBLIC @fusion__enumValue(schema: REVIEWS)
              "The value to cache is specific to a single user."
              PRIVATE @fusion__enumValue(schema: REVIEWS)
            }

            enum fusion__CaseBudgetExceededBehavior {
              EVALUATE_PER_REQUEST
              OVERESTIMATE
            }

            enum fusion__NodeResolution {
              GATEWAY
              SOURCE_SCHEMA
            }

            "The fusion__Schema enum is a generated type used within an execution schema document to refer to a source schema in a type-safe manner."
            enum fusion__Schema {
              PRODUCTS @fusion__schema_metadata(name: "products")
              REVIEWS @fusion__schema_metadata(name: "reviews")
            }

            enum fusion__ShareableFieldRuntimeTypeRouting {
              SOURCE_LOCAL
              COMMON_RUNTIME_TYPES
            }

            "The fusion__FieldDefinition scalar is used to represent a GraphQL field definition specified in the GraphQL spec."
            scalar fusion__FieldDefinition

            "The fusion__FieldSelectionMap scalar is used to represent the FieldSelectionMap type specified in the GraphQL Federation Spec."
            scalar fusion__FieldSelectionMap

            "The fusion__FieldSelectionPath scalar is used to represent a path of field names relative to the Query type."
            scalar fusion__FieldSelectionPath

            "The fusion__FieldSelectionSet scalar is used to represent a GraphQL selection set. To simplify the syntax, the outermost selection set is not wrapped in curly braces."
            scalar fusion__FieldSelectionSet

            directive @cacheControl(
              inheritMaxAge: Boolean
              maxAge: Int
              scope: CacheControlScope
              sharedMaxAge: Int
              vary: [String]
            ) on OBJECT | FIELD_DEFINITION | INTERFACE | UNION

            "The @fusion__context directive specifies that the values of a type set a named context in a source schema."
            directive @fusion__context(
              "The name of the context."
              name: String!
              "The name of the source schema in which the type sets the context."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__cost directive specifies cost metadata for each source schema."
            directive @fusion__cost(
              "The name of the source schema that defined the cost metadata."
              schema: fusion__Schema!
              "The weight defined in the source schema."
              weight: String!
            ) repeatable on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | ENUM
              | INPUT_FIELD_DEFINITION

            directive @fusion__cost_options(
              caseBudget: Int
              caseBudgetExceededBehavior: fusion__CaseBudgetExceededBehavior
              costPlanCacheSize: Int
              defaultListSize: Int
              enforceCostLimits: Boolean
              maxFieldCost: Float
              maxResponseSize: Float
              maxTypeCost: Float
              skipAnalyzer: Boolean
            ) on SCHEMA

            "The @fusion__enumValue directive specifies which source schema provides an enum value."
            directive @fusion__enumValue(
              "The name of the source schema that provides the specified enum value."
              schema: fusion__Schema!
            ) repeatable on ENUM_VALUE

            directive @fusion__eventStream(
              broker: String
              cursorArgument: String
              cursorField: String
              message: fusion__FieldSelectionSet!
              schema: fusion__Schema!
              topics: [String!]
            ) on FIELD_DEFINITION

            directive @fusion__execution(
              nodeResolution: fusion__NodeResolution! = GATEWAY
              shareableFieldRuntimeTypeRouting: fusion__ShareableFieldRuntimeTypeRouting! = SOURCE_LOCAL
            ) on SCHEMA

            "The @fusion__field directive specifies which source schema provides a field in a composite type and what execution behavior it has."
            directive @fusion__field(
              "Indicates that this field is only partially provided and must be combined with `provides`."
              partial: Boolean! = false
              "A selection set of fields this field provides in the composite schema."
              provides: fusion__FieldSelectionSet
              "The name of the source schema that originally provided this field."
              schema: fusion__Schema!
              "Indicates that the source field was declared as external before connector preprocessing."
              sourceExternal: Boolean! = false
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on FIELD_DEFINITION

            "The @fusion__gateway_field directive marks a field that is implemented by the gateway itself rather than resolved from an underlying source schema, such as the global object identification node field."
            directive @fusion__gateway_field on FIELD_DEFINITION

            "The @fusion__implements directive specifies on which source schema an interface is implemented by an object or interface type."
            directive @fusion__implements(
              "The name of the interface type."
              interface: String!
              "The name of the source schema on which the annotated type implements the specified interface."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE

            "The @fusion__inaccessible directive is used to prevent specific type system members from being accessible through the client-facing composite schema, even if they are accessible in the underlying source schemas."
            directive @fusion__inaccessible on
              | SCALAR
              | OBJECT
              | FIELD_DEFINITION
              | ARGUMENT_DEFINITION
              | INTERFACE
              | UNION
              | ENUM
              | ENUM_VALUE
              | INPUT_OBJECT
              | INPUT_FIELD_DEFINITION

            "The @fusion__inputField directive specifies which source schema provides an input field in a composite input type."
            directive @fusion__inputField(
              "The name of the source schema that originally provided this input field."
              schema: fusion__Schema!
              "The field type in the source schema if it differs in nullability or structure."
              sourceType: String
            ) repeatable on ARGUMENT_DEFINITION | INPUT_FIELD_DEFINITION

            "The @fusion__interfaceObject directive specifies the source schemas that expose an interface as an @interfaceObject stand-in, so values of the interface produced by those schemas are opaque."
            directive @fusion__interfaceObject(
              "The name of the source schema that exposes this interface as an @interfaceObject stand-in."
              schema: fusion__Schema!
            ) repeatable on INTERFACE

            "The @fusion__listSize directive specifies list size metadata for each source schema."
            directive @fusion__listSize(
              "The assumed size of the list as defined in the source schema."
              assumedSize: Int
              "The single slicing argument requirement of the list as defined in the source schema."
              requireOneSlicingArgument: Boolean
              "The name of the source schema that defined the list size metadata."
              schema: fusion__Schema!
              "The sized fields of the list as defined in the source schema."
              sizedFields: [String!]
              "The slicing argument default value of the list as defined in the source schema."
              slicingArgumentDefaultValue: Int
              "The slicing arguments of the list as defined in the source schema."
              slicingArguments: [String!]
            ) repeatable on FIELD_DEFINITION

            "The @fusion__lookup directive specifies how the distributed executor can resolve data for an entity type from a source schema by a stable key."
            directive @fusion__lookup(
              "The GraphQL field definition in the source schema that can be used to look up the entity."
              field: fusion__FieldDefinition!
              "Is the lookup meant as an entry point or just to provide more data."
              internal: Boolean! = false
              "A selection set on the annotated entity type that describes the stable key for the lookup."
              key: fusion__FieldSelectionSet!
              "The map describes how the key values are resolved from the annotated entity type."
              map: [fusion__FieldSelectionMap!]!
              "The path to the lookup field relative to the Query type."
              path: fusion__FieldSelectionPath
              "The name of the source schema where the annotated entity type can be looked up from."
              schema: fusion__Schema!
            ) repeatable on OBJECT | INTERFACE | UNION

            "The @fusion__policy directive carries the merged policy requirement of a type system member. The authenticated, scopes and policies parts are independent and all must be satisfied."
            directive @fusion__policy(
              "Whether the member requires an authenticated user."
              authenticated: Boolean! = false
              "The alternative policy groups, of which one must be fully satisfied. Each group is a set of policy names that must all pass."
              policies: [[String!]!]
              "The alternative scope groups, of which one must be fully granted. Each group is a set of scopes that must all be present."
              scopes: [[String!]!]
            ) on SCALAR | OBJECT | FIELD_DEFINITION | INTERFACE | ENUM

            "The @fusion__requires directive specifies if a field has requirements on a source schema."
            directive @fusion__requires(
              "The GraphQL field definition in the source schema that this field depends on."
              field: fusion__FieldDefinition!
              "The map describes how the argument values for the source schema are resolved from the arguments of the field exposed in the client-facing composite schema and from required data relative to the current type."
              map: [fusion__FieldSelectionMap]!
              "A selection set on the annotated field that describes its requirements."
              requirements: fusion__FieldSelectionSet
              "The name of the source schema where this field has requirements to data on other source schemas."
              schema: fusion__Schema!
            ) repeatable on FIELD_DEFINITION

            "The @fusion__schema_metadata directive is used to provide additional metadata for a source schema."
            directive @fusion__schema_metadata(
              allowNonResolvableInterfaceObjects: Boolean
              kind: String
              "The name of the source schema."
              name: String!
            ) on ENUM_VALUE

            "The @fusion__type directive specifies which source schemas provide parts of a composite type."
            directive @fusion__type(
              "The name of the source schema that originally provided part of the annotated type."
              schema: fusion__Schema!
            ) repeatable on SCALAR | OBJECT | INTERFACE | UNION | ENUM | INPUT_OBJECT

            "The @fusion__unionMember directive specifies which source schema provides a member type of a union."
            directive @fusion__unionMember(
              "The name of the member type."
              member: String!
              "The name of the source schema that provides the specified member type."
              schema: fusion__Schema!
            ) repeatable on UNION

            """);
    }

    [Fact]
    public async Task RequestApiNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.Archive, CreateRequestDeploymentSlotApiNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            API 'api-1' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RequestStageNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.Archive, CreateRequestDeploymentSlotStageNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            Stage 'dev' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RequestApiNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.SourceSchemaFile, CreateRequestDeploymentSlotApiNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            API 'api-1' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RequestStageNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.SourceSchemaFile, CreateRequestDeploymentSlotStageNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            Stage 'dev' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RequestApiNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.SourceSchema, CreateRequestDeploymentSlotApiNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            API 'api-1' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task RequestStageNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteRequestNotFoundError(
            PublishInput.SourceSchema, CreateRequestDeploymentSlotStageNotFoundError());
        result.StdErr.MatchInlineSnapshot(
            """
            Stage 'dev' was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ClaimRequestNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteClaimNotFoundError(PublishInput.Archive);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ClaimRequestNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteClaimNotFoundError(PublishInput.SourceSchemaFile);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ClaimRequestNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteClaimNotFoundError(PublishInput.SourceSchema);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ValidationRequestNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteValidationNotFoundError(PublishInput.Archive);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ValidationRequestNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteValidationNotFoundError(PublishInput.SourceSchemaFile);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ValidationRequestNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteValidationNotFoundError(PublishInput.SourceSchema);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task UploadRequestNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteUploadNotFoundError(PublishInput.Archive);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task UploadRequestNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteUploadNotFoundError(PublishInput.SourceSchemaFile);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task UploadRequestNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteUploadNotFoundError(PublishInput.SourceSchema);
        result.StdErr.MatchInlineSnapshot(
            """
            Fusion configuration request was not found.
            This may mean the entity does not exist, or that you do not have permission to view it.
            If you are targeting a dedicated or self-hosted instance, make sure you supply the correct '--cloud-url'. Currently targeting 'https://api.chillicream.com'.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ReleaseRequestNotFound_WithArchive_ReturnsError()
    {
        var result = await ExecuteReleaseNotFoundError(PublishInput.Archive);
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Fusion configuration request was not found.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ReleaseRequestNotFound_WithSourceSchemaFile_ReturnsError()
    {
        var result = await ExecuteReleaseNotFoundError(PublishInput.SourceSchemaFile);
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Fusion configuration request was not found.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ReleaseRequestNotFound_WithSourceSchema_ReturnsError()
    {
        var result = await ExecuteReleaseNotFoundError(PublishInput.SourceSchema);
        result.StdErr.MatchInlineSnapshot(
            """
            Encountered the following errors while trying to release the deployment slot after an error during the publishing process:
            Encountered an unexpected exception while trying to release the deployment slot after an error during the publishing process:
            Fusion configuration request was not found.
            This is the error that caused the publishing process to fail in the first place:
            There was an unexpected error: Something unexpected happened.
            """);
        Assert.Equal(1, result.ExitCode);
    }

    private async Task<CommandResult> ExecuteRequestNotFoundError(
        PublishInput input,
        IBeginFusionConfigurationPublish_BeginFusionConfigurationPublish_Errors error)
    {
        SetupPublishInput(input);
        SetupRequestDeploymentSlotMutation(
            waitForApproval: false,
            sourceSchemaVersions: input is PublishInput.SourceSchema ? SourceSchemaVersions : null,
            errors: error);

        return await ExecutePublishCommand(input);
    }

    private async Task<CommandResult> ExecuteClaimNotFoundError(PublishInput input)
    {
        SetupPublishInput(input);
        SetupRequestDeploymentSlotMutation(
            sourceSchemaVersions: input is PublishInput.SourceSchema ? SourceSchemaVersions : null);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation(CreateClaimDeploymentSlotRequestNotFoundError());
        SetupReleaseDeploymentSlotMutation();

        return await ExecutePublishCommand(input);
    }

    private async Task<CommandResult> ExecuteValidationNotFoundError(PublishInput input)
    {
        SetupPublishInput(input);
        SetupRequestDeploymentSlotMutation(
            sourceSchemaVersions: input is PublishInput.SourceSchema ? SourceSchemaVersions : null);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        if (input is not PublishInput.Archive)
        {
            SetupFusionConfigurationDownload();
            SetupStageCompositionSettings();
        }
        SetupFusionConfigurationValidationMutation(CreateValidationRequestNotFoundError());
        SetupReleaseDeploymentSlotMutation();

        return await ExecutePublishCommand(input);
    }

    private async Task<CommandResult> ExecuteUploadNotFoundError(PublishInput input)
    {
        SetupPublishInput(input);
        SetupRequestDeploymentSlotMutation(
            sourceSchemaVersions: input is PublishInput.SourceSchema ? SourceSchemaVersions : null);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutation();
        if (input is not PublishInput.Archive)
        {
            SetupFusionConfigurationDownload();
            SetupStageCompositionSettings();
        }
        SetupFusionConfigurationValidationMutation();
        SetupFusionConfigurationValidationSubscription();
        SetupFusionConfigurationUploadMutation(CreateUploadRequestNotFoundError());
        SetupReleaseDeploymentSlotMutation();

        return await ExecutePublishCommand(input);
    }

    private async Task<CommandResult> ExecuteReleaseNotFoundError(PublishInput input)
    {
        SetupPublishInput(input);
        SetupRequestDeploymentSlotMutation(
            sourceSchemaVersions: input is PublishInput.SourceSchema ? SourceSchemaVersions : null);
        SetupRequestDeploymentSlotSubscription();
        SetupClaimDeploymentSlotMutationException();
        SetupReleaseDeploymentSlotMutation(CreateReleaseDeploymentSlotRequestNotFoundError());

        return await ExecutePublishCommand(input);
    }

    private void SetupPublishInput(PublishInput input)
    {
        if (input is PublishInput.Archive)
        {
            SetupArchiveFile();
        }
        else if (input is PublishInput.SourceSchemaFile)
        {
            SetupSourceSchemaFile();
        }
        else
        {
            SetupSourceSchemaDownload();
        }
    }

    private Task<CommandResult> ExecutePublishCommand(PublishInput input)
    {
        var inputOption = input switch
        {
            PublishInput.Archive => "--archive",
            PublishInput.SourceSchemaFile => "--source-schema-file",
            _ => "--source-schema"
        };
        var inputValue = input switch
        {
            PublishInput.Archive => ArchiveFile,
            PublishInput.SourceSchemaFile => SourceSchemaFile,
            _ => SourceSchema
        };

        return ExecuteCommandAsync(
            "fusion", "publish", "--api-id", ApiId, "--stage", Stage, "--tag", Tag, inputOption, inputValue);
    }

    private enum PublishInput
    {
        Archive,
        SourceSchemaFile,
        SourceSchema
    }

    #region Theory Data

    public static TheoryData<
        IBeginFusionConfigurationPublish_BeginFusionConfigurationPublish_Errors,
        string> GetRequestDeploymentSlotErrors() => new()
    {
        { CreateRequestDeploymentSlotUnauthorizedError(), "Unauthorized." },
        { CreateRequestDeploymentSlotSubgraphInvalidError(), "Subgraph is invalid." },
        { CreateRequestDeploymentSlotInvalidStateTransitionError(), "Invalid processing state transition." },
        { CreateRequestDeploymentSlotInvalidSourceMetadataError(), "Invalid source metadata input." }
    };

    public static TheoryData<
        IStartFusionConfigurationPublish_StartFusionConfigurationComposition_Errors,
        string> GetClaimDeploymentSlotErrors() => new()
    {
        { CreateClaimDeploymentSlotUnauthorizedError(), "Unauthorized." },
        { CreateClaimDeploymentSlotInvalidStateTransitionError(), "Invalid processing state transition." }
    };

    public static TheoryData<
        IValidateFusionConfigurationPublish_ValidateFusionConfigurationComposition_Errors,
        string> GetValidationErrors() => new()
    {
        { CreateValidationUnauthorizedError(), "Unauthorized." },
        { CreateValidationInvalidStateTransitionError(), "Invalid processing state transition." }
    };

    public static TheoryData<
        ICommitFusionConfigurationPublish_CommitFusionConfigurationPublish_Errors,
        string> GetUploadErrors() => new()
    {
        { CreateUploadUnauthorizedError(), "Unauthorized." },
        { CreateUploadInvalidStateTransitionError(), "Invalid processing state transition." }
    };

    public static TheoryData<
        ICancelFusionConfigurationPublish_CancelFusionConfigurationComposition_Errors,
        string> GetReleaseDeploymentSlotErrors() => new()
    {
        { CreateReleaseDeploymentSlotUnauthorizedError(), "Unauthorized." },
        { CreateReleaseDeploymentSlotInvalidStateTransitionError(), "Invalid processing state transition." }
    };

    #endregion
}
