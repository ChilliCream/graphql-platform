using System.ComponentModel;

namespace Foam;

/// <summary>
/// A step that Foam builds to run other steps. Listeners are not asked about it.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IUnobservedStep;
