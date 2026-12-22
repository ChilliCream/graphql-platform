using System.Linq.Expressions;
using System.Reflection;

namespace HotChocolate.Data.Filters.Expressions;

/// <summary>
/// Rewrites an in-memory filter predicate so that it throws an
/// <see cref="OperationCanceledException"/> once its cancellation token is canceled.
/// </summary>
internal sealed class CancellationExpressionRewriter : ExpressionVisitor
{
    private static readonly MethodInfo s_ensureNotCanceled =
        typeof(CancellationExpressionRewriter).GetMethod(
            nameof(EnsureNotCanceled),
            BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly Expression _ensureNotCanceled;
    private int _lambdaCount;

    private CancellationExpressionRewriter(CancellationToken cancellationToken)
    {
        _ensureNotCanceled = Expression.Call(
            s_ensureNotCanceled,
            Expression.Constant(cancellationToken));
    }

    /// <summary>
    /// Returns a predicate that checks <paramref name="cancellationToken"/> for every element it
    /// is applied to, and in every element filter that contains a nested lambda, such as
    /// another list operation. A predicate without a nested lambda, or a token that cannot be
    /// canceled, leaves the predicate unchanged.
    /// </summary>
    public static Expression<Func<T, bool>> Rewrite<T>(
        Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            return predicate;
        }

        var rewriter = new CancellationExpressionRewriter(cancellationToken);
        var body = rewriter.Visit(predicate.Body);

        if (rewriter._lambdaCount == 0)
        {
            return predicate;
        }

        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(rewriter._ensureNotCanceled, body),
            predicate.Parameters);
    }

    protected override Expression VisitLambda<T>(Expression<T> node)
    {
        var lambdaCount = _lambdaCount;
        var body = Visit(node.Body);
        var hasNestedLambda = _lambdaCount > lambdaCount;
        _lambdaCount++;

        return hasNestedLambda && node.ReturnType == typeof(bool)
            ? Expression.Lambda<T>(Expression.AndAlso(_ensureNotCanceled, body), node.Parameters)
            : node.Update(body, node.Parameters);
    }

    private static bool EnsureNotCanceled(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return true;
    }
}
