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
/// Stores values by ordinal UTF-8 key content with span-based lookup.
/// </summary>
/// <typeparam name="TValue">The type of values in the map.</typeparam>
/// <remarks>
/// TryAdd preserves existing values; AddOrUpdate replaces them. Keys are compared without text validation or normalization.
/// Members that take an array key throw <see cref="ArgumentNullException"/> for a <see langword="null"/> key. Array keys are retained and span keys are copied only on insertion; stored arrays, including enumerated keys, must not be modified.
/// All access requires external synchronization when a writer is present.
/// Enumeration order is unspecified, and enumeration does not detect modifications.
/// </remarks>
public class Utf8UnorderedMap<TValue> : IEnumerable<KeyValuePair<byte[], TValue>>
{
    private const int StartOfFreeList = -3;
    private const int MaximumCapacity = 1 << 30;

    /// <summary>
    /// Represents a node in the map.
    /// </summary>
    public struct Node
    {
#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
        internal int hashCode;

        /// <summary>
        /// The next node index, or an encoded free-list link when the node is unused.
        /// </summary>
        internal int next;
        internal byte[] key;
        internal TValue value;
#pragma warning restore SA1307 // Accessible fields should begin with upper-case letter

        /// <summary>
        /// Gets the UTF-8 key stored in the node.
        /// </summary>
        public byte[] Key => this.key;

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
    /// Gets the number of allocated node slots. It doubles when an element is added while all slots are in use.
    /// </summary>
    public int Capacity => this._nodes.Length;

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8UnorderedMap{TValue}"/> class.
    /// </summary>
    /// <param name="minimumCapacity">
    /// The minimum required capacity. It is rounded up to a power of two of at least <see cref="CollectionHelper.MinimumCapacity"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumCapacity"/> is greater than 2^30 (1,073,741,824).</exception>
    public Utf8UnorderedMap(uint minimumCapacity = 0)
    {
        if (minimumCapacity > MaximumCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(minimumCapacity));
        }

        this.Initialize(minimumCapacity);
    }

    /// <summary>
    /// Gets or sets the value associated with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The value associated with <paramref name="key"/>.</returns>
    /// <exception cref="KeyNotFoundException">The key does not exist (getter only).</exception>
    public TValue this[byte[] key]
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
    /// Adds or updates a key/value pair.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void AddOrUpdate(byte[] key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Adds or updates a key/value pair.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void AddOrUpdate(ReadOnlySpan<byte> key, TValue value)
        => this.TryInsert(key, value, true);

    /// <summary>
    /// Attempts to add a key/value pair without overwriting an existing value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> if the element was added; otherwise, <see langword="false"/>.</returns>
    public bool TryAdd(byte[] key, TValue value)
        => this.TryInsert(key, value, false);

    /// <summary>
    /// Attempts to add a key/value pair without overwriting an existing value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> if the element was added; otherwise, <see langword="false"/>.</returns>
    public bool TryAdd(ReadOnlySpan<byte> key, TValue value)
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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(byte[] key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Determines whether the map contains the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(ReadOnlySpan<byte> key)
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
    /// Removes the element with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(byte[] key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.Remove(key.AsSpan());
    }

