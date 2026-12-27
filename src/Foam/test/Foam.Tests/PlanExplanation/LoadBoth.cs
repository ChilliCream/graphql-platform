namespace Foam.Tests.PlanExplanation;

[Step]
internal sealed partial record LoadBoth(int Id, bool FolderFirst)
{
    private IStep<int> Execute()
        => FolderFirst
            ? Folders.Steps.Load(Id).Then(a => Files.Steps.Load(a)).Then(b => Folders.Steps.Load(b))
            : Files.Steps.Load(Id).Then(a => Folders.Steps.Load(a));
}
