namespace Foam.AspNetCore;

internal sealed record UnmappedEndpointErrors(string Endpoint, Type[] Errors);
