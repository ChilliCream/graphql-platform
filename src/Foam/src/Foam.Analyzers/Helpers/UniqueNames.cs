namespace Foam.Analyzers.Helpers;

/// <summary>
/// Hands out each name once. A name that is taken gets the next free number.
/// </summary>
internal sealed class UniqueNames(ISet<string> reserved)
{
    private readonly HashSet<string> _taken = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, int> _numbers = [with(StringComparer.Ordinal)];

    /// <summary>
    /// The names handed out so far, without the reserved ones.
    /// </summary>
    public ISet<string> Taken => _taken;

    public string Take(string name)
    {
        if (TryTake(name))
        {
            return name;
        }

        // The last number is kept: probing from the start would be quadratic in a large composition.
        var number = _numbers.TryGetValue(name, out var last) ? last : 1;
        string candidate;
        do
        {
            number++;
            candidate = FormattableString.Invariant($"{name}{number}");
        } while (!TryTake(candidate));

        _numbers[name] = number;
        return candidate;
    }

    private bool TryTake(string name) => !reserved.Contains(name) && _taken.Add(name);
}
