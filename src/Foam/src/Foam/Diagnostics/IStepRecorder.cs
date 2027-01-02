using System.ComponentModel;

namespace Foam;

/// <summary>
/// A <see cref="StepListener"/> that also receives the steps it observes, with their inputs. For Foam.Testing.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IStepRecorder
{
    /// <summary>
    /// Receives the called step before <see cref="StepListener.Execute"/> starts to observe it.
    /// </summary>
    /// <param name="step">The called step.</param>
    void Record(IStep step);
}
