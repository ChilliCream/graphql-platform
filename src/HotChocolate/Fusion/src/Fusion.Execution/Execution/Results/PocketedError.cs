using HotChocolate.Fusion.Execution.Nodes;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// An error of a fetch that is applied to a field once its parent object exists.
/// </summary>
/// <param name="Error">The error to apply.</param>
/// <param name="ResultSelectionSet">
/// The result selection set of the fetch that selected the field.
/// </param>
internal readonly record struct PocketedError(IError Error, ResultSelectionSet ResultSelectionSet);
