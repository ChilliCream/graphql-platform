using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The type of a step on which the code of the project calls <c>Assume</c>.
/// </summary>
/// <param name="Name">The name of the type, with the names of tuple elements.</param>
/// <param name="RuntimeName">The name that all types with the same signature share.</param>
/// <param name="ExternAliases">The aliases that both names use.</param>
internal sealed record AssumedStepInfo(string Name, string RuntimeName, EquatableArray<string> ExternAliases);
