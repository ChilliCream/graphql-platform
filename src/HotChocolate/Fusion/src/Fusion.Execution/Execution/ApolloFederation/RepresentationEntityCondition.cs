namespace HotChocolate.Fusion.Execution.ApolloFederation;

/// <summary>
/// Describes when one requirement of an entity-level representation node applies to an entity
/// and when its value can be read.
/// </summary>
/// <param name="PathTypeCondition">
/// The type an entity must have for the requirement to apply, or <c>null</c> when it applies
/// to every entity.
/// </param>
/// <param name="MapTypeCondition">
/// The type an entity must have for the requirement value to be readable, or <c>null</c> when
/// it is readable from every entity.
/// </param>
internal readonly record struct RepresentationEntityCondition(
    string? PathTypeCondition,
    string? MapTypeCondition);
