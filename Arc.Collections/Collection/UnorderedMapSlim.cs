// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1309 // Field names should not begin with underscore
#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

/// <summary>
/// A compact hash map with unique non-null keys and by-reference access to values. Comparable to <see cref="Dictionary{TKey, TValue}"/>.
/// </summary>
/// <typeparam name="TKey">The type of keys in the map.</typeparam>
/// <typeparam name="TValue">The type of values in the map.</typeparam>
/// <remarks>
/// <b>Use when:</b> You need a plain dictionary with the default comparer. Use <see cref="UnorderedMap{TKey, TValue}"/> for null keys, duplicate
/// keys, custom comparers, or node indexes.<br/>
/// <b>Existing keys:</b> <see cref="TryAdd(TKey, TValue)"/> keeps the stored value and returns <see langword="false"/>;
/// <see cref="AddOrUpdate(TKey, TValue)"/> and the indexer setter replace it. There is no <c>Add</c> method.
/// <see cref="GetValueRefOrAddDefault(TKey, out bool)"/> reads and updates a value with a single lookup.<br/>
/// <b>Comparer:</b> Always <see cref="EqualityComparer{T}.Default"/>.<br/>
/// <b>Null keys:</b> Rejected with <see cref="ArgumentNullException"/>.<br/>
/// <b>Enumeration:</b> In unspecified order, without allocation when <c>foreach</c> is used on the concrete type. Modifications are not detected; do
/// not modify the map while enumerating.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var counts = new UnorderedMapSlim&lt;string, int&gt;();
/// foreach (var word in new[] { "a", "b", "a" })
/// {
///     counts.GetValueRefOrAddDefault(word, out _)++;
/// }
///
/// Console.WriteLine(counts["a"]); // 2
/// Console.WriteLine(counts.TryAdd("a", 5)); // False: the value is kept.
/// counts.AddOrUpdate("a", 5); // Replaces the value.
/// </code>
/// </example>
public class UnorderedMapSlim<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    private const int StartOfFreeList = -3;
    private const int MaximumCapacity = 1 << 30;

    /// <summary>
    /// A slot of the internal node array returned by <see cref="UnsafeGetNodes"/>. It holds an entry only while <see cref="IsInUse"/> returns
    /// <see langword="true"/>.
    /// </summary>
    public struct Node
    {
#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
        internal uint hashCode;

        // >= -1: active chain
        // -2: end of free list
        // <= -3: encoded free-list index
        internal int next;
        internal TKey key;
        internal TValue value;
#pragma warning restore SA1307 // Accessible fields should begin with upper-case letter

        /// <summary>
        /// Gets the key stored in the node. Valid only while the node is in use.
        /// </summary>
        public readonly TKey Key => this.key;

        /// <summary>
        /// Gets the value stored in the node. Valid only while the node is in use.
        /// </summary>
        public readonly TValue Value => this.value;

        /// <summary>
        /// Determines whether the slot currently holds an entry. Meaningful only below the slot count returned by <see cref="UnsafeGetNodes"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the slot holds an entry; <see langword="false"/> if its entry was removed.</returns>
        public readonly bool IsInUse() => this.next >= -1;
    }

    // EqualityComparer<TKey>.Default for reference-type keys, which shared generic code would otherwise look up on every call.
    // Null for value-type keys: the JIT devirtualizes and inlines the static property instead (see KeysEqual).
    private readonly EqualityComparer<TKey>? _defaultComparer = typeof(TKey).IsValueType ? null : EqualityComparer<TKey>.Default;

    private int[] _buckets;
    private Node[] _nodes;

    // _buckets.Length - 1. Kept as a field so the mask loads in parallel with the
    // buckets pointer instead of as a dependent load through it (the array length
    // lives inside the array object); this shortens the critical path of every
    // bucket index computation.
    private int _hashMask;
    private int _count;
    private int _freeList;
    private int _freeCount;

    /// <summary>
    /// Initializes an empty map with the specified capacity.
    /// </summary>
    /// <param name="minimumCapacity">The number of entries the map can hold before it grows, rounded up to a power of two (at least 8).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumCapacity"/> is greater than 2^30.</exception>
    public UnorderedMapSlim(uint minimumCapacity = 0)
    {
        if (minimumCapacity > MaximumCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity));
        }

        var capacity = CollectionHelper.CalculatePowerOfTwoCapacity(minimumCapacity);
        this._buckets = new int[capacity];
        this._nodes = new Node[capacity];
        this._hashMask = (int)capacity - 1;
        this._freeList = -1;
    }

    /// <summary>
    /// Gets the number of elements in the map.
    /// </summary>
    public int Count => this._count - this._freeCount;

    /// <summary>
    /// Gets the number of entries the map can hold before it grows. It doubles when an entry is added to a full map, and never shrinks.
    /// </summary>
    public int Capacity => this._nodes.Length;

    /// <summary>
    /// Gets or sets the value associated with the specified key. The setter adds the key if it is missing, and otherwise replaces its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="KeyNotFoundException">The key does not exist (getter only). Use <see cref="TryGetValue(TKey, out TValue)"/> to test instead
    /// of throwing.</exception>
    public TValue this[TKey key]
    {
        get
        {
            ref var value = ref this.FindValue(key);
            if (Unsafe.IsNullRef(ref value))
            {
                ThrowKeyNotFound();
            }

            return value;
        }

        set
        {
            this.TryInsert(key, value, true);
        }
    }

    /// <summary>
    /// Gets the internal node array, for iteration without an enumerator.
    /// </summary>
    /// <returns><c>Nodes</c>: the internal array. <c>SlotCount</c>: the number of slots to inspect, including those of removed entries.</returns>
    /// <remarks>
    /// Visit only indexes below <c>SlotCount</c> and skip slots for which <see cref="Node.IsInUse"/> returns <see langword="false"/>. Do not keep the
    /// array after adding an entry: growing the map replaces it.
    /// </remarks>
    public (Node[] Nodes, int SlotCount) UnsafeGetNodes()
        => (this._nodes, this._count);

    /// <summary>
    /// Adds an entry, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddOrUpdate(TKey key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Adds an entry if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the entry was added; <see langword="false"/> if the key already exists.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryAdd(TKey key, TValue value)
        => this.TryInsert(key, value, false);

    /// <summary>
    /// Determines whether the map contains the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(TKey key)
        => !Unsafe.IsNullRef(ref this.FindValue(key));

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
                if (nodes[i].next >= -1 &&
                    nodes[i].value is null)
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
    /// Attempts to get the value associated with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        ref var found = ref this.FindValue(key);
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
    public ref TValue GetValueRefOrAddDefault(TKey key, out bool exists)
    {
        if (key is null)
        {
            ThrowKeyNull();
        }

        var nodes = this._nodes;
        var hashCode = GetHashCode(key);
        ref var bucket = ref this.GetBucket(hashCode);
        var index = bucket - 1;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var existing = ref nodes[index];
            if (existing.hashCode == hashCode &&
                this.KeysEqual(existing.key, key))
            {
                exists = true;
                return ref existing.value;
            }

            index = existing.next;
        }

        int newIndex;
        if (this._freeCount > 0)
        {
            newIndex = this._freeList;
            this._freeList =
                StartOfFreeList - nodes[newIndex].next;
            this._freeCount--;
        }
        else
        {
            var count = this._count;
            if (count == nodes.Length)
            {
                this.Resize();
                nodes = this._nodes;
                bucket = ref this.GetBucket(hashCode);
            }

            newIndex = count;
            this._count = count + 1;
        }

        ref var node = ref nodes[newIndex];
        node.hashCode = hashCode;
        node.next = bucket - 1;
        node.key = key;
        node.value = default!;
        bucket = newIndex + 1;
        exists = false;
        return ref node.value;
    }

    /// <summary>
    /// Removes the entry with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(TKey key)
        => this.Remove(key, out _);

    /// <summary>
    /// Removes the entry with the specified key and returns its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the removed value if the key was found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public bool Remove(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (key is null)
        {
            ThrowKeyNull();
        }

        var hashCode = GetHashCode(key);
        ref var bucket = ref this.GetBucket(hashCode);
        var nodes = this._nodes;
        var previous = -1;
        var index = bucket - 1;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var node = ref nodes[index];
            if (node.hashCode == hashCode &&
                this.KeysEqual(node.key, key))
            {
                if (previous < 0)
                {
                    bucket = node.next + 1;
                }
                else
                {
                    nodes[previous].next = node.next;
                }

                value = node.value;
                node.next = StartOfFreeList - this._freeList;
                if (RuntimeHelpers.IsReferenceOrContainsReferences<TKey>())
                {
                    node.key = default!;
                }

                if (RuntimeHelpers.IsReferenceOrContainsReferences<TValue>())
                {
                    node.value = default!;
                }

                this._freeList = index;
                this._freeCount++;
                return true;
            }

            previous = index;
            index = node.next;
        }

        value = default;
        return false;
    }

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
        if (RuntimeHelpers.IsReferenceOrContainsReferences<Node>())
        {
            Array.Clear(this._nodes, 0, count);
        }

        this._count = 0;
        this._freeList = -1;
        this._freeCount = 0;
    }

    /// <summary>
    /// Returns a struct enumerator over the key-value pairs in unspecified order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<TKey, TValue>>
        IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator()
        => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this);

    /// <summary>
    /// Enumerates the key-value pairs of an <see cref="UnorderedMapSlim{TKey, TValue}"/> in unspecified order. Modifications are not detected; do not
    /// modify the map while enumerating.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>
    {
        // The node array and count are snapshotted; the map performs no version checks,
        // and mutating it during enumeration is undefined anyway, so this only removes
        // two dependent field loads per MoveNext.
        private readonly Node[] nodes;
        private readonly int count;
        private int index;

        internal Enumerator(UnorderedMapSlim<TKey, TValue> map)
        {
            this.nodes = map._nodes;
            this.count = map._count;
            this.index = 0;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.<br/>
        /// The value is undefined before the first call to <see cref="MoveNext"/> or after it returns <see langword="false"/>.
        /// </summary>
        public readonly KeyValuePair<TKey, TValue> Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                ref var node = ref this.nodes[this.index - 1];
                return new(node.key, node.value);
            }
        }

        object IEnumerator.Current
        {
            get
            {
                if (this.index == 0 ||
                    this.index == this.count + 1)
                {
                    ThrowInvalidEnumeratorState();
                }

                return this.Current;
            }
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; otherwise, <see langword="false"/>.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            var nodes = this.nodes;
            var count = this.count;
            var i = this.index;
            while ((uint)i < (uint)count)
            {
                i++;
                if (nodes[i - 1].next >= -1)
                {
                    this.index = i;
                    return true;
                }
            }

            this.index = count + 1;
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
            this.index = 0;
        }
    }

    // Returns the value slot itself, so a successful lookup needs no second
    // load and bounds check of the node array.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref TValue FindValue(TKey key)
    {
        if (key is null)
        {
            ThrowKeyNull();
        }

        var hashCode = GetHashCode(key);
        var nodes = this._nodes;
        var index = this.GetBucket(hashCode) - 1;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var node = ref nodes[index];
            if (node.hashCode == hashCode &&
                this.KeysEqual(node.key, key))
            {
                return ref node.value;
            }

            index = node.next;
        }

        return ref Unsafe.NullRef<TValue>();
    }

    private bool TryInsert(TKey key, TValue value, bool overwrite)
    {
        if (key is null)
        {
            ThrowKeyNull();
        }

        var nodes = this._nodes;
        var hashCode = GetHashCode(key);
        ref var bucket = ref this.GetBucket(hashCode);
        var index = bucket - 1;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var existing = ref nodes[index];
            if (existing.hashCode == hashCode &&
                this.KeysEqual(existing.key, key))
            {
                if (overwrite)
                {
                    existing.value = value;
                    return true;
                }

                return false;
            }

            index = existing.next;
        }

        int newIndex;
        if (this._freeCount > 0)
        {
            newIndex = this._freeList;
            this._freeList =
                StartOfFreeList - nodes[newIndex].next;
            this._freeCount--;
        }
        else
        {
            var count = this._count;
            if (count == nodes.Length)
            {
                this.Resize();
                nodes = this._nodes;
                bucket = ref this.GetBucket(hashCode);
            }

            newIndex = count;
            this._count = count + 1;
        }

        ref var node = ref nodes[newIndex];
        node.hashCode = hashCode;
        node.next = bucket - 1;
        node.key = key;
        node.value = value;
        bucket = newIndex + 1;
        return true;
    }

    private void Resize()
    {
        var oldSize = this._nodes.Length;
        if (oldSize >= MaximumCapacity)
        {
            ThrowMaximumCapacity();
        }

        var newSize = oldSize << 1;
        var newMask = newSize - 1;
        var count = this._count;
        var newNodes = new Node[newSize];
        Array.Copy(this._nodes, newNodes, count);

        var newBuckets = new int[newSize];

        // Resize is called only after all free nodes have been reused.
        for (var i = 0; i < count; i++)
        {
            ref var node = ref newNodes[i];
            var bucketIndex = (int)(node.hashCode & (uint)newMask);
            node.next = newBuckets[bucketIndex] - 1;
            newBuckets[bucketIndex] = i + 1;
        }

        // Publish only after the new table is completely built.
        this._nodes = newNodes;
        this._buckets = newBuckets;
        this._hashMask = newMask;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref int GetBucket(uint hashCode)
    {
        return ref this._buckets[hashCode & (uint)this._hashMask];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetHashCode(TKey key)
        => unchecked((uint)key.GetHashCode());

    /// <summary>
    /// Compares keys with <see cref="EqualityComparer{T}.Default"/>, avoiding its lookup in shared generic code.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool KeysEqual(TKey x, TKey y)
        => typeof(TKey).IsValueType
            ? EqualityComparer<TKey>.Default.Equals(x, y)
            : this._defaultComparer!.Equals(x, y);

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowKeyNull()
        => throw new ArgumentNullException("key");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowKeyNotFound()
        => throw new KeyNotFoundException();

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidEnumeratorState()
        => throw new InvalidOperationException(
            "Enumeration has either not started or has already finished.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowMaximumCapacity()
        => throw new InvalidOperationException(
            "The maximum capacity of the map has been reached.");
}
