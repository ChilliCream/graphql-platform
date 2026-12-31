using static Foam.Flow;

namespace Foam.Tests.Projects;

internal sealed record Project(int Id, string Name);

internal sealed record Missing(int Id);

internal sealed record Denied;

internal sealed record Conflict;

internal sealed class Writable;

internal sealed class Store : IServiceProvider
{
    public List<string> Log { get; } = [];

    public bool Deny { get; init; }

    public bool Conflict { get; init; }

    public Conflict ConflictPayload { get; } = new();

    public bool Suspend { get; init; }

    public bool ThrowOnRename { get; init; }

    public InvalidOperationException RenameFault { get; init; } = new("Rename failed.");

    public Action? AfterLookup { get; init; }

    public object? GetService(Type serviceType) => serviceType == typeof(Store) ? this : null;
}

[Step]
internal readonly partial record struct Lookup(int Id)
{
    private async ValueTask<Result<Project>> Execute(Store store, CancellationToken ct)
    {
        store.Log.Add("lookup");
        if (store.Suspend)
        {
            await Task.Yield();
        }
        ct.ThrowIfCancellationRequested();
        store.AfterLookup?.Invoke();
        return Id == 0 ? Error(new Missing(Id)) : Ok(new Project(Id, "Start"));
    }
}

internal static partial class Checks
{
    [Step]
    internal readonly partial record struct IsWritable([Proves<Writable>(When = true)] Project Project)
    {
        private bool Execute(Store store)
        {
            store.Log.Add("check");
            return !store.Deny;
        }
    }
}

[Step]
internal sealed partial record CanWrite([Ensures<Writable>] Project Project)
{
    private IStep<Unit> Execute()
        => Checks.IsWritable(Project).Then(isWritable => isWritable ? Ok() : Error(new Denied()));
}

internal static partial class Checks
{
    [Step]
    internal sealed partial record CanWrite([Ensures<Writable>] Project Project)
    {
        private IStep<Unit> Execute()
            => Checks.IsWritable(Project).Then(isWritable => isWritable ? Ok() : Error(new Denied()));
    }
}

internal static partial class Writes
{
    [Step]
    internal readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
    {
        private Result<Project> Execute(Store store)
        {
            store.Log.Add("rename");
            if (store.ThrowOnRename)
            {
                throw store.RenameFault;
            }
            return Ok(Project with { Name = Name });
        }
    }

    [Step]
    internal readonly partial record struct SaveChanges
    {
        private Result<Unit> Execute(Store store)
        {
            store.Log.Add("save");
            return store.Conflict ? Error(store.ConflictPayload) : Ok();
        }
    }
}

[Step]
internal readonly partial record struct Checked(int Id)
{
    private IStep<Project> Execute() => new Lookup(Id).Do(project => new CanWrite(project));
}

[Step]
internal sealed partial record RenameWithOperators(int Id, string Name)
{
    internal IStep<Project> BuildFluent() => Execute();

    private IStep<Project> Execute()
        => new Checked(Id).Then(project => Writes.Rename(project, Name)).Do(Writes.SaveChanges());
}

[Step]
internal sealed partial record RenameWithLinq(int Id, string Name)
{
    private IStep<Project> Execute()
        => from project in new Lookup(Id)
           where Checks.CanWrite(project)
           from renamed in Writes.Rename(project, Name)
           from _ in Writes.SaveChanges()
           select renamed;
}

[Step]
internal sealed partial record RenameWithMethods(int Id, string Name)
{
    private IStep<Project> Execute()
        => new Lookup(Id)
            .Do(project => new CanWrite(project))
            .Then(project => Writes.Rename(project, Name))
            .Do(Writes.SaveChanges());
}

[Step]
internal sealed partial record RenameWithGroupedLambda(int Id, string Name)
{
    private IStep<Project> Execute()
        => new Lookup(Id)
            .Do(project => Checks.CanWrite(project))
            .Then(project => Writes.Rename(project, Name))
            .Do(Writes.SaveChanges());
}

[Step]
internal sealed partial record Title(int Id)
{
    private IStep<string> Execute()
        => from project in new Lookup(Id).OrElse(failure =>
            failure switch
            {
                Missing m => Ok(new Project(m.Id, "Default")),
                _ => failure
            }
        )
           let title = project.Name
           select title;
}

[Step]
internal sealed partial record Direct(int Id)
{
    private Result<int> Execute() => Ok(Id);
}

[Step]
internal sealed partial record AsyncMessage(int Id)
{
    private async Task<Result<int>> Execute()
    {
        await Task.Yield();
        return Id == 0 ? Error(new Missing(Id)) : Ok(Id);
    }
}
