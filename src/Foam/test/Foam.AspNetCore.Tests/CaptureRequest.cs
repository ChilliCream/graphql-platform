namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct CaptureRequest
{
    private RequestState Execute(RequestState state, CancellationToken cancellationToken)
    {
        state.Token = cancellationToken;
        return state;
    }
}
