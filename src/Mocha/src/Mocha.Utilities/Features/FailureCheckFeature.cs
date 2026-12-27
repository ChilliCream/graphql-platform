namespace Mocha.Features;

internal sealed class FailureCheckFeature
{
    private readonly List<Func<object, bool>> _checks = [];

    public void Add<TResponse>(Func<TResponse, bool> isFailure)
        where TResponse : notnull
        => _checks.Add(response => response is TResponse typed && isFailure(typed));

    public bool IsFailure(object? response)
    {
        if (response is null)
        {
            return false;
        }

        foreach (var check in _checks)
        {
            if (check(response))
            {
                return true;
            }
        }

        return false;
    }
}
