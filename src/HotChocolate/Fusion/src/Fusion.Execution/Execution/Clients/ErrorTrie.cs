using System.Buffers;

namespace HotChocolate.Fusion.Execution.Clients;

/// <summary>
/// A trie (prefix tree) data structure for efficiently organizing and retrieving GraphQL errors
/// based on their field paths. The <see cref="ErrorTrie"/> enables fast error lookups and
/// maintains the hierarchical structure of GraphQL error paths in a federated GraphQL request.
/// </summary>
/// <remarks>
/// <para>
/// Each node in the trie represents a path segment (field name or list index) and can
/// optionally contain an error. In GraphQL each path can have a single error.
/// The tree structure mirrors the GraphQL response structure,
/// allowing errors to be precisely located and retrieved.
/// </para>
/// <example>
///
/// For a GraphQL query structure like:
/// <code>
/// query {
///   user {
///     posts {
///       title
///       comments {
///         text
///       }
///     }
///   }
/// }
/// </code>
///
/// An error at path ["user", "posts", 0, "title"] would create the trie structure:
/// <code>
/// root["user"]["posts"][0]["title"] = error
/// </code>
/// </example>
/// </remarks>
public sealed class ErrorTrie : Dictionary<object, ErrorTrie>
{
    private int _firstErrorIndex;

    /// <summary>
    /// Gets the source position of the error at this path when one is present.
    /// </summary>
    internal int ErrorIndex { get; private set; }

    /// <summary>
    /// Gets or sets the error associated with this node in the trie.
    /// </summary>
    /// <value>
    /// The <see cref="IError"/> instance if an error exists at this path,
    /// otherwise <c>null</c>.
    /// </value>
    /// <remarks>
    /// An error is stored at the final node of a path. Intermediate nodes
    /// typically have a <c>null</c> error value and serve as path segments
    /// leading to the actual error location.
    /// </remarks>
    public IError? Error { get; set; }

    /// <summary>
    /// Adds field errors in source order, keeping the first error at each nonempty path.
    /// </summary>
    internal void AddError(IError error, int errorIndex)
    {
        var path = error.Path!;
        if (path.IsRoot)
        {
            return;
        }

        if (Count == 0)
        {
            _firstErrorIndex = errorIndex;
        }

        var rented = ArrayPool<object>.Shared.Rent(path.Length);
        var segments = rented.AsSpan(0, path.Length);

        try
        {
            path.CopyTo(segments);
            var node = this;

            foreach (var segment in segments)
            {
                if (!node.TryGetValue(segment, out var child))
                {
                    child = new ErrorTrie { _firstErrorIndex = errorIndex };
                    node.Add(segment, child);
                }

                node = child;
            }

            if (node.Error is null)
            {
                node.Error = error;
                node.ErrorIndex = errorIndex;
            }
        }
        finally
        {
            segments.Clear();
            ArrayPool<object>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Gets the error at this path or the first reported error below it.
    /// </summary>
    internal IError? FindFieldError() => Error ?? FindFirstReportedError();

    /// <summary>
    /// Gets the first error the source reported at or below this path.
    /// </summary>
    internal IError? FindFirstReportedError()
    {
        if (Count == 0)
        {
            return Error;
        }

        var node = this;
        while (node.Error is null || node.ErrorIndex != _firstErrorIndex)
        {
            ErrorTrie? first = null;
            foreach (var child in node)
            {
                if (child.Value._firstErrorIndex == _firstErrorIndex)
                {
                    first = child.Value;
                    break;
                }
            }

            if (first is null)
            {
                return FindFirstError();
            }

            node = first;
        }

        return node.Error;
    }

    /// <summary>
    /// Finds and returns the first error encountered in the trie using depth-first traversal.
    /// </summary>
    public IError? FindFirstError()
    {
        if (Error is not null)
        {
            return Error;
        }

        var stack = new Stack<ErrorTrie>(Values);

        while (stack.TryPop(out var errorTrie))
        {
            if (errorTrie.Error is not null)
            {
                return errorTrie.Error;
            }

            foreach (var child in errorTrie.Values)
            {
                stack.Push(child);
            }
        }

        return null;
    }
}
