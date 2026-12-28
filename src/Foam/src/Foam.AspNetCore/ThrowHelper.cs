namespace Foam.AspNetCore;

internal static class ThrowHelper
{
    public static InvalidOperationException UnmappedErrors(UnmappedEndpointErrors[] missing)
    {
        const string code = "FOAM931";
        var what =
            missing.Length == 1
                ? FoamAspNetCoreResources.ThrowHelper_UnmappedErrors_WhatSingle
                : FoamAspNetCoreResources.ThrowHelper_UnmappedErrors_WhatMultiple;
        var found = string.Join(
            ' ',
            missing.Select(static endpoint =>
                string.Format(
                    FoamAspNetCoreResources.ThrowHelper_UnmappedErrors_Found,
                    endpoint.DisplayName,
                    FormatErrors(endpoint.Errors))
            ));
        var error = DiagnosticTypeName.Format(missing[0].Errors[0], static _ => false);
        var fix = string.Format(FoamAspNetCoreResources.ThrowHelper_UnmappedErrors_Fix, error);
        var exception = new InvalidOperationException(
            FoamMessage.Format($"[{code}] {what}", found, fix, null, DiagnosticDocs.MessageTail(code)))
        {
            HelpLink = DiagnosticDocs.HelpLink(code)
        };
        exception.Data["foam.code"] = code;
        exception.Data["foam.docs"] = DiagnosticDocs.PagePath(code);
        return exception;
    }

    private static string FormatErrors(Type[] errors)
    {
        var names = errors.Select(static error => $"'{DiagnosticTypeName.Format(error)}'").ToArray();
        return names.Length == 1
            ? names[0]
            : string.Format(
                FoamAspNetCoreResources.ThrowHelper_FormatErrors_ListWithLast,
                string.Join(", ", names[..^1]),
                names[^1]);
    }
}
