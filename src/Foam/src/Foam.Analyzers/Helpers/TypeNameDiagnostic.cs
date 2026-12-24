using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Helpers;

internal static class TypeNameDiagnostic
{
    public const string Inaccessible = "inaccessible generated type";
    public const string FileLocal = "file-local computed type";
    public const string Anonymous = "anonymous computed value";
    public const string Dynamic = "dynamic computed value";

    public static bool IsRejection(string? reason) => reason is FileLocal or Anonymous or Dynamic or Inaccessible;

    public static string Reason(ITypeSymbol type)
        => type switch
        {
            { IsAnonymousType: true } => Anonymous,
            { TypeKind: TypeKind.Dynamic } => Dynamic,
            _ => FileLocal
        };

    public static FoamDiagnosticBuilder Build(Location location, string step, string reason, string? name)
    {
        var diagnostic = FoamDiagnosticBuilder.Create(Errors.TypeCannotBeNamed, location).Step(step);
        return reason switch
        {
            Inaccessible => diagnostic
                .What($"Generated code cannot expose the inaccessible type '{name}' used in '{step}'.")
                .Guide(
                    "Make the type accessible to generated code: use a public type for a public step, or an internal type for an internal step."),
            Anonymous => diagnostic
                .What($"Generated code cannot name the anonymous type used in '{step}'.")
                .Guide("Use a named type or tuple for the computed value."),
            Dynamic => diagnostic
                .What($"Generated code cannot use 'dynamic' for the value in '{step}'.")
                .Guide("Use a static type for the value."),
            _ => diagnostic
                .What($"Generated code cannot name the file-local type '{name}' used in '{step}'.")
                .Guide("Use a named type visible outside this file.")
        };
    }
}
