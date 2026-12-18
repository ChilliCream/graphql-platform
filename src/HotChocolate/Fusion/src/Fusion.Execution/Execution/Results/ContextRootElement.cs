using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// The element that sets a context name for a requirement.
/// </summary>
/// <param name="Name">
/// The name of the context.
/// </param>
/// <param name="Element">
/// The result element that sets the context.
/// </param>
/// <param name="ReadBindings">
/// The requirement reads bound at this context root.
/// </param>
/// <param name="ReadScope">
/// The response keys of <paramref name="ReadBindings"/>.
/// </param>
internal readonly record struct ContextRootElement(
    string Name,
    CompositeResultElement Element,
    SelectionSetNode? ReadBindings,
    RequirementReadScope? ReadScope);
