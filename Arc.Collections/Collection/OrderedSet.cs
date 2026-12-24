// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

/// <summary>
/// A sorted set of unique elements, backed by <see cref="OrderedMap{TKey, TValue}"/> (a red-black tree). Comparable to <see cref="SortedSet{T}"/>.
/// </summary>
/// <typeparam name="T">The type of elements in the set.</typeparam>
/// <remarks>
/// <b>Use when:</b> You need unique elements in sort order with O(log n) insertion and removal, neighbor navigation, or range queries. Use
/// <see cref="OrderedMultiSet{T}"/> to keep duplicates and <see cref="UnorderedSet{T}"/> when order does not matter.<br/>
/// <b>Existing elements:</b> Adding one leaves the set unchanged and returns <see langword="false"/>.<br/>
/// <b>Order:</b> Ascending by <see cref="Comparer"/>, or descending when created with <c>reverse: true</c>. Elements are equal when the comparer
/// returns 0; <c>Equals</c> is not used.<br/>
/// <b>Null elements:</b> Supported, and ordered as null keys are in <see cref="OrderedMap{TKey, TValue}"/>.<br/>
/// <b>Nodes:</b> The set exposes the nodes of its underlying map; the element is <see cref="OrderedMap{TKey, TValue}.Node.Key"/>, and the node value
/// is unused. Pass only nodes of this set to node operations: ownership is not checked.<br/>
/// <b>Set operations:</b> <c>UnionWith</c>, <c>IntersectWith</c>, and similar methods are not provided, and <see cref="ISet{T}"/> is not
/// implemented.<br/>
/// <b>Enumeration:</b> In sort order, without allocation when <c>foreach</c> is used on the concrete type. Advancing an enumerator after the set is
/// modified throws <see cref="InvalidOperationException"/>.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var set = new OrderedSet&lt;int&gt;(new[] { 3, 1, 2 });
/// Console.WriteLine(set.Add(2)); // False: already present.
/// Console.WriteLine(string.Join(", ", set)); // 1, 2, 3
/// Console.WriteLine(set.GetLowerBound(2)!.Next!.Key); // 3
/// </code>
/// </example>
public class OrderedSet<T> : IEnumerable<T>
{
    private const byte DummyValue = 0;

    private readonly OrderedMap<T, byte> map;

    /// <summary>
    /// Initializes an empty set that uses the default comparer.
    /// </summary>
    /// <param name="reverse"><see langword="true"/> to sort in descending order.</param>
    public OrderedSet(bool reverse = false)
    {
        this.map = new OrderedMap<T, byte>(reverse);
    }

    /// <summary>
    /// Initializes an empty set with the specified comparer.
    /// </summary>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="Comparer{T}.Default"/>.</param>
    /// <param name="reverse"><see langword="true"/> to sort in descending order, that is, in the reverse of the comparer's order.</param>
    public OrderedSet(IComparer<T>? comparer, bool reverse = false)
    {
        this.map = new OrderedMap<T, byte>(comparer, reverse);
    }

    /// <summary>
    /// Initializes a set with the elements of a sequence, using the default comparer. Of equal elements, the first is kept.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <param name="reverse"><see langword="true"/> to sort in descending order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public OrderedSet(IEnumerable<T> collection, bool reverse = false)
        : this(collection, Comparer<T>.Default, reverse)
    {
    }

    /// <summary>
    /// Initializes a set with the elements of a sequence and the specified comparer. Of equal elements, the first is kept.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="Comparer{T}.Default"/>.</param>
    /// <param name="reverse"><see langword="true"/> to sort in descending order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public OrderedSet(IEnumerable<T> collection, IComparer<T>? comparer, bool reverse = false)
    {
        ArgumentNullException.ThrowIfNull(collection);

        this.map = new OrderedMap<T, byte>(comparer, reverse);

        foreach (var item in collection)
        {
            this.map.Add(item, DummyValue);
        }
    }

