using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Analysis;

/// <summary>
/// The active region is lexical and never escapes its child computation.
/// </summary>
internal sealed record Region(
    Region? Parent,
    EquatableArray<string> Facts,
    EquatableArray<string> Resources,
    string? ScopeType = null,
    string? AmbiguousSupply = null)
{
    public bool Has(string fact)
    {
        for (var region = this; region is not null; region = region.Parent)
        {
            if (region.ScopeType == fact
                || region.Facts.Contains(fact)
                || region.Resources.Contains(fact))
            {
                return true;
            }
        }
        return false;
    }

    public bool Supplies(string resource)
    {
        for (var region = this; region is not null; region = region.Parent)
        {
            if (region.Resources.Contains(resource))
            {
                return true;
            }
        }
        return false;
    }
}
