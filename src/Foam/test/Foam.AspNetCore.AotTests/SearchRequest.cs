namespace Foam.AspNetCore.AotTests;

internal sealed class SearchRequest : SearchRequestBase
{
    public NestedCode<long>[] Tags { get; set; } = [];

    public NestedCode<short>? Sort { get; set; }
}
