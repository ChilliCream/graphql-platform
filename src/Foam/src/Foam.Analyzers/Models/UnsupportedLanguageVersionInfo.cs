using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The error of a project whose language version is too old, and the factory classes its imports need.
/// </summary>
internal sealed record UnsupportedLanguageVersionInfo(
    DiagnosticInfo Issue,
    EquatableArray<(string Namespace, string Name)> Factories);
