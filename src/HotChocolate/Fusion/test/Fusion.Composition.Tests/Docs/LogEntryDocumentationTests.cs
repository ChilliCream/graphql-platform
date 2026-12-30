using System.Reflection;
using HotChocolate.Fusion.Logging;

namespace HotChocolate.Fusion.Docs;

public sealed class LogEntryDocumentationTests
{
    internal static string[] CodesWithPendingDocs { get; } =
    [
        LogEntryCodes.BatchArgumentNotList,
        LogEntryCodes.BatchLookupMissing,
        LogEntryCodes.BatchMaxSizeInvalid,
        LogEntryCodes.BatchNotInConnectorSchema,
        LogEntryCodes.BatchResultNotList,
        LogEntryCodes.ConnectInvalidArgument,
        LogEntryCodes.ConnectInvalidConnector,
        LogEntryCodes.ConnectInvalidHttpMethod,
        LogEntryCodes.ConnectInvalidId,
        LogEntryCodes.ConnectInvalidMapping,
        LogEntryCodes.ConnectRouterContextCollision,
        LogEntryCodes.ConnectUnknownArgument,
        LogEntryCodes.ConnectVersionNotSupported,
        LogEntryCodes.ConnectorBatchArgumentsInvalid,
        LogEntryCodes.ConnectorBatchKeyMissing,
        LogEntryCodes.ConnectorDirectiveMisplaced,
        LogEntryCodes.ConnectorDirectiveRedefined,
        LogEntryCodes.ConnectorFieldNotProvided,
        LogEntryCodes.ConnectorFunctionNameReserved,
        LogEntryCodes.ConnectorHeaderInvalid,
        LogEntryCodes.ConnectorMapOnMutationRoot,
        LogEntryCodes.ConnectorOverrideFromConnectorSchema,
        LogEntryCodes.ConnectorParentKeyMissing,
        LogEntryCodes.ConnectorRouteNotAbsolute,
        LogEntryCodes.ConnectorSelectionProvidesFieldWithArguments,
        LogEntryCodes.ConnectorSelectionProvidesMutationField,
        LogEntryCodes.ConnectorSourceDuplicated,
        LogEntryCodes.ConnectorSourceNameConflict,
        LogEntryCodes.ConnectorSourceUnknown,
        LogEntryCodes.ConnectorSubscriptionNotSupported,
        LogEntryCodes.ConnectorTypeNameReserved,
        LogEntryCodes.ContextNameReserved,
        LogEntryCodes.MappingConstructNotAllowed,
        LogEntryCodes.MappingInvalidSyntax,
        LogEntryCodes.RouterContextFieldDeclaredTwice,
        LogEntryCodes.RouterContextFieldMultipleBindings,
        LogEntryCodes.RouterContextFieldUnbound,
        LogEntryCodes.RouterContextInvalidGraphQL,
        LogEntryCodes.RouterContextNestedRoot,
        LogEntryCodes.RouterContextPathInvalid,
        LogEntryCodes.RouterContextTypeClash,
        LogEntryCodes.RouterContextTypeShared
    ];

    [Fact]
    public void ConceptUrl_Should_BeMapped_When_CodeIsNotPending()
    {
        // arrange
        var codes = GetLogEntryCodes();

        // act
        var unmapped = codes
            .Where(code =>
            {
                var entry = new LogEntry { Code = code };
                return entry.ConceptUrl is null || entry.DocumentationUrl is null;
            })
            .Order(StringComparer.Ordinal)
            .ToArray();

        // assert
        Assert.Equal(CodesWithPendingDocs.Order(StringComparer.Ordinal), unmapped);
        Assert.Equal(
            codes.Length - CodesWithPendingDocs.Length,
            LogEntryDocumentation.ConceptPaths.Count);
    }

    [Fact]
    public void DocumentationUrl_Should_UseTheKebabCaseCode()
    {
        // arrange
        var entry = new LogEntry { Code = LogEntryCodes.InvalidFieldSharing };

        // act
        var url = entry.DocumentationUrl;

        // assert
        Assert.Equal(
            "https://chillicream.com/docs/fusion/composition-errors/invalid-field-sharing",
            url);
    }

    [Fact]
    public void ConceptUrl_Should_PointToAnExistingHeading_ForEveryLogEntryCode()
    {
        // arrange
        var paths = LogEntryDocumentation.ConceptPaths.Values.Distinct().ToArray();

        // act
        var unresolved = paths.Where(path => !Resolves(path)).ToArray();

        // assert
        Assert.Empty(unresolved);
    }

    [Fact]
    public void DocumentationUrl_Should_BeNull_When_CodeIsNotACompositionCode()
    {
        // arrange
        var entry = new LogEntry { Code = "HCV0026" };

        // act
        var urls = (entry.DocumentationUrl, entry.ConceptUrl);

        // assert
        Assert.Equal((null, null), urls);
    }

    private static string[] GetLogEntryCodes()
        => typeof(LogEntryCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToArray();

    private static bool Resolves(string path)
    {
        var parts = path.Split('#');
        var file = System.IO.Path.Combine(FusionDocs.Root, parts[0] + ".md");

        if (!File.Exists(file))
        {
            return false;
        }

        return parts.Length == 1
            || FusionDocs.GetHeadingAnchors(File.ReadAllText(file)).Contains(parts[1]);
    }
}
