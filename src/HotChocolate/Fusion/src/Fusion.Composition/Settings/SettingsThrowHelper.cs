namespace HotChocolate.Fusion;

internal static class SettingsThrowHelper
{
    public static InvalidOperationException ReservedBatchEntryName(string name)
        => new($"'{name}' cannot be used as an entry name in a batch settings file.");

    public static InvalidOperationException DuplicateSettingsEntry(string name)
        => new($"The settings entry '{name}' is defined more than once.");

    public static InvalidOperationException BatchEntryMustBeObject(string name)
        => new($"The settings entry '{name}' must be an object.");

    public static InvalidOperationException SchemaLevelOptionInBatchEntry(string name, string entry)
        => new($"'{name}' is a schema-level option and cannot be set in the settings entry '{entry}'.");
}
