namespace Foam.TestingFixtures;

[Step, Requires<AuditScope>]
public sealed partial record WriteAudit(string Text)
{
    private string Execute() => $"audit: {Text}";
}
