using HotChocolate.Fusion.Types.Metadata;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Planning;

internal sealed record NodeLookupWorkItem(
    int NodeStepId,
    Lookup? Lookup,
    string ResponseName,
    IValueNode IdArgumentValue,
    SelectionSet SelectionSet) : WorkItem;
