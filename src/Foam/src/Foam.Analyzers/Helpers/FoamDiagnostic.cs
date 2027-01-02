using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// Applies the Foam property contract to immediate analyzer reports.
/// </summary>
internal static class FoamDiagnostic
{
    public static Diagnostic Create(DiagnosticDescriptor descriptor, Location location, params object[] arguments)
        => Diagnostic.Create(descriptor, location, default(DiagnosticProperties).ToRoslyn(descriptor.Id), arguments);
}
