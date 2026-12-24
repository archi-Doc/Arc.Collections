// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1309 // Field names should not begin with underscore
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

/// <summary>
/// A hash map with string keys and lookup by span without allocating a key. Comparable to a <c>Dictionary&lt;string, TValue&gt;</c> that compares
/// keys by content.
/// </summary>
/// <typeparam name="TValue">The type of values in the map.</typeparam>
/// <remarks>
/// <b>Use when:</b> Keys arrive as spans, for example slices of parsed text, and one thread at a time uses the map. Use
/// <see cref="Utf16Hashtable{TValue}"/> to share the table between threads.<br/>
/// <b>Keys:</b> Every key-taking method accepts <c>string</c> and <c>ReadOnlySpan&lt;char&gt;</c>; the indexer takes <c>string</c>. Compared by
/// content (ordinal), without validation, normalization, or case folding. A span key is copied to a new string only when an entry is added. A
/// <c>string</c> key is stored as is.<br/>
/// <b>Existing keys:</b> <c>TryAdd</c> keeps the stored value and returns <see langword="false"/>; <c>AddOrUpdate</c> and the indexer setter replace
/// it. There is no <c>Add</c> method. <c>GetValueRefOrAddDefault</c> reads and updates a value with a single lookup.<br/>
/// <b>Enumeration:</b> In unspecified order, without allocation when <c>foreach</c> is used on the concrete type. Modifications are not detected; do
/// not modify the map while enumerating.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var map = new Utf16UnorderedMap&lt;int&gt;();
/// map.AddOrUpdate("alice", 1);
/// map.GetValueRefOrAddDefault("alice", out _)++; // One lookup.
/// Console.WriteLine(map.TryAdd("alice", 5)); // False: the value is kept.
/// ReadOnlySpan&lt;char&gt; input = "id=alice";
/// Console.WriteLine(map.TryGetValue(input.Slice(3), out var id) ? id : -1); // 2 (no key is allocated)
/// </code>
/// </example>
public class Utf16UnorderedMap<TValue> : IEnumerable<KeyValuePair<string, TValue>>
{
    private const int StartOfFreeList = -3;
    private const int MaximumCapacity = 1 << 30;

    /// <summary>
    /// A slot of the internal storage. No member of the map returns it, so it is not needed to use the map.
    /// </summary>
    public struct Node
    {
#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
        internal uint hashCode;

        /// <summary>
        /// The next node index, or an encoded free-list link when the node is unused.
        /// </summary>
        internal int next;
        internal string key;
        internal TValue value;
#pragma warning restore SA1307 // Accessible fields should begin with upper-case letter

        /// <summary>
        /// Gets the key stored in the node.
        /// </summary>
        public string Key => this.key;

        /// <summary>
        /// Gets the value stored in the node.
        /// </summary>
        public TValue Value => this.value;
    }

    private int[] _buckets;
    private Node[] _nodes;
    private int _count;
    private int _freeList;
    private int _freeCount;

    /// <summary>
    /// Gets the number of elements in the map.
    /// </summary>
    public int Count => this._count - this._freeCount;

