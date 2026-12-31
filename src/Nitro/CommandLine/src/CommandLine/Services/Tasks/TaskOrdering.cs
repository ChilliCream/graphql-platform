namespace ChilliCream.Nitro.CommandLine.Services.Tasks;

/// <summary>
/// The sort order applied by <see cref="ITaskStore.QueryTasksAsync"/>.
/// </summary>
internal enum TaskOrdering
{
    /// <summary>
    /// Priority ascending, then <c>created_at</c> ascending, then <c>id</c> ascending. The
    /// default for list and search.
    /// </summary>
    PriorityCreatedId,

    /// <summary>
    /// <c>updated_at</c> ascending, then <c>id</c> ascending. Used by stale.
    /// </summary>
    UpdatedAtAscending,

    /// <summary>
    /// Priority 0 or 1 first, then <c>created_at</c> ascending, then <c>id</c> ascending.
    /// Used by ready.
    /// </summary>
    ReadyPick
}
