namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record LoadBoth(int Id, bool FolderFirst)
{
    private IStep<int> Execute()
        => FolderFirst
            ? new Folders.Load(Id).Then(a => new Files.Load(a)).Then(b => new Folders.Load(b))
            : new Files.Load(Id).Then(a => new Folders.Load(a));
}
