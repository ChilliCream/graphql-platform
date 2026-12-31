using Microsoft.CodeAnalysis;
using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Helpers;

internal static class TypeNameDiagnostic
{
    public const string Ambiguous = "ambiguous generated type";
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
            Ambiguous => diagnostic
                .What(string.Format(TypeNameDiagnostic_Build_WhatAmbiguousType, name, step))
                .Guide(TypeNameDiagnostic_Build_GuideAmbiguousType),
            Inaccessible => diagnostic
                .What(string.Format(TypeNameDiagnostic_Build_What, name, step))
                .Guide(TypeNameDiagnostic_Build_Guide),
            Anonymous => diagnostic
                .What(string.Format(TypeNameDiagnostic_Build_WhatAnonymousType, step))
                .Guide(TypeNameDiagnostic_Build_GuideAnonymousType),
            Dynamic => diagnostic
                .What(string.Format(TypeNameDiagnostic_Build_WhatDynamicType, step))
                .Guide(TypeNameDiagnostic_Build_GuideDynamicType),
            _ => diagnostic
                .What(string.Format(TypeNameDiagnostic_Build_WhatFileLocalType, name, step))
                .Guide(TypeNameDiagnostic_Build_GuideFileLocalType)
        };
    }
}
