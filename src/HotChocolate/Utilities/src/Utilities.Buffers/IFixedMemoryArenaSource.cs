namespace HotChocolate.Buffers;

/// <summary>
/// An arena source that returns the same arena on every call. All documents of a result stream then
/// live in that one arena and can share its memory.
/// </summary>
internal interface IFixedMemoryArenaSource : IMemoryArenaSource;
