namespace Foam.Analyzers.Tests;

internal static class DiagnosticMessages
{
    public static string Docs(string id)
        => $" See https://chillicream.com/docs/foam/diagnostics/{id.ToLowerInvariant()} or docs/diagnostics/{id.ToLowerInvariant()}.md in the Foam package.";

    public static string MissingCondition(string call, string fact, string input, string value)
        => $"'{call}' requires '{fact}' on input '{input}' with value '{value}'.";

    public static string ConditionSubject(Microsoft.CodeAnalysis.Diagnostic issue)
    {
        var message = issue.GetMessage();
        return issue.Id switch
        {
            "FOAM401" => message[..(message.IndexOf("'. ", message.IndexOf(" with value '", StringComparison.Ordinal), StringComparison.Ordinal) + 2)],
            "FOAM402" => message[..(message.IndexOf("'. ", message.IndexOf(" on '", StringComparison.Ordinal), StringComparison.Ordinal) + 2)],
            _ => message
        };
    }

    public static string MissingLease(string call, string step, string resourceNamespace)
        => $"'ReadLease' requires scoped resource 'Lease'. The region 'around {call}' supplies 'none'. "
            + $"Supply a 'Lease' inside '{step}.Execute' with 'Flow.Provide({call}, (global::{resourceNamespace}.Lease)resource)'. Replace 'resource' with the actual value. "
            + "Do not supply it only to a sibling branch." + Docs("FOAM502");
}
