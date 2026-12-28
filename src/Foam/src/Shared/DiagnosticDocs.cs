namespace Foam;

/// <summary>
/// Identifies the public and packaged documentation for a Foam diagnostic.
/// </summary>
internal static class DiagnosticDocs
{
    public const string BaseUrl = "https://chillicream.com/docs/foam/diagnostics/";

    public static string PagePath(string id) => $"docs/diagnostics/{id.ToLowerInvariant()}.md";

    public static string? HelpLink(string id) => Link(BaseUrl, id);

    public static string MessageTail(string id)
        => HelpLink(id) is { } link
            ? string.Format(DiagnosticResources.DiagnosticDocs_MessageTail_WebAndPackage, link, PagePath(id))
            : string.Format(DiagnosticResources.DiagnosticDocs_MessageTail_Package, PagePath(id));

    private static string? Link(string baseUrl, string id)
        => baseUrl.Length == 0 ? null : baseUrl + id.ToLowerInvariant();
}
