namespace HotChocolate.Fusion.PreMergeValidationRules;

/// <summary>
/// Expands a field template into a fixed number of fields, so that a rule is checked against many
/// field groups in one test.
/// </summary>
internal static class RepeatedFields
{
    public const int Count = 12;

    public static IEnumerable<string> Names { get; } =
        Enumerable.Range(0, Count).Select(i => $"field{i}");

    public static string Expand(string template)
    {
        return string.Join('\n', Names.Select(name => template.Replace("FIELD", name)));
    }
}
