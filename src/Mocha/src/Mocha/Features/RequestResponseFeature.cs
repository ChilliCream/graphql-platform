namespace Mocha;

internal sealed class RequestResponseFeature(object response)
{
    public object Response { get; } = response;

    // All savepoint middleware for this response shares one check result.
    public bool? IsFailure { get; set; }
}
