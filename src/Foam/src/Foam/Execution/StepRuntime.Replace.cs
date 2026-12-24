using System.Collections.Immutable;

namespace Foam;

public sealed partial class StepRuntime
{
    private readonly ImmutableArray<StepReplacement> _replacements = [];

    /// <summary>
    /// Creates a runtime that runs functions instead of the steps they replace. The step that is passed to an
    /// executor runs itself. Every step it calls can be replaced.
    /// </summary>
    /// <param name="replacement">The first replacement.</param>
    /// <param name="more">Further replacements. The first one that matches a call runs.</param>
    /// <exception cref="ArgumentNullException">A replacement is null.</exception>
    public StepRuntime(StepReplacement replacement, params StepReplacement[] more)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        ArgumentNullException.ThrowIfNull(more);
        foreach (var item in more)
        {
            ArgumentNullException.ThrowIfNull(item, nameof(more));
        }

        _replacements = [replacement, .. more];
    }

    // The one lookup of compiled methods, walks and InvokeAsync. The caller is the composition that makes the call,
    // or null. The number is 0 for a call without one.
    internal bool TryReplaceAsync<T, TStep>(
        TStep step,
        Type? caller,
        int call,
        StepContext context,
        out ValueTask<Result<T>> result)
        where TStep : IStep<T>
    {
        if (!_replacements.IsEmpty && step is not IUnobservedStep)
        {
            var stepType = GetStepType<T, TStep>(step);
            foreach (var replacement in _replacements)
            {
                if (replacement.Matches(stepType, caller, call) && replacement is IStepReplacement<T> typed)
                {
                    result = typed.RunAsync(step, context);
                    return true;
                }
            }
        }

        result = default;
        return false;
    }
}
