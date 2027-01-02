using System.Diagnostics.CodeAnalysis;

namespace HotChocolate.AspNetCore;

internal sealed class FileMapTrieNode
{
    private Dictionary<string, FileMapTrieNode>? _nodes;
    private bool _isBound;

    public string? FileKey { get; private set; }

    public FileMapTrieNode GetOrAddNode(string key)
    {
        if (!TryGetNode(key, out var node))
        {
            node = new FileMapTrieNode();
            _nodes ??= [];
            _nodes.Add(key, node);
        }

        return node;
    }

    public bool TryGetNode(string key, [NotNullWhen(true)] out FileMapTrieNode? node)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (_nodes is null)
        {
            node = null;
            return false;
        }

        return _nodes.TryGetValue(key, out node);
    }

    public void SetFileKey(string fileKey)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileKey);

        if (_nodes is not null)
        {
            throw new InvalidOperationException("A filename can only be set on a leaf node.");
        }

        if (!string.IsNullOrEmpty(FileKey))
        {
            throw new InvalidOperationException("A filename can only be set once.");
        }

        FileKey = fileKey;
    }

    /// <summary>
    /// Binds this leaf's file to a variable value.
    /// </summary>
    /// <returns>
    /// <c>true</c> the first time it is called;
    /// <c>false</c> if the file was already bound to a value.
    /// </returns>
    public bool TryBind()
    {
        if (_isBound)
        {
            return false;
        }

        _isBound = true;
        return true;
    }
}
