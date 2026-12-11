namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// A <c>@require</c> argument of an authored connected field.
/// </summary>
/// <param name="ArgumentName">
/// The name of the authored argument.
/// </param>
/// <param name="Map">
/// The field selection map of the <c>@require</c> directive on the argument.
/// </param>
internal sealed record ConnectorRequirement(string ArgumentName, string Map);
