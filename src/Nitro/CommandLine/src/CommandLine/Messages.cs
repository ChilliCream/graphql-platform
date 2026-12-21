using System.Globalization;
using ChilliCream.Nitro.Client;
using ChilliCream.Nitro.CommandLine.Commands.Clients.Options;

namespace ChilliCream.Nitro.CommandLine;

internal static class Messages
{
    public static string InvalidArchive(string message)
        => "The server received an invalid archive. "
            + "This indicates a bug in the tooling. "
            + "Please notify ChilliCream. "
            + "Error received: "
            + message;

    public static string UnexpectedMutationError()
        => "Unexpected mutation error.";

    public static string UnexpectedMutationError(IError error)
        => $"Unexpected mutation error: {error.Message}";

    public static string DuplicateName(string name, string entity)
        => $"The name '{name.EscapeMarkup()}' is already in use by another {entity}.";

    public static string SchemaFileDoesNotExist(string path) => $"Schema file '{path}' does not exist.";

    public static string RouterContextFileDoesNotExist(string path)
        => $"Router context file '{path}' does not exist.";

    public static string SchemaSettingsFileDoesNotExist(string path) => $"Schema settings file '{path}' does not exist.";

    public static string SourceSchemaSettingsNameInvalid(string path)
        => $"Source schema settings file '{path}' must specify a non-empty string 'name'.";

    public static string SourceSchemaUrlInvalid()
        => $"The value for '{OptionalSourceSchemaUrlListOption.OptionName}' must be an absolute HTTP URL without user information or a fragment.";

    public static string TransportUrlInvalid(string optionName)
        => $"The value for '{optionName}' must be an absolute HTTP URL without user information or a fragment, "
            + "or reference an environment variable such as '{{API_URL}}'.";

    public static string SourceSchemaSettingsFileNotAnObject(string path)
        => $"Source schema settings file '{path}' does not contain a JSON object. "
            + $"Remove it or write to a different path with '{OptionalSettingsFileOption.OptionName}'.";

    public static string SourceSchemaUrlSettingsCountMismatch()
        => $"The options '{OptionalSourceSchemaUrlListOption.OptionName}' and "
            + $"'{OptionalSourceSchemaSettingsFileListOption.OptionName}' must be specified the same number of times.";

    public static string SourceSchemaTransportFailed(string sourceSchemaName)
        => $"Failed to connect to source schema '{sourceSchemaName}' while downloading its schema.";

    public static string DuplicateSourceSchemaName(string sourceSchemaName)
        => $"Source schema '{sourceSchemaName}' was specified more than once.";

    public static string WatchedSourceSchemaNameChanged()
        => "A source schema settings 'name' cannot change during watch mode.";

    public static string SchemaExtensionsFileCannotBeUsedAsSchemaFile(string path)
        => $"Schema extensions file '{path}' cannot be used as a source schema file. Provide the base schema file instead.";

    public static string ArchiveFileDoesNotExist(string path) => $"Archive file '{path}' does not exist.";

    public static string SourceSchemaDoesNotExistInArchive(string sourceSchemaName, string archiveFile)
        => $"Source schema '{sourceSchemaName}' does not exist in the Fusion archive '{archiveFile}'.";

    public static string LegacyArchiveFileDoesNotExist(string path) => $"Legacy archive file '{path}' does not exist.";

    public static string FailedToOpenLegacyArchive(string filePath, string detail)
        => $"Failed to open legacy v1 archive '{filePath}': {detail}";

    public static string FailedToDownloadCompositionSettings(string stageName, string? detail = null)
        => detail is null
            ? $"Failed to download the composition settings from stage '{stageName}'."
            : $"Failed to download the composition settings from stage '{stageName}': {detail}";

    public static string LegacyArchiveRequiredForFgpStage(string stageName)
        => $"Stage '{stageName.EscapeMarkup()}' currently has a Fusion v1 archive but no '{OptionalLegacyFusionArchiveFileOption.OptionName}' was provided. "
            + "The server-stored Fusion v1 archive may be outdated and cannot be used as the composition base. "
            + $"Please provide a local Fusion v1 archive via '{OptionalLegacyFusionArchiveFileOption.OptionName}'.";

