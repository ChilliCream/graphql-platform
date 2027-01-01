using CookieCrumble.Formatters;

namespace CookieCrumble.Mocha;

/// <summary>The snapshot module for Mocha.Testing.</summary>
public sealed class CookieCrumbleMocha : SnapshotModule
{
    protected override IEnumerable<ISnapshotValueFormatter> CreateFormatters() => [];
}
