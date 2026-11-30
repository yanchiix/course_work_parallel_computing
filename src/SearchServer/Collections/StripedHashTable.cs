using System.Diagnostics.CodeAnalysis;

namespace SearchServer.Collections;

/// <summary>
/// Thread-safe hash table with separate chaining over an array of buckets and lock striping.
/// </summary>
/// <remarks>
/// <para>Synchronization:</para>
/// <list type="bullet">
/// <item><c>_locks</c> is a fixed array of segment locks; the lock for a key is <c>hash &amp; (segments - 1)</c>.
/// The bucket count is a power of two and never smaller than the segment count, so every bucket
/// (<c>hash &amp; (buckets - 1)</c>) is always guarded by the same segment lock, before and after a resize.</item>
/// <item>A segment lock guards its buckets, the chains in them and the values stored in those nodes:
/// the callbacks of <see cref="AddOrUpdate{TState}"/> run under it, so values may be mutable.</item>
/// <item>Resize takes all segment locks in index order (0, 1, ..., n-1) and only from a thread that holds none,
/// so there is no deadlock. <c>_buckets</c> is only replaced while all locks are held, so reading it under any
/// segment lock gives the current array.</item>
/// <item><c>_count</c> is updated with <see cref="Interlocked"/> and may lag behind concurrent inserts;
/// it is exact once all writers have finished.</item>
/// </list>
/// </remarks>
public sealed class StripedHashTable<TKey, TValue>
    where TKey : notnull
{
    private const double MaxLoadFactor = 0.75;
    private const int MaxBucketCount = 1 << 30;

    private readonly object[] _locks;
    private readonly IEqualityComparer<TKey> _comparer;

    private Node?[] _buckets;
    private int _count;

    public StripedHashTable(int segmentCount = 64, int initialCapacity = 1024, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(segmentCount, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        segmentCount = RoundUpToPowerOfTwo(segmentCount);
        _locks = new object[segmentCount];
        for (var i = 0; i < _locks.Length; i++)
        {
            _locks[i] = new object();
        }

        _buckets = new Node?[RoundUpToPowerOfTwo(Math.Max(initialCapacity, segmentCount))];
        _comparer = comparer ?? EqualityComparer<TKey>.Default;
    }

    public int Count => Volatile.Read(ref _count);

    public int SegmentCount => _locks.Length;

    /// <summary>
    /// If <paramref name="key"/> is absent, stores <c>create(state)</c>; otherwise calls <c>update(value, state)</c>.
    /// Both callbacks run under the key's segment lock and must not access this table.
    /// </summary>
    public void AddOrUpdate<TState>(TKey key, TState state, Func<TState, TValue> create, Action<TValue, TState> update)
    {
        var hash = Hash(key);
        lock (_locks[hash & (_locks.Length - 1)])
        {
            var buckets = _buckets;
            var bucket = hash & (buckets.Length - 1);
            for (var node = buckets[bucket]; node is not null; node = node.Next)
            {
                if (node.Hash == hash && _comparer.Equals(node.Key, key))
                {
                    update(node.Value, state);
                    return;
                }
            }

            buckets[bucket] = new Node(key, hash, create(state), buckets[bucket]);
        }

        // Grow outside the segment lock: resize needs all locks and must not be entered while holding one.
        var count = Interlocked.Increment(ref _count);
        if (count > Volatile.Read(ref _buckets).Length * MaxLoadFactor)
        {
            Grow();
        }
    }

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        var hash = Hash(key);
        lock (_locks[hash & (_locks.Length - 1)])
        {
            var buckets = _buckets;
            for (var node = buckets[hash & (buckets.Length - 1)]; node is not null; node = node.Next)
            {
                if (node.Hash == hash && _comparer.Equals(node.Key, key))
                {
                    value = node.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>Consistent snapshot of all entries (takes every segment lock).</summary>
    public KeyValuePair<TKey, TValue>[] ToArray()
    {
        var acquired = 0;
        try
        {
            AcquireAllLocks(ref acquired);
            var result = new KeyValuePair<TKey, TValue>[_count];
            var index = 0;
            foreach (var head in _buckets)
            {
                for (var node = head; node is not null; node = node.Next)
                {
                    result[index++] = new KeyValuePair<TKey, TValue>(node.Key, node.Value);
                }
            }

            return result;
        }
        finally
        {
            ReleaseLocks(acquired);
        }
    }

    private void Grow()
    {
        var observedLength = Volatile.Read(ref _buckets).Length;
        if (observedLength >= MaxBucketCount)
        {
            return;
        }

        var acquired = 0;
        try
        {
            AcquireAllLocks(ref acquired);

            // Another thread may have resized while we were waiting for the locks.
            if (_buckets.Length != observedLength || _count <= observedLength * MaxLoadFactor)
            {
                return;
            }

            var grown = new Node?[observedLength * 2];
            foreach (var head in _buckets)
            {
                var node = head;
                while (node is not null)
                {
                    var next = node.Next;
                    var bucket = node.Hash & (grown.Length - 1);
                    node.Next = grown[bucket];
                    grown[bucket] = node;
                    node = next;
                }
            }

            Volatile.Write(ref _buckets, grown);
        }
        finally
        {
            ReleaseLocks(acquired);
        }
    }

    private void AcquireAllLocks(ref int acquired)
    {
        for (var i = 0; i < _locks.Length; i++)
        {
            Monitor.Enter(_locks[i]);
            acquired++;
        }
    }

    private void ReleaseLocks(int acquired)
    {
        for (var i = acquired - 1; i >= 0; i--)
        {
            Monitor.Exit(_locks[i]);
        }
    }

    private int Hash(TKey key)
    {
        var hash = _comparer.GetHashCode(key);

        // Mix the high bits into the low bits used for bucket and segment selection.
        return (hash ^ (hash >>> 16)) & int.MaxValue;
    }

    private static int RoundUpToPowerOfTwo(int value)
    {
        var result = 1;
        while (result < value)
        {
            result <<= 1;
        }

        return result;
    }

    private sealed class Node
    {
        public Node(TKey key, int hash, TValue value, Node? next)
        {
            Key = key;
            Hash = hash;
            Value = value;
            Next = next;
        }

        public TKey Key { get; }

        public int Hash { get; }

        public TValue Value { get; }

        public Node? Next { get; set; }
    }
}
