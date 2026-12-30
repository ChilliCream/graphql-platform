using System.Collections.Immutable;
using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// Holds diagnostic properties in ordinal key order for value equality.
/// </summary>
internal readonly record struct DiagnosticProperties
{
    private static readonly ImmutableDictionary<string, string?> s_defaults = ImmutableDictionary<string, string?>
        .Empty.Add("foam.step", "")
        .Add("foam.input", "")
        .Add("foam.fact", "")
        .Add("foam.candidates", "")
        .Add("foam.fix", "");

    private readonly EquatableArray<(string Key, string? Value)> _entries;

    public DiagnosticProperties(IEnumerable<KeyValuePair<string, string?>> entries)
        => _entries = new(
            entries
                .ToImmutableDictionary(StringComparer.Ordinal)
                .OrderBy(static entry => entry.Key, StringComparer.Ordinal)
                .Select(static entry => (entry.Key, entry.Value)));

    public DiagnosticProperties WithComposition(string owner)
        => new(
            _entries
                .Where(static entry => entry.Key != "foam.composition")
                .Select(static entry => new KeyValuePair<string, string?>(entry.Key, entry.Value))
                .Append(new("foam.composition", owner)));

    public bool Rejects(string reason) => _entries.Contains(("foam.planNodeRejection", reason));

    public ImmutableDictionary<string, string?> ToRoslyn(string id)
        => s_defaults
            .SetItems(_entries.Select(static entry => new KeyValuePair<string, string?>(entry.Key, entry.Value)))
            .SetItem("foam.docs", DiagnosticDocs.PagePath(id));
}
