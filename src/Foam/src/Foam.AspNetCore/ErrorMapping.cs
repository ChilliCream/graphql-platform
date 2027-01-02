using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Foam.AspNetCore;

internal sealed record ErrorMapping(
    object Level,
    Type ErrorType,
    Func<object, IResult> Map,
    Action<MethodInfo, EndpointBuilder>? PopulateMetadata);
