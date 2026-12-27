using Foam.TestingFixtures;

namespace Foam.Testing.Tests;

[Step, Requires<AuditScope>]
internal sealed partial record SignAudit
{
    private string Execute() => "signed";
}
