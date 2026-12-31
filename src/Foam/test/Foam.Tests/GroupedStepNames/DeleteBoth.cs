namespace Foam.Tests.GroupedStepNames;

[Step]
internal sealed partial record DeleteBoth
{
    private IStep<int> Execute() => Clients.Write.Delete().Then(_ => Apis.Write.Delete());
}
