using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The error of a project whose language version is too old, and the namespaces of its steps.
/// </summary>
internal sealed record UnsupportedLanguageVersionInfo(DiagnosticInfo Issue, EquatableArray<string> Namespaces);
