using System.Collections.Immutable;

namespace Foam;

public sealed partial class StepRuntime
{
    // Set for the function of a replacement: InvokeAsync then runs a step of this type itself. Otherwise a function
    // that invokes the step it replaces would call itself until the process ends.
    private readonly Type? _replacedStep;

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

        Handlers = new([], [replacement, .. more]);
    }

    /// <summary>
    /// Creates a runtime with listeners and replacements. A listener of a replaced call sees the called step and the
    /// outcome of the replacement.
    /// </summary>
    /// <param name="listeners">The listeners, the first one outermost.</param>
    /// <param name="replacements">The replacements. The first one that matches a call runs.</param>
    /// <exception cref="ArgumentNullException">An argument or one of its entries is null.</exception>
    public StepRuntime(IEnumerable<StepListener> listeners, IEnumerable<StepReplacement> replacements)
    {
        ArgumentNullException.ThrowIfNull(listeners);
        ArgumentNullException.ThrowIfNull(replacements);

        ImmutableArray<StepListener> observing = [.. listeners];
        foreach (var listener in observing)
        {
            ArgumentNullException.ThrowIfNull(listener, nameof(listeners));
        }

        ImmutableArray<StepReplacement> replacing = [.. replacements];
        foreach (var replacement in replacing)
        {
            ArgumentNullException.ThrowIfNull(replacement, nameof(replacements));
        }

        if (!observing.IsEmpty || !replacing.IsEmpty)
        {
            Handlers = new(observing, replacing);
        }
    }

    internal StepRuntime(StepHandlers handlers, Type replacedStep)
    {
        Handlers = handlers;
        _replacedStep = replacedStep;
    }

    // Null without listeners and replacements: the calls of such a runtime pay only for this check.
    internal StepHandlers? Handlers { get; }

    internal bool RunsOriginal(object step) => _replacedStep == step.GetType();
}
