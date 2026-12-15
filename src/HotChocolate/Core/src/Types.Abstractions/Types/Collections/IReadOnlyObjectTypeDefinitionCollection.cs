namespace HotChocolate.Types;

/// <summary>
/// Represents a read-only collection of object type definitions.
/// </summary>
public interface IReadOnlyObjectTypeDefinitionCollection : IReadOnlyList<IObjectTypeDefinition>
{
    /// <summary>
    /// Determines whether the collection contains an object type definition with the specified name.
    /// </summary>
    /// <param name="name">
    /// The name of the object type definition.
    /// </param>
    /// <returns>
    /// <c>true</c>, if the collection contains an object type definition with the specified name;
    /// otherwise, <c>false</c>.
    /// </returns>
    bool ContainsName(string name);
}
