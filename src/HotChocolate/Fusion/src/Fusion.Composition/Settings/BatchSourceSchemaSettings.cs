using System.Text.Json;

namespace HotChocolate.Fusion;

/// <summary>
/// Describes the batch form of a source schema settings file. A batch file holds named entries,
/// each shaped like a single source schema settings file, next to the shared top-level
/// <c>extensions</c> and <c>environments</c> and the schema-level options of the source schema
/// the file belongs to.
/// </summary>
internal static class BatchSourceSchemaSettings
{
    public const string ExtensionsPropertyName = "extensions";
    public const string EnvironmentsPropertyName = "environments";
    public const string NamePropertyName = "name";
    public const string TransportsPropertyName = "transports";
    public const string ConfigPropertyName = "config";
    public const string VersionPropertyName = "version";
    public const string ParserPropertyName = "parser";
    public const string PreprocessorPropertyName = "preprocessor";
    public const string SatisfiabilityPropertyName = "satisfiability";

    /// <summary>
    /// Determines whether the settings document is a batch. A document with a top-level string
    /// <c>name</c> is a single source schema settings file. A document without any top-level
    /// property that could name an entry is no batch either, so a single source schema settings
    /// file with a missing <c>name</c> keeps being reported as such.
    /// </summary>
    public static bool IsBatch(JsonElement settings)
    {
        if (settings.ValueKind is not JsonValueKind.Object)
        {
            return false;
        }

        if (settings.TryGetProperty(NamePropertyName, out var name)
            && name.ValueKind is JsonValueKind.String)
        {
            return false;
        }

        foreach (var property in settings.EnumerateObject())
        {
            if (!IsReservedName(property.Name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Determines whether the property of a batch document is shared by all entries instead of
    /// naming an entry.
    /// </summary>
    public static bool IsSharedProperty(string propertyName)
        => propertyName is ExtensionsPropertyName or EnvironmentsPropertyName;

    /// <summary>
    /// Determines whether the name is a composition option of the source schema the batch file
    /// belongs to instead of the name of an entry.
    /// </summary>
    public static bool IsSchemaLevelOption(string name)
        => name is VersionPropertyName
            or ParserPropertyName
            or PreprocessorPropertyName
            or SatisfiabilityPropertyName;

    /// <summary>
    /// Determines whether the name cannot be used as the name of a batch entry.
    /// </summary>
    public static bool IsReservedName(string name)
        => name is ExtensionsPropertyName
            or EnvironmentsPropertyName
            or NamePropertyName
            or TransportsPropertyName
            or ConfigPropertyName
            || IsSchemaLevelOption(name);
}
