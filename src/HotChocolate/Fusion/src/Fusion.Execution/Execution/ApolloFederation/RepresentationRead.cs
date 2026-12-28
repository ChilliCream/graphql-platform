namespace HotChocolate.Fusion.Execution.ApolloFederation;

internal readonly record struct RepresentationRead(
    int PathId,
    string? EntityType,
    string? ParentType,
    string? ValueType,
    bool SkipOnNull);
