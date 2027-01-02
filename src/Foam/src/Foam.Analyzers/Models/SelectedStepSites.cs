using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Models;

/// <summary>
/// Lists the select keywords that flow analysis treated as step execution, relative to the authored method.
/// Final binding must agree even when the selection had no type before the factories were generated.
/// </summary>
internal static class SelectedStepSites
{
    private const string MemberName = "__FoamSelectedStepSites";

    public static string Write(IEnumerable<int> sites)
    {
        var offsets = string.Join(",", sites.Select(static site => site.ToString(CultureInfo.InvariantCulture)));
        return $"private const string {MemberName} = \"{offsets}\";";
    }

    public static HashSet<int> Read(INamedTypeSymbol owner, SyntaxTree plan)
        => owner
            .GetMembers(MemberName)
            .OfType<IFieldSymbol>()
            .FirstOrDefault(field => field.DeclaringSyntaxReferences.Any(reference => reference.SyntaxTree == plan))
            is { ConstantValue: string offsets }
            ? new(offsets.Split(',').Select(static offset => int.Parse(offset, CultureInfo.InvariantCulture)))
            : [];
}
