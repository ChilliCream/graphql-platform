using System.ComponentModel;

namespace Foam;

/// <summary>
/// Identifies a runnable step for the <see cref="Flow.Ok{T,TKind}(IRunnable{T,TKind})"/> overload.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IRunnable<T, TKind>;
