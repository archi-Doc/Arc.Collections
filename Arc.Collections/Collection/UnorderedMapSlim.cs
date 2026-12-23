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
/// Provides a compact hash map for non-null keys.
/// </summary>
/// <typeparam name="TKey">The type of keys in the map. Keys must be non-null.</typeparam>
/// <typeparam name="TValue">The type of values in the map.</typeparam>
/// <remarks>
/// Keys are compared with <see cref="EqualityComparer{T}.Default"/> and hashed with <see cref="object.GetHashCode"/>;
/// custom comparers are not supported. Members that take a key throw <see cref="ArgumentNullException"/> for a <see langword="null"/> key.<br/>
/// TryAdd preserves existing values; AddOrUpdate and indexer assignment replace them. All access requires external synchronization
/// when a writer is present. Enumeration order is unspecified, and enumeration does not detect modifications.
/// </remarks>
public class UnorderedMapSlim<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
    where TKey : notnull
{
    private const int StartOfFreeList = -3;
    private const int MaximumCapacity = 1 << 30;

    /// <summary>
    /// Represents a node in the map.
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
        /// Determines whether the node currently holds an element.<br/>
        /// The result is meaningful only for indexes below the slot count returned by <see cref="UnsafeGetNodes"/>.
        /// </summary>
        /// <returns><see langword="true"/> if the node is in use; otherwise, <see langword="false"/>.</returns>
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
    /// Initializes an empty map with the specified minimum capacity.
    /// </summary>
    /// <param name="minimumCapacity">
    /// The minimum required capacity. It is rounded up to a power of two of at least <see cref="CollectionHelper.MinimumCapacity"/>.
    /// </param>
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
    /// Gets the number of allocated node slots. It doubles when an element is added while all slots are in use.
    /// </summary>
    public int Capacity => this._nodes.Length;

    /// <summary>
    /// Gets or sets the value associated with the specified key.<br/>
    /// Setting a value adds the key or replaces its existing value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <exception cref="KeyNotFoundException">The property is retrieved and <paramref name="key"/> does not exist.</exception>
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
    /// Gets direct access to the internal node array.<br/>
    /// Inspect only indexes below the returned slot count, and use <see cref="Node.IsInUse"/> to skip removed nodes.
    /// The array may be replaced when the map is resized; do not hold it across mutations.
    /// </summary>
    /// <returns>
    /// The internal node array and the slot count: the number of slots used since the map was created or last cleared, including removed ones.
    /// Slots at or above this count hold no elements.
    /// </returns>
    public (Node[] Nodes, int SlotCount) UnsafeGetNodes()
        => (this._nodes, this._count);

    /// <summary>
    /// Adds an element, or replaces the value when the key already exists.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddOrUpdate(TKey key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Attempts to add an element without overwriting an existing value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> if the element was added; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryAdd(TKey key, TValue value)
        => this.TryInsert(key, value, false);

    /// <summary>
    /// Determines whether the map contains the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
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
    /// <param name="value">When this method returns, the value associated with the key if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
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
    /// Gets a reference to the value associated with the specified key, adding a new entry
    /// with a default value when the key does not exist.<br/>
    /// The key is hashed and looked up once, unlike separate <c>TryGetValue</c> and <c>AddOrUpdate</c> calls.
    /// </summary>
    /// <param name="key">The key to look up or add.</param>
    /// <param name="exists">When this method returns, <see langword="true"/> if the key already existed; otherwise, <see langword="false"/>.</param>
    /// <returns>
    /// A reference to the value slot. Do not add or remove entries, or clear the map,
    /// while using the reference; these operations can invalidate it.
    /// </returns>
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
    /// Removes the element with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(TKey key)
        => this.Remove(key, out _);

    /// <summary>
    /// Removes the element with the specified key and returns its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the removed value if the key was found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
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
    /// Returns an allocation-free enumerator over the elements, in unspecified order.
    /// </summary>
    /// <returns>An enumerator for the collection.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<TKey, TValue>>
        IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator()
        => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this);

    /// <summary>
    /// Enumerates the elements without allocation when used directly.<br/>
    /// It does not detect modifications; do not modify the map during enumeration.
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