    /// <summary>
    /// Gets the number of entries the map can hold before it grows. It doubles when an entry is added to a full map, and never shrinks.
    /// </summary>
    public int Capacity => this._nodes.Length;

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf16UnorderedMap{TValue}"/> class that is empty.
    /// </summary>
    /// <param name="minimumCapacity">The number of entries the map can hold before it grows, rounded up to a power of two (at least 8).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumCapacity"/> is greater than 2^30 (1,073,741,824).</exception>
    public Utf16UnorderedMap(uint minimumCapacity = 0)
    {
        if (minimumCapacity > MaximumCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity));
        }

        this.Initialize(minimumCapacity);
    }

    /// <summary>
    /// Gets or sets the value associated with the specified key. The setter adds the key if it is missing, and otherwise replaces its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="KeyNotFoundException">The key does not exist (getter only). Use <c>TryGetValue</c> to test instead of throwing.</exception>
    public TValue this[string key]
    {
        get
        {
            if (this.TryGetValue(key, out var value))
            {
                return value;
            }

            throw new KeyNotFoundException();
        }

        set
        {
            this.TryInsert(key, value, true);
        }
    }

    /// <summary>
    /// Adds an entry, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public void AddOrUpdate(string key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Adds an entry, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="value">The value to store.</param>
    public void AddOrUpdate(ReadOnlySpan<char> key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Adds an entry if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the entry was added; <see langword="false"/> if the key already exists.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public bool TryAdd(string key, TValue value)
        => this.TryInsert(key, value, false);

    /// <summary>
    /// Adds an entry if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the entry was added; <see langword="false"/> if the key already exists.</returns>
    public bool TryAdd(ReadOnlySpan<char> key, TValue value)
        => this.TryInsert(key, value, false);

    /// <summary>
    /// Removes all elements from the map. The capacity is unchanged.
    /// </summary>
    public void Clear()
    {
        var count = this._count;
        if (count == 0)
        {
            return;
        }

        Array.Clear(this._buckets);
        Array.Clear(this._nodes, 0, count);
        this._count = 0;
        this._freeList = -1;
        this._freeCount = 0;
    }

    /// <summary>
    /// Determines whether the map contains the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(string key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Determines whether the map contains the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(ReadOnlySpan<char> key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Determines whether the map contains the specified value, using <see cref="EqualityComparer{T}.Default"/>.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> if the value is found; otherwise, <see langword="false"/>.</returns>
    public bool ContainsValue(TValue value)
    {
        var nodes = this._nodes;
        var count = this._count;

        if (value is null)
        {
            for (var i = 0; i < count; i++)
            {
                if (nodes[i].next >= -1 && nodes[i].value is null)
                {
                    return true;
                }
            }

            return false;
        }

        var comparer = EqualityComparer<TValue>.Default;
        for (var i = 0; i < count; i++)
        {
            if (nodes[i].next >= -1 &&
                comparer.Equals(nodes[i].value, value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Removes the entry with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public bool Remove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.Remove(key.AsSpan());
    }

    /// <summary>
    /// Removes the entry with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(ReadOnlySpan<char> key)
    {
        var hashCode = GetHashCode(key);
        ref var bucket = ref this.GetBucket(hashCode);
        var nodes = this._nodes;
        var previous = -1;
        var i = bucket - 1;
        uint collisionCount = 0;

        // The (uint) comparison also lets the JIT elide the bounds check on nodes[i].
        while ((uint)i < (uint)nodes.Length)
        {
            ref var node = ref nodes[i];
            if (node.hashCode == hashCode &&
                key.SequenceEqual(node.key.AsSpan()))
            {
                if (previous < 0)
                {
                    bucket = node.next + 1;
                }
                else
                {
                    nodes[previous].next = node.next;
                }

                node.next = StartOfFreeList - this._freeList;

                // Always clear the string reference when releasing a node.
                node.key = null!;
                if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
                {
                    node.value = default!;
                }

                this._freeList = i;
                this._freeCount++;
                return true;
            }

            previous = i;
            i = node.next;
            if (++collisionCount > (uint)nodes.Length)
            {
                ThrowConcurrentOperationsNotSupported();
            }
        }

        return false;
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        var hashCode = GetHashCode(key.AsSpan());
        var i = this.GetBucket(hashCode) - 1;
        var nodes = this._nodes;
        uint collisionCount = 0;

        while ((uint)i < (uint)nodes.Length)
        {
            ref var node = ref nodes[i];
            if (node.hashCode == hashCode && key == node.key)
            {
                value = node.value;
                return true;
            }

            i = node.next;
            if (++collisionCount > (uint)nodes.Length)
            {
                ThrowConcurrentOperationsNotSupported();
            }
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key, without allocating a key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(ReadOnlySpan<char> key, [MaybeNullWhen(false)] out TValue value)
    {
        ref var found = ref this.FindValue(key, GetHashCode(key), null);
        if (!Unsafe.IsNullRef(ref found))
        {
            value = found;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Gets a writable reference to the value of the specified key, adding an entry with the default value if the key does not exist. Reading and
    /// updating a value this way hashes the key only once.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="exists">When this method returns, <see langword="true"/> if the key already existed; <see langword="false"/> if an entry was
    /// added.</param>
    /// <returns>A reference to the stored value. Use it immediately: it becomes invalid when an entry is added or removed, or the map is
    /// cleared.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public ref TValue GetValueRefOrAddDefault(string key, out bool exists)
    {
        ArgumentNullException.ThrowIfNull(key);
        return ref this.GetValueRefOrAddDefault(key, out exists, key);
    }

    /// <summary>
    /// Gets a writable reference to the value of the specified key, adding an entry with the default value if the key does not exist. Reading and
    /// updating a value this way hashes the key only once.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="exists">When this method returns, <see langword="true"/> if the key already existed; <see langword="false"/> if an entry was
    /// added.</param>
    /// <returns>A reference to the stored value. Use it immediately: it becomes invalid when an entry is added or removed, or the map is
    /// cleared.</returns>
    public ref TValue GetValueRefOrAddDefault(ReadOnlySpan<char> key, out bool exists)
        => ref this.GetValueRefOrAddDefault(key, out exists, null);

    [MemberNotNull(nameof(_buckets), nameof(_nodes))]
    private void Initialize(uint minimumCapacity)
    {
        var size = (int)CollectionHelper.CalculatePowerOfTwoCapacity(minimumCapacity);
        this._buckets = new int[size];
        this._nodes = new Node[size];
        this._freeList = -1;
    }

    private bool TryInsert(string key, TValue value, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryInsert(key, value, overwrite, key);
    }

    private bool TryInsert(ReadOnlySpan<char> key, TValue value, bool overwrite, string? originalKey = null)
    {
        var hash = GetHashCode(key);
        ref var found = ref this.FindValue(key, hash, originalKey);
        if (!Unsafe.IsNullRef(ref found))
        {
            if (overwrite)
            {
                found = value;
            }

            return overwrite;
        }

        this.AddNew(originalKey ?? key.ToString(), hash, value);
        return true;
    }

    private ref TValue GetValueRefOrAddDefault(ReadOnlySpan<char> key, out bool exists, string? originalKey)
    {
        var hash = GetHashCode(key);
        ref TValue found = ref this.FindValue(key, hash, originalKey);
        if (!Unsafe.IsNullRef(ref found))
        {
            exists = true;
            return ref found;
        }

        exists = false;
        return ref this.AddNew(originalKey ?? key.ToString(), hash, default!);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref TValue FindValue(ReadOnlySpan<char> key, uint hash, string? originalKey)
    {
        var nodes = this._nodes;
        var index = this.GetBucket(hash) - 1;
        uint collisionCount = 0;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var node = ref nodes[index];
            if (node.hashCode == hash &&
                (originalKey is null ? key.SequenceEqual(node.key) : originalKey == node.key))
            {
                return ref node.value;
            }

            index = node.next;
            if (++collisionCount > (uint)nodes.Length)
            {
                ThrowConcurrentOperationsNotSupported();
            }
        }

        return ref Unsafe.NullRef<TValue>();
    }

    private ref TValue AddNew(string key, uint hash, TValue value)
    {
        // GetNewNodeIndex can resize both arrays. Take their references after it returns.
        var index = this.GetNewNodeIndex();
        ref var node = ref this._nodes[index];
        ref var bucket = ref this.GetBucket(hash);
        node.hashCode = hash;
        node.next = bucket - 1;
        node.key = key;
        node.value = value;
        bucket = index + 1;
        return ref node.value;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetNewNodeIndex()
    {
        if (this._freeCount > 0)
        {
            var index = this._freeList;
            this._freeList = StartOfFreeList - this._nodes[index].next;
            this._freeCount--;
            return index;
        }

        var count = this._count;
        if (count == this._nodes.Length)
        {
            this.Resize();
        }

        this._count = count + 1;
        return count;
    }

    private void Resize()
    {
        var oldSize = this._nodes.Length;
        if (oldSize >= MaximumCapacity)
        {
            throw new InvalidOperationException(
                "The maximum capacity of the map has been reached.");
        }

        var newSize = oldSize << 1;
        var count = this._count;
        var nodes = new Node[newSize];
        Array.Copy(this._nodes, nodes, count);

        var buckets = new int[newSize];
        var mask = newSize - 1;

        // Resize is called only after all free nodes have been reused, so every node is in use.
        for (var i = 0; i < count; i++)
        {
            ref var node = ref nodes[i];
            ref var bucket = ref buckets[node.hashCode & mask];
            node.next = bucket - 1;
            bucket = i + 1;
        }

        this._nodes = nodes;
        this._buckets = buckets;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref int GetBucket(uint hashCode)
    {
        var buckets = this._buckets;
        return ref buckets[hashCode & (buckets.Length - 1)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetHashCode(ReadOnlySpan<char> key)
        => unchecked((uint)XxHash3Slim.Hash64(key));

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidEnumeratorState()
        => throw new InvalidOperationException(
            "Enumeration has either not started or has already finished.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowConcurrentOperationsNotSupported()
        => throw new InvalidOperationException(
            "Concurrent operations are not supported.");

    #region IEnumerable

    /// <summary>
    /// Returns a struct enumerator over the key-value pairs in unspecified order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<string, TValue>> IEnumerable<KeyValuePair<string, TValue>>.GetEnumerator()
        => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this);

    /// <summary>
    /// Enumerates the key-value pairs of a <see cref="Utf16UnorderedMap{TValue}"/> in unspecified order. Modifications are not detected; do not
    /// modify the map while enumerating.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<string, TValue>>
    {
        // The node array and count are snapshotted; the map performs no version checks,
        // and mutating it during enumeration is undefined anyway, so this only removes
        // two dependent field loads per MoveNext.
        private readonly Node[] _nodes;
        private readonly int _count;
        private int _index;
        private KeyValuePair<string, TValue> _current;

        internal Enumerator(Utf16UnorderedMap<TValue> map)
        {
            this._nodes = map._nodes;
            this._count = map._count;
            this._index = 0;
            this._current = default;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public KeyValuePair<string, TValue> Current => this._current;

        object IEnumerator.Current
        {
            get
            {
                if (this._index == 0 || this._index == this._count + 1)
                {
                    ThrowInvalidEnumeratorState();
                }

                return this._current;
            }
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; otherwise, <see langword="false"/>.</returns>
        public bool MoveNext()
        {
            var nodes = this._nodes;
            var count = this._count;
            var index = this._index;

            while ((uint)index < (uint)count)
            {
                ref var node = ref nodes[index++];
                if (node.next >= -1)
                {
                    this._current = new(node.key, node.value);
                    this._index = index;
                    return true;
                }
            }

            this._index = count + 1;
            this._current = default;
            return false;
        }

        /// <summary>
        /// Releases the resources used by the enumerator. This is a no-op.
        /// </summary>
        public void Dispose()
        {
        }

        void IEnumerator.Reset()
        {
            this._index = 0;
            this._current = default;
        }
    }

    #endregion
}