    /// <summary>
    /// Removes the element with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(ReadOnlySpan<byte> key)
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
                key.SequenceEqual(node.key))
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

                // Always clear the array reference when releasing a node.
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
    /// <param name="value">When this method returns, the associated value if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(byte[] key, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryGetValue(key.AsSpan(), out value);
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the associated value if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(ReadOnlySpan<byte> key, [MaybeNullWhen(false)] out TValue value)
    {
        ref var found = ref this.FindValue(key, GetHashCode(key));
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
    /// <param name="key">The key. A new entry retains this array.</param>
    /// <param name="exists">When this method returns, <see langword="true"/> if the key already existed; otherwise, <see langword="false"/>.</param>
    /// <returns>
    /// A reference to the value slot. Do not add or remove entries, or clear the map,
    /// while using the reference; these operations can invalidate it.
    /// </returns>
    public ref TValue GetValueRefOrAddDefault(byte[] key, out bool exists)
    {
        ArgumentNullException.ThrowIfNull(key);
        return ref this.GetValueRefOrAddDefault(key, out exists, key);
    }

    /// <summary>
    /// Gets a reference to the value associated with the specified key, adding a new entry
    /// with a default value when the key does not exist.<br/>
    /// The key is hashed and looked up once, and copied only when a new entry is added.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="exists">When this method returns, <see langword="true"/> if the key already existed; otherwise, <see langword="false"/>.</param>
    /// <returns>
    /// A reference to the value slot. Do not add or remove entries, or clear the map,
    /// while using the reference; these operations can invalidate it.
    /// </returns>
    public ref TValue GetValueRefOrAddDefault(ReadOnlySpan<byte> key, out bool exists)
        => ref this.GetValueRefOrAddDefault(key, out exists, null);

    [MemberNotNull(nameof(_buckets), nameof(_nodes))]
    private void Initialize(uint minimumCapacity)
    {
        var size = (int)CollectionHelper.CalculatePowerOfTwoCapacity(minimumCapacity);

        this._buckets = new int[size];
        this._nodes = new Node[size];
        this._freeList = -1;
    }

    private bool TryInsert(byte[] key, TValue value, bool overwrite)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryInsert(key, value, overwrite, key);
    }

    private bool TryInsert(ReadOnlySpan<byte> key, TValue value, bool overwrite, byte[]? originalKey = null)
    {
        var hash = GetHashCode(key);
        ref var found = ref this.FindValue(key, hash);
        if (!Unsafe.IsNullRef(ref found))
        {
            if (overwrite)
            {
                found = value;
            }

            return overwrite;
        }

        this.AddNew(originalKey ?? key.ToArray(), hash, value);
        return true;
    }

    private ref TValue GetValueRefOrAddDefault(ReadOnlySpan<byte> key, out bool exists, byte[]? originalKey)
    {
        var hash = GetHashCode(key);
        ref TValue found = ref this.FindValue(key, hash);
        if (!Unsafe.IsNullRef(ref found))
        {
            exists = true;
            return ref found;
        }

        exists = false;
        return ref this.AddNew(originalKey ?? key.ToArray(), hash, default!);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref TValue FindValue(ReadOnlySpan<byte> key, int hash)
    {
        var nodes = this._nodes;
        var index = this.GetBucket(hash) - 1;
        uint collisionCount = 0;
        while ((uint)index < (uint)nodes.Length)
        {
            ref var node = ref nodes[index];
            if (node.hashCode == hash && key.SequenceEqual(node.key))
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

    private ref TValue AddNew(byte[] key, int hash, TValue value)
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
    private ref int GetBucket(int hashCode)
    {
        var buckets = this._buckets;
        return ref buckets[hashCode & (buckets.Length - 1)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetHashCode(ReadOnlySpan<byte> key)
        => unchecked((int)XxHash3Slim.Hash64(key));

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
    /// Returns an enumerator for the map.
    /// </summary>
    /// <returns>An enumerator for the collection.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<KeyValuePair<byte[], TValue>> IEnumerable<KeyValuePair<byte[], TValue>>.GetEnumerator()
        => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this);

    /// <summary>
    /// Enumerates the elements of a <see cref="Utf8UnorderedMap{TValue}"/>.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<byte[], TValue>>
    {
        // The node array and count are snapshotted. Mutating the map during
        // enumeration is undefined behavior.
        private readonly Node[] _nodes;
        private readonly int _count;
        private int _index;
        private KeyValuePair<byte[], TValue> _current;

        internal Enumerator(Utf8UnorderedMap<TValue> map)
        {
            this._nodes = map._nodes;
            this._count = map._count;
            this._index = 0;
            this._current = default;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public KeyValuePair<byte[], TValue> Current => this._current;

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
