using Foam;
using Microsoft.AspNetCore.Http;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps minimal API endpoints whose handler returns a step. The endpoint runs the step and responds with its value.
/// </summary>
/// <remarks>
/// <para>
/// The step runs with the services of the request and with <see cref="HttpContext.RequestAborted"/>. Its value is
/// written like the value of any other handler: a string as text, an <see cref="IResult"/> by running it and
/// everything else as JSON. The response for <see cref="Unit"/> is 204 without a body.
/// </para>
/// <para>
/// When the step returns a declared error, the endpoint throws an <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public static partial class StepEndpointRouteBuilderExtensions
{
    internal const string TrimJustification =
        "Foam generates the endpoint parameter preservation list and verifies binding in Foam.AspNetCore.AotTests.";

    internal const string AotJustification =
        "The runtime factory uses expression interpretation without dynamic code. "
        + "Foam generates the parameter preservation list and verifies binding in Foam.AspNetCore.AotTests.";
}
