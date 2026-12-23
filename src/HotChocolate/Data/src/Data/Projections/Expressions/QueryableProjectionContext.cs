using System.Linq.Expressions;
using System.Reflection;
using HotChocolate.Resolvers;
using HotChocolate.Types;

namespace HotChocolate.Data.Projections.Expressions;

public class QueryableProjectionContext : ProjectionVisitorContext<Expression>
{
    public QueryableProjectionContext(
        IResolverContext context,
        IOutputType initialType,
        Type runtimeType,
        bool inMemory)
        : base(context, initialType, new QueryableProjectionScope(runtimeType, "_s1"))
    {
        InMemory = inMemory;
    }

    public bool InMemory { get; }

    /// <summary>
    /// Gets a value indicating whether the projection is executed by LINQ to Objects.
    /// </summary>
    internal bool IsLinqToObjects { get; init; }

    internal NullabilityInfoContext NullabilityInfoContext { get; } = new();
}
