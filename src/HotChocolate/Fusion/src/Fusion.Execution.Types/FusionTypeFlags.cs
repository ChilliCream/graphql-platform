namespace HotChocolate.Fusion.Types;

/// <summary>
/// Defines classification flags for Fusion type definitions.
/// </summary>
[Flags]
internal enum FusionTypeFlags : byte
{
    /// <summary>
    /// No flags are set.
    /// </summary>
    None = 0,

    /// <summary>
    /// The type is shared across multiple source schemas.
    /// </summary>
    Shared = 1 << 0,

    /// <summary>
    /// The type has at least one lookup that resolves it independently.
    /// </summary>
    Entity = 1 << 1
}
