using System.Diagnostics.CodeAnalysis;

namespace Foam.AspNetCore.AotTests;

internal sealed record Slug(string Value) : IParsable<Slug>
{
    static Slug IParsable<Slug>.Parse(string value, IFormatProvider? provider) => new("slug-" + value);

    static bool IParsable<Slug>.TryParse(
        [NotNullWhen(true)] string? value,
        IFormatProvider? provider,
        [MaybeNullWhen(false)] out Slug result)
    {
        result = new("slug-" + value);
        return value is not null;
    }
}
