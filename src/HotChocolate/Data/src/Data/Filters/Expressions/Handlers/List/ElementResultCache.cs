using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace HotChocolate.Data.Filters.Expressions;

/// <summary>
/// Remembers the result of an in-memory element filter for each element instance.
/// </summary>
internal sealed class ElementResultCache
{
    private const int MaxResults = 10_000;

    private static readonly MethodInfo s_getResult =
        typeof(ElementResultCache).GetMethod(nameof(GetResult))!;

    private static readonly MethodInfo s_setResult =
        typeof(ElementResultCache).GetMethod(nameof(SetResult))!;

    private int _count;

    private readonly ConcurrentDictionary<object, bool> _results =
        new(concurrencyLevel: 1, capacity: 31, ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Rewrites an element filter of a reference type that contains a nested lambda, such as
    /// another list operation, and reads nothing but its element, so that it is evaluated once
    /// per element instance. Any other element filter is returned unchanged.
    /// </summary>
    public static LambdaExpression Apply(LambdaExpression elementFilter)
    {
        var element = elementFilter.Parameters[0];

        if (element.Type.IsValueType || !ElementFilterInspector.CanReuseResults(elementFilter))
        {
            return elementFilter;
        }

        var cache = Expression.Constant(new ElementResultCache());
        var key = Expression.Convert(element, typeof(object));

        return Expression.Lambda(
            elementFilter.Type,
            Expression.Coalesce(
                Expression.Call(cache, s_getResult, key),
                Expression.Call(cache, s_setResult, key, elementFilter.Body)),
            elementFilter.Parameters);
    }

    /// <summary>
    /// Gets the result stored for <paramref name="element"/>, or <c>null</c> if there is none.
    /// </summary>
    public bool? GetResult(object? element)
        => element is not null && _results.TryGetValue(element, out var result) ? result : null;

    /// <summary>
    /// Stores <paramref name="result"/> for <paramref name="element"/> and returns it. A
    /// <c>null</c> element, or one that arrives once the cache is full, is not stored.
    /// </summary>
    public bool SetResult(object? element, bool result)
    {
        if (element is not null
            && _count < MaxResults
            && _results.TryAdd(element, result))
        {
            Interlocked.Increment(ref _count);
        }

        return result;
    }

    private sealed class ElementFilterInspector : ExpressionVisitor
    {
        private readonly HashSet<ParameterExpression> _declared;
        private bool _hasNestedLambda;
        private bool _readsOtherParameter;

        private ElementFilterInspector(LambdaExpression elementFilter)
        {
            _declared = [.. elementFilter.Parameters];
        }

        public static bool CanReuseResults(LambdaExpression elementFilter)
        {
            var inspector = new ElementFilterInspector(elementFilter);
            inspector.Visit(elementFilter.Body);

            return inspector._hasNestedLambda && !inspector._readsOtherParameter;
        }

        protected override Expression VisitLambda<T>(Expression<T> node)
        {
            _hasNestedLambda = true;
            _declared.UnionWith(node.Parameters);

            return base.VisitLambda(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            _readsOtherParameter |= !_declared.Contains(node);

            return node;
        }
    }
}
