using System.Collections.Immutable;

namespace HotChocolate.Fusion.Policies;

internal sealed class TestAuthenticationSchemeLookup(params string[] schemeNames) : IAuthenticationSchemeLookup
{
    private readonly ImmutableArray<string> _schemeNames = [.. schemeNames];

    public ImmutableDictionary<string, string> Challenges { get; init; } = [];

    public ValueTask<ImmutableArray<string>> GetSchemeNamesAsync(CancellationToken cancellationToken)
        => new(_schemeNames);

    public ValueTask<string?> GetChallengeAsync(string schemeName, CancellationToken cancellationToken)
        => new(Challenges.GetValueOrDefault(schemeName));
}
