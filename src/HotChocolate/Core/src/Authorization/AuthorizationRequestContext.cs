using System.Collections.Immutable;

namespace HotChocolate.Authorization;

internal sealed class AuthorizationRequestContext
{
    public IAuthorizationHandler? Handler { get; set; }

    public ImmutableArray<AuthorizeDirective> Directives { get; set; } = [];
}