    public static string LegacyArchiveCorrupt(string filePath, string detail)
        => $"Legacy v1 archive '{filePath}' is corrupt or malformed: {detail}";

    public static string LegacyArchiveSchemaExtensionsNotSupported(string sourceSchemaName)
        => $"Legacy archive source schema '{sourceSchemaName}' contains schema extensions which are not supported in .far archives.";

    public static string OperationsFileDoesNotExist(string path) => $"Operations file '{path}' does not exist.";

    public const string UnknownServerResponse =
        "Unknown server response. Consider updating the CLI.";

    public const string NoFusionRequestId =
        "No request ID was provided and no request ID was found in the cache. Please provide a request ID.";

    public const string ForcePushEnabled = "Force push is enabled.";

    public const string ForceUnpublishEnabled = "Force unpublish is enabled.";

    public static string ClientVersionProtected(
        string tag,
        IReadOnlyList<ClientUnpublishProtectionRuleKind> protectedBy)
    {
        var reasons = protectedBy.Count == 0
            ? "."
            : $": {string.Join(", ", protectedBy.Select(ProtectionReason))}.";

        return $"The client version '{tag.EscapeMarkup()}' you are trying to unpublish "
            + $"is marked as protected{reasons} "
            + $"Use '{ClientForceUnpublishOption.OptionName}' to unpublish it anyway.";
    }

    public static string ClientRecentTrafficProtectionNotEvaluable(
        string tag,
        TimeSpan clientTrafficRequiredWithin)
        => $"The client version '{tag.EscapeMarkup()}' you are trying to unpublish is protected "
            + "by a rule that checks that the version no longer receives traffic. The rule could "
            + $"not be evaluated for the required window of {FormatDuration(clientTrafficRequiredWithin)}. "
            + $"Use '{ClientForceUnpublishOption.OptionName}' to unpublish it anyway.";

    private static string ProtectionReason(ClientUnpublishProtectionRuleKind kind)
        => kind switch
        {
            ClientUnpublishProtectionRuleKind.MinAge
                => "it has not yet reached the minimum age",
            ClientUnpublishProtectionRuleKind.NewestVersions
                => "it is among the newest published versions",
            ClientUnpublishProtectionRuleKind.RecentTraffic
                => "it has received traffic recently",
            _ => "it is protected by a rule this CLI does not know about"
        };

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration.Ticks % TimeSpan.TicksPerDay == 0)
        {
            return Pluralize(duration.Ticks / TimeSpan.TicksPerDay, "day");
        }

        if (duration.Ticks % TimeSpan.TicksPerHour == 0)
        {
            return Pluralize(duration.Ticks / TimeSpan.TicksPerHour, "hour");
        }

        if (duration.Ticks % TimeSpan.TicksPerMinute == 0)
        {
            return Pluralize(duration.Ticks / TimeSpan.TicksPerMinute, "minute");
        }

        if (duration.Ticks % TimeSpan.TicksPerSecond == 0)
        {
            return Pluralize(duration.Ticks / TimeSpan.TicksPerSecond, "second");
        }

        return $"{duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)} seconds";
    }

    private static string Pluralize(long value, string unit)
        => value == 1 ? $"{value} {unit}" : $"{value} {unit}s";

    public const string Validating = "Validating...";

    public const string ValidationPassed = "Passed validation.";

    public const string ValidationFailed = "Failed validation.";

    public const string RequestReadyForProcessing =
        "Your request is ready for processing.";

    public const string RequestBeingProcessed =
        "Your request is being processed.";

    public const string WaitingForApproval =
        "Waiting for approval. Approve in Nitro to continue.";

    public const string RequestApproved =
        "Your request has been approved.";

    public const string SelfHostLatestVersionReminder =
        "If you are targeting a self-hosted instance, make sure it is running the latest version.";

    public static string QueuedAtPosition(int position)
        => $"Your request is queued at position {position}.";
}
