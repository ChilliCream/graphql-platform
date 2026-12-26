namespace Foam;

internal sealed class StartupStepLists
{
    private readonly List<Action<ServiceCheck>> _lists = [];

    public IReadOnlyList<Action<ServiceCheck>> Lists => _lists;

    public void Add(Action<ServiceCheck> list)
    {
        if (!_lists.Contains(list))
        {
            _lists.Add(list);
        }
    }
}
