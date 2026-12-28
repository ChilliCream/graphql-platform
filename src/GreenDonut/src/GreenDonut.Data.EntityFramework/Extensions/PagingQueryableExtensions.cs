using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Linq.Expressions;
using System.Reflection;
using GreenDonut.Data.Cursors;
using GreenDonut.Data.Expressions;
using Microsoft.EntityFrameworkCore;
using static GreenDonut.Data.Expressions.ExpressionHelpers;

namespace GreenDonut.Data;

/// <summary>
/// Provides extension methods to page a queryable.
/// </summary>
public static class PagingQueryableExtensions
{
    private static readonly AsyncLocal<InterceptorHolder> s_interceptor = new();
    private static readonly ConcurrentDictionary<(Type, Type), Expression> s_countExpressionCache = new();

    /// <summary>
    /// Executes a query with paging and returns the selected page.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="T">
    /// The type of the items in the queryable.
    /// </typeparam>
    /// <returns>
    /// Returns a page of items.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static async ValueTask<Page<T>> ToPageAsync<T>(
        this IQueryable<T> source,
        PagingArguments arguments,
        CancellationToken cancellationToken = default)
        => await source
            .ToPageAsync(
                arguments,
                includeTotalCount: arguments.IncludeTotalCount,
                cancellationToken)
            .ConfigureAwait(false);

    /// <summary>
    /// Executes a query with paging and returns the selected page.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="includeTotalCount">
    /// If set to <c>true</c> the total count will be included in the result.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="T">
    /// The type of the items in the queryable.
    /// </typeparam>
    /// <returns>
    /// Returns a page of items.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static async ValueTask<Page<T>> ToPageAsync<T>(
        this IQueryable<T> source,
        PagingArguments arguments,
        bool includeTotalCount,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        source = QueryHelpers.EnsureOrderPropsAreSelected(source);
        Expression<Func<T, T>>? selector = null;
        var applySelectorAfterPaging = arguments.After is not null || arguments.Before is not null;

        if (applySelectorAfterPaging)
        {
            selector = QueryHelpers.ExtractCurrentSelector(source);

            if (selector is not null)
            {
                source = QueryHelpers.RemoveSelector(source);
            }
        }

        var keys = ParseDataSetKeys(source);

        if (keys.Length == 0)
        {
            throw new ArgumentException(
                "In order to use cursor pagination, you must specify at least one key using the 'OrderBy' method.",
                nameof(source));
        }

        if (arguments.Last is not null && arguments.First is not null)
        {
            throw new ArgumentException(
                "You can specify either 'first' or 'last', but not both as this can lead to unpredictable results.",
                nameof(arguments));
        }

        if (arguments.First is null && arguments.Last is null)
        {
            arguments = arguments with { First = 10 };
        }

        // if relative cursors are enabled and no cursor is provided
        // we must do an initial count of the dataset.
        if (arguments.EnableRelativeCursors
            && string.IsNullOrEmpty(arguments.After)
            && string.IsNullOrEmpty(arguments.Before))
        {
            includeTotalCount = true;
        }

        var originalQuery = source;
        var forward = arguments.Last is null;
        var requestedCount = forward ? arguments.First!.Value : arguments.Last!.Value;
        var offset = 0;
        int? totalCount = null;
        var usesRelativeCursors = false;
        Cursor? cursor = null;

        if (arguments.After is not null)
        {
            cursor = CursorParser.Parse(arguments.After, keys);
            var (whereExpr, cursorOffset) = BuildWhereExpression<T>(
                keys,
                cursor,
                true,
                arguments.NullOrdering);
            source = source.Where(whereExpr);
            offset = cursorOffset;

            if (!includeTotalCount)
            {
                totalCount ??= cursor.TotalCount;
            }

            // a relative cursor with an offset of 0 (a start or end cursor) skips no page,
            // so it can be combined with `before` like a regular cursor.
            if (cursor.IsRelative && cursor.Offset != 0)
            {
                usesRelativeCursors = true;
            }
        }

        if (arguments.Before is not null)
        {
            if (usesRelativeCursors)
            {
                throw new ArgumentException(
                    "You cannot use 'before' and 'after' with relative cursors at the same time.",
                    nameof(arguments));
            }

            cursor = CursorParser.Parse(arguments.Before, keys);

            // the same rule the other way round: a relative cursor with an offset in `before`
            // cannot be combined with `after`.
            if (arguments.After is not null && cursor.IsRelative && cursor.Offset != 0)
            {
                throw new ArgumentException(
                    "You cannot use `before` and `after` with relative cursors at the same time.",
                    nameof(arguments));
            }
            var (whereExpr, cursorOffset) = BuildWhereExpression<T>(
                keys,
                cursor,
                false,
                arguments.NullOrdering);
            source = source.Where(whereExpr);
            offset = cursorOffset;

            if (!includeTotalCount)
            {
                totalCount ??= cursor.TotalCount;
            }
        }

        if (cursor?.IsRelative == true)
        {
            if ((arguments.Last is not null && cursor.Offset > 0)
                || (arguments.First is not null && cursor.Offset < 0))
            {
                throw new ArgumentException(
                    "Positive offsets are not allowed with 'last', and negative offsets are not allowed with 'first'.",
                    nameof(arguments));
            }
        }

        var isBackward = arguments.Last is not null;

        if (isBackward)
        {
            source = ReverseOrderExpressionRewriter.Rewrite(source);
        }

        var absOffset = Math.Abs(offset);

        if (absOffset > 0)
        {
            source = source.Skip(absOffset * requestedCount);
        }

        source = source.Take(requestedCount + 1);
        var pageQuery = selector is null
            ? source
            : source.Select(selector);

        var builder = ImmutableArray.CreateBuilder<T>();
        var fetchCount = 0;

        if (includeTotalCount)
        {
            var combinedQuery = pageQuery.Select(t => new { TotalCount = originalQuery.Count(), Item = t });

            TryGetQueryInterceptor()?.OnBeforeExecute(combinedQuery);

            await foreach (var item in combinedQuery.AsAsyncEnumerable()
                .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                totalCount ??= item.TotalCount;
                fetchCount++;

                builder.Add(item.Item);

                if (fetchCount > requestedCount)
                {
                    break;
                }
            }
        }
        else
        {
            TryGetQueryInterceptor()?.OnBeforeExecute(pageQuery);

            await foreach (var item in pageQuery.AsAsyncEnumerable()
                .WithCancellation(cancellationToken).ConfigureAwait(false))
            {
                fetchCount++;

                builder.Add(item);

                if (fetchCount > requestedCount)
                {
                    break;
                }
            }
        }

        if (builder.Count == 0)
        {
            if (includeTotalCount)
            {
                TryGetQueryInterceptor()?.OnBeforeExecute(originalQuery);
                totalCount = await originalQuery.CountAsync(cancellationToken).ConfigureAwait(false);
            }

            return Page<T>.Create([], false, false, _ => string.Empty, totalCount);
        }

        if (isBackward)
        {
            builder.Reverse();
        }

        if (builder.Count > requestedCount)
        {
            builder.RemoveAt(isBackward ? 0 : requestedCount);
        }

        var items = builder.ToImmutable();
        var pageIndex = CreateIndex(arguments, cursor, totalCount);
        return CreateValueCursorPage(
            Page<T>.ToEntries(items),
            arguments,
            keys,
            fetchCount,
            pageIndex,
            requestedCount,
            totalCount,
            items);
    }

    /// <summary>
    /// Executes a batch query with paging and returns the selected pages for each parent.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="keySelector">
    /// A function to select the key of the parent.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the parent key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the items in the queryable.
    /// </typeparam>
    /// <returns>
    /// A dictionary mapping each parent key to its page of results.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static ValueTask<Dictionary<TKey, Page<TValue>>> ToBatchPageAsync<TKey, TValue>(
        this IQueryable<TValue> source,
        Expression<Func<TValue, TKey>> keySelector,
        PagingArguments arguments,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToBatchPageAsync<TKey, TValue, TValue>(
            source,
            keySelector,
            null,
            arguments,
            includeTotalCount: arguments.IncludeTotalCount,
            cancellationToken);

    /// <summary>
    /// Executes a batch query with paging and returns the selected pages for each parent.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="keySelector">
    /// A function to select the key of the parent.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="includeTotalCount">
    /// If set to <c>true</c> the total count will be included in the result.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the parent key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the items in the queryable.
    /// </typeparam>
    /// <returns>
    /// A dictionary mapping each parent key to its page of results.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static ValueTask<Dictionary<TKey, Page<TValue>>> ToBatchPageAsync<TKey, TValue>(
        this IQueryable<TValue> source,
        Expression<Func<TValue, TKey>> keySelector,
        PagingArguments arguments,
        bool includeTotalCount,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToBatchPageAsync<TKey, TValue, TValue>(
            source,
            keySelector,
            null,
            arguments,
            includeTotalCount: includeTotalCount,
            cancellationToken);

    /// <summary>
    /// Executes a batch query with paging and returns the selected pages for each parent.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="keySelector">
    /// A function to select the key of the parent.
    /// </param>
    /// <param name="valueSelector">
    /// A function to select the value of the items in the queryable.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the parent key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the value selected from the items in the queryable.
    /// </typeparam>
    /// <typeparam name="TElement">
    /// The type of the source elements from which keys and values are projected.
    /// </typeparam>
    /// <returns>
    /// A dictionary mapping each parent key to its page of results.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static ValueTask<Dictionary<TKey, Page<TValue>>> ToBatchPageAsync<TKey, TValue, TElement>(
        this IQueryable<TElement> source,
        Expression<Func<TElement, TKey>> keySelector,
        Func<TElement, TValue> valueSelector,
        PagingArguments arguments,
        CancellationToken cancellationToken = default)
        where TKey : notnull
        => ToBatchPageAsync(
            source,
            keySelector,
            valueSelector,
            arguments,
            includeTotalCount: arguments.IncludeTotalCount,
            cancellationToken);

    /// <summary>
    /// Executes a batch query with paging and returns the selected pages for each parent.
    /// </summary>
    /// <param name="source">
    /// The queryable to be paged.
    /// </param>
    /// <param name="keySelector">
    /// A function to select the key of the parent.
    /// </param>
    /// <param name="valueSelector">
    /// A function to select the value of the items in the queryable.
    /// </param>
    /// <param name="arguments">
    /// The paging arguments.
    /// </param>
    /// <param name="includeTotalCount">
    /// If set to <c>true</c> the total count will be included in the result.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token.
    /// </param>
    /// <typeparam name="TKey">
    /// The type of the parent key.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The type of the items in the queryable.
    /// </typeparam>
    /// <typeparam name="TElement">
    /// The type of the source elements from which keys and values are projected.
    /// </typeparam>
    /// <returns>
    /// A dictionary mapping each parent key to its page of results.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// If the queryable does not have any keys specified.
    /// </exception>
    public static async ValueTask<Dictionary<TKey, Page<TValue>>> ToBatchPageAsync<TKey, TValue, TElement>(
        this IQueryable<TElement> source,
        Expression<Func<TElement, TKey>> keySelector,
        Func<TElement, TValue>? valueSelector,
        PagingArguments arguments,
        bool includeTotalCount,
        CancellationToken cancellationToken = default)
        where TKey : notnull
    {
        source = QueryHelpers.EnsureOrderPropsAreSelected(source);

        // extract the selector before ensuring group props are selected,
        // as we need to remove it before grouping and re-apply it after
        var selector = QueryHelpers.ExtractCurrentSelector(source);

        // if we have a selector, remove it before grouping
        // we'll re-apply it to the grouped items later
        if (selector is not null)
        {
            source = QueryHelpers.RemoveSelector(source);
        }

        var keys = ParseDataSetKeys(source);

        if (keys.Length == 0)
        {
            throw new ArgumentException(
                "In order to use cursor pagination, you must specify at least one key using the 'OrderBy' method.",
                nameof(source));
        }

        if (arguments.Last is not null && arguments.First is not null)
        {
            throw new ArgumentException(
                "You can specify either 'first' or 'last', but not both as this can lead to unpredictable results.",
                nameof(arguments));
        }

        if (valueSelector is null && !typeof(TValue).IsAssignableFrom(typeof(TElement)))
        {
            throw new ArgumentException(
                "If no value selector is provided, the source element type must be assignable to the value type.",
                nameof(valueSelector));
        }

        if (arguments.EnableRelativeCursors
            && string.IsNullOrEmpty(arguments.After)
            && string.IsNullOrEmpty(arguments.Before))
        {
            includeTotalCount = true;
        }

        source = QueryHelpers.EnsureGroupPropsAreSelected(source, keySelector);

        // we need to move the ordering into the select expression we are constructing
        // so that the groupBy will not remove it. The first thing we do here is to extract the order expressions
        // and to create a new expression that will not contain it anymore.
        var ordering = ExtractAndRemoveOrder(source.Expression);

        Dictionary<TKey, int>? counts = null;
        if (includeTotalCount)
        {
            counts = await GetBatchCountsAsync(source, keySelector, cancellationToken)
                .ConfigureAwait(false);
        }

        var forward = arguments.Last is null;
        var requestedCount = int.MaxValue;
        var batchExpression =
            BuildBatchExpression<TKey, TElement>(
                arguments,
                keys,
                ordering.OrderExpressions,
                ordering.OrderMethods,
                forward,
                selector,
                ref requestedCount);
        var map = new Dictionary<TKey, Page<TValue>>();

        // we apply our new expression here.
        source = source.Provider.CreateQuery<TElement>(ordering.Expression);

        TryGetQueryInterceptor()?.OnBeforeExecute(source.GroupBy(keySelector).Select(batchExpression.SelectExpression));

        await foreach (var item in source
            .GroupBy(keySelector)
            .Select(batchExpression.SelectExpression)
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            var totalCount = counts?.GetValueOrDefault(item.Key) ?? batchExpression.Cursor?.TotalCount;

            if (item.Items.Count == 0)
            {
                var page = Page<TValue>.Create([], false, false, static _ => string.Empty, totalCount);
                map.Add(item.Key, page);
                continue;
            }

            var itemCount = requestedCount > item.Items.Count ? item.Items.Count : requestedCount;
            var pageIndex = CreateIndex(arguments, batchExpression.Cursor, totalCount);

            if (valueSelector is not null)
            {
                var entryBuilder = ImmutableArray.CreateBuilder<PageEntry<TValue>>(itemCount);
                var elementBuilder = ImmutableArray.CreateBuilder<TElement>(itemCount);

                if (batchExpression.IsBackward)
                {
                    for (var i = itemCount - 1; i >= 0; i--)
                    {
                        var element = item.Items[i];
                        entryBuilder.Add(new PageEntry<TValue>(valueSelector(element), entryBuilder.Count));
                        elementBuilder.Add(element);
                    }
                }
                else
                {
                    for (var i = 0; i < itemCount; i++)
                    {
                        var element = item.Items[i];
                        entryBuilder.Add(new PageEntry<TValue>(valueSelector(element), entryBuilder.Count));
                        elementBuilder.Add(element);
                    }
                }

                var page = CreateElementCursorPage(
                    entryBuilder.ToImmutable(),
                    elementBuilder.ToImmutable(),
                    arguments,
                    keys,
                    item.Items.Count,
                    pageIndex,
                    requestedCount,
                    totalCount);
                map.Add(item.Key, page);
            }
            else
            {
                var entryBuilder = ImmutableArray.CreateBuilder<PageEntry<TValue>>(itemCount);

                if (batchExpression.IsBackward)
                {
                    for (var i = itemCount - 1; i >= 0; i--)
                    {
                        entryBuilder.Add(new PageEntry<TValue>((TValue)(object)item.Items[i]!, entryBuilder.Count));
                    }
                }
                else
                {
                    for (var i = 0; i < itemCount; i++)
                    {
                        entryBuilder.Add(new PageEntry<TValue>((TValue)(object)item.Items[i]!, entryBuilder.Count));
                    }
                }

                var page = CreateValueCursorPage(
                    entryBuilder.ToImmutable(),
                    arguments,
                    keys,
                    item.Items.Count,
                    pageIndex,
                    requestedCount,
                    totalCount);
                map.Add(item.Key, page);
            }
        }

        return map;
    }

    private static async Task<Dictionary<TKey, int>> GetBatchCountsAsync<TElement, TKey>(
        IQueryable<TElement> source,
        Expression<Func<TElement, TKey>> keySelector,
        CancellationToken cancellationToken)
        where TKey : notnull
    {
        var query = source
            .GroupBy(keySelector)
            .Select(GetOrCreateCountSelector<TElement, TKey>());

        TryGetQueryInterceptor()?.OnBeforeExecute(query);

        return await query
            .ToDictionaryAsync(t => t.Key, t => t.Count, cancellationToken)
            .ConfigureAwait(false);
    }

    private static Expression<Func<IGrouping<TKey, TElement>, CountResult<TKey>>> GetOrCreateCountSelector<TElement, TKey>()
    {
        return (Expression<Func<IGrouping<TKey, TElement>, CountResult<TKey>>>)
            s_countExpressionCache.GetOrAdd(
                (typeof(TKey), typeof(TElement)),
                static _ =>
                {
                    var groupingType = typeof(IGrouping<,>).MakeGenericType(typeof(TKey), typeof(TElement));
                    var param = Expression.Parameter(groupingType, "g");
                    var keyProperty = Expression.Property(param, nameof(IGrouping<TKey, TElement>.Key));
                    var countMethod = typeof(Enumerable)
                        .GetMethods(BindingFlags.Static | BindingFlags.Public)
                        .First(m => m.Name == nameof(Enumerable.Count) && m.GetParameters().Length == 1)
                        .MakeGenericMethod(typeof(TElement));
                    var countCall = Expression.Call(countMethod, param);

                    var resultCtor = typeof(CountResult<TKey>).GetConstructor(Type.EmptyTypes)!;
                    var newExpr = Expression.New(resultCtor);

                    var bindings = new List<MemberBinding>
                    {
                        Expression.Bind(
                            typeof(CountResult<TKey>).GetProperty(nameof(CountResult<TKey>.Key))!,
                            keyProperty),
                        Expression.Bind(
                            typeof(CountResult<TKey>).GetProperty(nameof(CountResult<TKey>.Count))!,
                            countCall)
                    };

                    var body = Expression.MemberInit(newExpr, bindings);
                    return Expression.Lambda<Func<IGrouping<TKey, TElement>, CountResult<TKey>>>(body, param);
                });
    }

    private sealed class CountResult<TKey>
    {
        public TKey Key { get; set; } = default!;
        public int Count { get; set; }
    }

    private static Page<T> CreateValueCursorPage<T>(
        ImmutableArray<PageEntry<T>> entries,
        PagingArguments arguments,
        CursorKey[] keys,
        int fetchCount,
        int? index,
        int? requestedPageSize,
        int? totalCount,
        ImmutableArray<T> items = default)
    {
        var (hasNext, hasPrevious) = CreatePageFlags(arguments, fetchCount);

        if (arguments.EnableRelativeCursors && index is not null && totalCount is not null && requestedPageSize is not null)
        {
            return new ValueCursorPage<T>(
                entries,
                hasNext,
                hasPrevious,
                entry => CursorFormatter.Format(entry.Node, keys, new CursorPageInfo(entry.Offset, entry.PageIndex, entry.TotalCount)),
                index.Value,
                requestedPageSize.Value,
                totalCount.Value,
                items);
        }

        return new ValueCursorPage<T>(
            entries,
            hasNext,
            hasPrevious,
            item => CursorFormatter.Format(item, keys),
            totalCount,
            items);
    }

    private static Page<TValue> CreateElementCursorPage<TElement, TValue>(
        ImmutableArray<PageEntry<TValue>> entries,
        ImmutableArray<TElement> elements,
        PagingArguments arguments,
        CursorKey[] keys,
        int fetchCount,
        int? index,
        int? requestedPageSize,
        int? totalCount)
    {
        var (hasNext, hasPrevious) = CreatePageFlags(arguments, fetchCount);

        if (arguments.EnableRelativeCursors && index is not null && totalCount is not null && requestedPageSize is not null)
        {
            return new ElementCursorPage<TElement, TValue>(
                entries,
                elements,
                hasNext,
                hasPrevious,
                entry => CursorFormatter.Format(entry.Node, keys, new CursorPageInfo(entry.Offset, entry.PageIndex, entry.TotalCount)),
                index.Value,
                requestedPageSize.Value,
                totalCount.Value);
        }

        return new ElementCursorPage<TElement, TValue>(
            entries,
            elements,
            hasNext,
            hasPrevious,
            item => CursorFormatter.Format(item, keys),
            totalCount: totalCount);
    }

    private static (bool HasNext, bool HasPrevious) CreatePageFlags(
        PagingArguments arguments,
        int fetchCount)
    {
        var hasPrevious = false;
        var hasNext = false;

        // if we skipped over an item, and we have fetched some items
        // than we have a previous page as we skipped over at least
        // one item.
        if (arguments.After is not null && fetchCount > 0)
        {
            hasPrevious = true;
        }

        // if we required the last 5 items of a dataset and over-fetch by 1
        // than we have a previous page.
        if (arguments.Last is not null && fetchCount > arguments.Last)
        {
            hasPrevious = true;
        }

        // if we request the first 5 items of a dataset with or without cursor
        // and we over-fetched by 1 item we have a next page.
        if (arguments.First is not null && fetchCount > arguments.First)
        {
            hasNext = true;
        }

        // if we fetched anything before an item we know that here is at least one more item.
        if (arguments.Before is not null)
        {
            hasNext = true;
        }

        return (hasNext, hasPrevious);
    }

    private static int? CreateIndex(PagingArguments arguments, Cursor? cursor, int? totalCount)
    {
        if (totalCount is not null
            && arguments.Last is not null
            && arguments.After is null
            && arguments.Before is null)
        {
            return Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)arguments.Last.Value));
        }

        if (arguments.After is null && arguments.Before is null)
        {
            // the first page
            return 1;
        }

        if (arguments.After is not null && arguments.Before is not null)
        {
            // a window between two cursors is not a numbered page.
            return null;
        }

        // the page index is only known from a relative cursor: after a regular cursor,
        // the page has no index and no relative cursors rather than wrong ones.
        if (cursor?.IsRelative != true)
        {
            return null;
        }

        if (arguments.After is not null)
        {
            if (arguments.First is not null)
            {
                return (cursor.PageIndex ?? 1) + (cursor.Offset ?? 0) + 1;
            }

            if (arguments.Last is not null && totalCount is not null)
            {
                return Math.Max(1, (int)Math.Ceiling(totalCount.Value / (double)arguments.Last.Value));
            }
        }

        if (arguments.Before is not null)
        {
            if (arguments.First is not null)
            {
                return 1;
            }

            if (arguments.Last is not null)
            {
                return (cursor.PageIndex ?? 1) - Math.Abs(cursor.Offset ?? 0) - 1;
            }
        }

        return null;
    }

    private static CursorKey[] ParseDataSetKeys<T>(IQueryable<T> source)
    {
        var parser = new CursorKeyParser();
        parser.Visit(source.Expression);
        return [.. parser.Keys];
    }

    private sealed class InterceptorHolder
    {
        public PagingQueryInterceptor? Interceptor { get; set; }
    }

    internal static PagingQueryInterceptor? TryGetQueryInterceptor()
        => s_interceptor.Value?.Interceptor;

    internal static void SetQueryInterceptor(PagingQueryInterceptor pagingQueryInterceptor)
    {
        s_interceptor.Value ??= new InterceptorHolder();
        s_interceptor.Value.Interceptor = pagingQueryInterceptor;
    }

    internal static void ClearQueryInterceptor()
    {
        s_interceptor.Value?.Interceptor = null;
    }
}
