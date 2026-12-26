namespace Transactions;

internal sealed class Lease(ProjectStore store) : IDisposable
{
    private Project? _pending;

    public Project? Find(int id)
    {
        store.Trace.Add("find");
        return _pending?.Id == id ? _pending : store.Find(id);
    }

    public void Stage(Project project)
    {
        store.Trace.Add("stage");
        _pending = project;
    }

    public bool Commit()
    {
        store.Trace.Add("commit");
        if (store.RejectCommit)
        {
            return false;
        }
        if (_pending is { } project)
        {
            store.Save(project);
            _pending = null;
        }
        return true;
    }

    public void Dispose()
    {
        _pending = null;
        store.Trace.Add("release");
    }
}
