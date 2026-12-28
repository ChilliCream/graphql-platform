namespace Foam.AspNetCore;

internal sealed record UnmappedEndpointErrors(string? Endpoint, Type[] Errors)
{
    public string DisplayName => Endpoint ?? FoamAspNetCoreResources.UnmappedEndpointErrors_DisplayName_Unnamed;
}