    /// <summary>
    /// Gets the number of elements in the set.
    /// </summary>
    public int Count => this.map.Count;

    /// <summary>
    /// Gets the comparer used to order elements.
    /// </summary>
    /// <remarks>See <see cref="OrderedMap{TKey, TValue}.Comparer"/> for how the default comparer is applied.</remarks>
    public IComparer<T> Comparer => this.map.Comparer;

    /// <summary>
    /// Gets a value indicating whether the set is sorted in descending order.
    /// </summary>
    public bool IsReversed => this.map.IsReversed;

    /// <summary>
    /// Gets the first node in sort order, or <see langword="null"/> if the set is empty.
    /// </summary>
    public OrderedMap<T, byte>.Node? FirstNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => this.map.First;
    }

    /// <summary>
    /// Gets the last node in sort order, or <see langword="null"/> if the set is empty.
    /// </summary>
    public OrderedMap<T, byte>.Node? LastNode
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => this.map.Last;
    }

    /// <summary>
    /// Adds an element if no equal element exists.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns><see langword="true"/> if the element was added; <see langword="false"/> if an equal element already exists (the stored element is
    /// kept).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Add(T item)
        => this.map.Add(item, DummyValue).NewlyAdded;

    /// <summary>
    /// Adds an element if no equal element exists, and returns the node that holds it.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns><c>Node</c>: the new node, or the existing node with an equal element. <c>NewlyAdded</c>: <see langword="true"/> if the element was
    /// added.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (OrderedMap<T, byte>.Node Node, bool NewlyAdded) AddNode(T item)
        => this.map.Add(item, DummyValue);

    /// <summary>
    /// Adds an element if no equal element exists, storing it in an unused node instead of allocating one.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <param name="reuse">A removed node. If it is still in use, it is left untouched and a new node is allocated. It is also left untouched when
    /// the element already exists.</param>
    /// <returns><c>Node</c>: the node that holds the element. <c>NewlyAdded</c>: <see langword="true"/> if the element was added.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (OrderedMap<T, byte>.Node Node, bool NewlyAdded) AddNode(T item, OrderedMap<T, byte>.Node reuse)
        => this.map.Add(item, DummyValue, reuse);

    /// <summary>
    /// Determines whether the set contains the specified element.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns><see langword="true"/> if the element is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(T? item)
        => this.map.ContainsKey(item);

    /// <summary>
    /// Finds the node that holds the specified element.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns>The matching node, whose <c>Key</c> is the stored element, or <see langword="null"/> if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OrderedMap<T, byte>.Node? FindNode(T? item)
        => this.map.FindNode(item);

    /// <summary>
    /// Removes the specified element.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(T? item)
        => this.map.Remove(item);

    /// <summary>
    /// Removes the specified node without searching for its element. An unused node is ignored.
    /// </summary>
    /// <param name="node">A node of this set. Ownership is not checked.</param>
    /// <remarks>
    /// The removed node becomes unused and can be reused with <see cref="AddNode(T, OrderedMap{T, byte}.Node)"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveNode(OrderedMap<T, byte>.Node node)
        => this.map.RemoveNode(node);

    /// <summary>
    /// Replaces the element stored in an active node and moves the node to its new sort position, keeping the same node object.
    /// </summary>
    /// <param name="node">An active node of this set.</param>
    /// <param name="key">The new element.</param>
    /// <returns><see langword="true"/> if the element was changed; <see langword="false"/> if the node is unused, <paramref name="key"/> compares
    /// equal to the current element (the stored element is kept), or another node already holds <paramref name="key"/>.</returns>
    /// <remarks>
    /// If the comparer throws, the set is unchanged.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SetNodeKey(OrderedMap<T, byte>.Node node, T key)
        => this.map.SetNodeKey(node, key);

    /// <summary>
    /// Removes all elements. Their nodes become unused and can be reused with <see cref="AddNode(T, OrderedMap{T, byte}.Node)"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
        => this.map.Clear();

    /// <summary>
    /// Copies the elements to an array, in sort order.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based destination index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than the array length.</exception>
    /// <exception cref="ArgumentException">The array is too small to hold the elements from <paramref name="index"/>.</exception>
    public void CopyTo(T[] array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);

        if ((uint)index > (uint)array.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (array.Length - index < this.Count)
        {
            throw new ArgumentException(
                "The destination array is too small.",
                nameof(array));
        }

        var enumerator = this.GetEnumerator();
        while (enumerator.MoveNext())
        {
            array[index++] = enumerator.Current;
        }
    }

    /// <summary>
    /// Gets the first node at or after the specified value in sort order. The value itself does not have to exist.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>In an ascending set, the node with the smallest element greater than or equal to <paramref name="value"/>; in a reversed set, the
    /// node with the largest element less than or equal to <paramref name="value"/>. <see langword="null"/> if none exists.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OrderedMap<T, byte>.Node? GetLowerBound(T? value)
        => this.map.GetLowerBound(value);

    /// <summary>
    /// Gets the last node at or before the specified value in sort order. The value itself does not have to exist.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>In an ascending set, the node with the largest element less than or equal to <paramref name="value"/>; in a reversed set, the node
    /// with the smallest element greater than or equal to <paramref name="value"/>. <see langword="null"/> if none exists.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public OrderedMap<T, byte>.Node? GetUpperBound(T? value)
        => this.map.GetUpperBound(value);

    /// <summary>
    /// Gets the first and last nodes of the inclusive range between two values. To visit the range, follow <c>Next</c> from <c>Lower</c> through
    /// <c>Upper</c>.
    /// </summary>
    /// <param name="lower">The bound that comes first in sort order (the larger value when the set is reversed).</param>
    /// <param name="upper">The bound that comes last in sort order (the smaller value when the set is reversed).</param>
    /// <returns><c>Lower</c>: the first node at or after <paramref name="lower"/>. <c>Upper</c>: the last node at or before <paramref name="upper"/>.
    /// Both are <see langword="null"/> if the range is empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public (OrderedMap<T, byte>.Node? Lower, OrderedMap<T, byte>.Node? Upper) GetRange(T? lower, T? upper)
        => this.map.GetRange(lower, upper);

    /// <summary>
    /// Checks the underlying red-black tree. O(n); intended for diagnostics.
    /// </summary>
    /// <returns><see langword="true"/> if the internal structure is valid; otherwise, <see langword="false"/>.</returns>
    public bool Validate()
        => this.map.Validate();

    #region Enumerator

    /// <summary>
    /// Returns a struct enumerator over the elements in sort order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator()
        => new(this.map);

    IEnumerator<T> IEnumerable<T>.GetEnumerator()
        => new Enumerator(this.map);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this.map);

    /// <summary>
    /// Enumerates elements in sort order.
    /// </summary>
    /// <remarks><see cref="IEnumerator.Reset"/> is not supported and throws <see cref="NotSupportedException"/>.</remarks>
    public struct Enumerator : IEnumerator<T>
    {
        private OrderedMap<T, byte>.KeyEnumerable.Enumerator enumerator;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Enumerator(OrderedMap<T, byte> map)
        {
            this.enumerator = map.Keys.GetEnumerator();
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public readonly T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => this.enumerator.Current;
        }

        object? IEnumerator.Current
        {
            get
            {
                this.enumerator.ValidateCurrent();
                return this.Current;
            }
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
        /// <exception cref="InvalidOperationException">The set was modified after the enumerator was created.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
            => this.enumerator.MoveNext();

        /// <summary>
        /// Releases the resources used by the enumerator. This is a no-op.
        /// </summary>
        public void Dispose()
        {
        }

        void IEnumerator.Reset()
            => throw new NotSupportedException();
    }

    #endregion
}
