using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>HttpMethod</c> enum lists the HTTP methods a connector can use for a request.
/// </summary>
internal sealed class HttpMethodMutableEnumTypeDefinition : MutableEnumTypeDefinition
{
    public HttpMethodMutableEnumTypeDefinition() : base(WellKnownTypeNames.HttpMethod)
    {
        Values.Add(new MutableEnumValue("GET"));
        Values.Add(new MutableEnumValue("POST"));
        Values.Add(new MutableEnumValue("PUT"));
        Values.Add(new MutableEnumValue("PATCH"));
        Values.Add(new MutableEnumValue("DELETE"));
    }
}
