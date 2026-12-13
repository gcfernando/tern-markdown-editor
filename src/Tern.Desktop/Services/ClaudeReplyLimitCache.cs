namespace Tern.Desktop.Services;

/// <summary>Bounded, process-local hints; an evicted model can negotiate its limit again.</summary>
internal sealed class ClaudeReplyLimitCache
{
    internal const int Capacity = 128;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, int Limit)>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, int Limit)> _recent = new();

    internal int Count { get { lock (_gate) return _entries.Count; } }

    public bool TryGetValue(string key, out int limit)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
            {
                limit = 0;
                return false;
            }
            _recent.Remove(node);
            _recent.AddFirst(node);
            limit = node.Value.Limit;
            return true;
        }
    }

    public void Remember(string key, int limit)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var node))
            {
                node.Value = (key, limit);
                _recent.Remove(node);
            }
            else
            {
                if (_entries.Count == Capacity)
                {
                    var oldest = _recent.Last!;
                    _entries.Remove(oldest.Value.Key);
                    _recent.RemoveLast();
                }
                node = new LinkedListNode<(string Key, int Limit)>((key, limit));
                _entries.Add(key, node);
            }
            _recent.AddFirst(node);
        }
    }
}
