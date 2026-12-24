// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

/// <summary>
/// A hash set that supports null elements, optional duplicates, and a custom comparer. Comparable to <see cref="HashSet{T}"/>.
/// </summary>
/// <typeparam name="T">The type of elements in the set.</typeparam>
/// <remarks>
/// <b>Use when:</b> You need a hash set with null elements or duplicates. Use <see cref="OrderedSet{T}"/> or <see cref="OrderedMultiSet{T}"/> for
/// sorted elements.<br/>
/// <b>Duplicates:</b> Allowed only when the set is created with <c>allowDuplicates: true</c>. <see cref="Remove(T)"/> then removes one matching
/// element.<br/>
/// <b>Null elements:</b> Supported, and never passed to the comparer.<br/>
/// <b>Set operations:</b> <c>UnionWith</c>, <c>IntersectWith</c>, and similar methods are not provided, and <see cref="ISet{T}"/> is not
/// implemented.<br/>
/// <b>Enumeration:</b> In unspecified order, without allocation when <c>foreach</c> is used on the concrete type. Advancing an enumerator after the
/// set is modified throws <see cref="InvalidOperationException"/>.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var set = new UnorderedSet&lt;string&gt;(StringComparer.OrdinalIgnoreCase);
/// Console.WriteLine(set.Add("a")); // True
/// Console.WriteLine(set.Add("A")); // False: equal according to the comparer.
/// Console.WriteLine(set.Contains("A")); // True
/// </code>
/// </example>
public sealed class UnorderedSet<T> : IEnumerable<T>
{
    private readonly UnorderedMap<T, byte> map;

    /// <summary>
    /// Initializes an empty set that uses the default comparer.
    /// </summary>
    /// <param name="allowDuplicates"><see langword="true"/> to let the set hold equal elements more than once.</param>
    public UnorderedSet(bool allowDuplicates = false)
        : this(0, null, allowDuplicates)
    {
    }

    /// <summary>
    /// Initializes an empty set with the specified capacity.
    /// </summary>
    /// <param name="capacity">The number of elements the set can hold before it grows, rounded up to a power of two (at least 4).</param>
    /// <param name="allowDuplicates"><see langword="true"/> to let the set hold equal elements more than once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative or greater than 2^30.</exception>
    public UnorderedSet(int capacity, bool allowDuplicates = false)
        : this(capacity, null, allowDuplicates)
    {
    }

    /// <summary>
    /// Initializes an empty set with the specified comparer.
    /// </summary>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <param name="allowDuplicates"><see langword="true"/> to let the set hold equal elements more than once.</param>
    public UnorderedSet(IEqualityComparer<T>? comparer, bool allowDuplicates = false)
        : this(0, comparer, allowDuplicates)
    {
    }

    /// <summary>
    /// Initializes an empty set with the specified capacity and comparer.
    /// </summary>
    /// <param name="capacity">The number of elements the set can hold before it grows, rounded up to a power of two (at least 4).</param>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <param name="allowDuplicates"><see langword="true"/> to let the set hold equal elements more than once.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative or greater than 2^30.</exception>
    public UnorderedSet(int capacity, IEqualityComparer<T>? comparer, bool allowDuplicates)
    {
        this.map = new UnorderedMap<T, byte>(capacity, comparer, allowDuplicates);
    }

    /// <summary>
    /// Initializes a set with the distinct elements of a sequence, using the default comparer.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedSet(IEnumerable<T> collection)
        : this(collection, null, false)
    {
    }

    /// <summary>
    /// Initializes a set with the distinct elements of a sequence, using the specified comparer.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedSet(IEnumerable<T> collection, IEqualityComparer<T>? comparer)
        : this(collection, comparer, false)
    {
    }

    /// <summary>
    /// Initializes a set with the elements of a sequence, using the default comparer.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <param name="allowDuplicates"><see langword="true"/> to keep duplicate elements; <see langword="false"/> to keep only distinct ones.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedSet(IEnumerable<T> collection, bool allowDuplicates)
        : this(collection, null, allowDuplicates)
    {
    }

    /// <summary>
    /// Initializes a set with the elements of a sequence, using the specified comparer.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <param name="comparer">The comparer to use, or <see langword="null"/> for <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <param name="allowDuplicates"><see langword="true"/> to keep duplicate elements; <see langword="false"/> to keep only distinct ones.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedSet(IEnumerable<T> collection, IEqualityComparer<T>? comparer, bool allowDuplicates)
    {
        ArgumentNullException.ThrowIfNull(collection);

        if (collection is UnorderedSet<T> set)
        {
            // Presize from the source's count, which is exact with the same comparer and only an upper bound with a different one
            // (as for ICollection<T> sources). Skip presizing when the source's duplicates must be merged,
            // since its count could then far exceed the result.
            var capacity = set.AllowDuplicates && !allowDuplicates ? 0 : set.Count;
            this.map = new UnorderedMap<T, byte>(capacity, comparer, allowDuplicates);

            // With the same comparer, the stored hash codes are reused and no element is probed.
            if (!this.map.TryCopyFrom(set.map))
            {
                foreach (var item in set)
                {
                    this.map.Add(item, 0);
                }
            }

            return;
        }

        this.map = new UnorderedMap<T, byte>(
            GetCollectionCount(collection),
            comparer,
            allowDuplicates);

        foreach (var item in collection)
        {
            this.map.Add(item, 0);
        }
    }

    /// <summary>
    /// Gets a value indicating whether duplicate elements are allowed.
    /// </summary>
    public bool AllowDuplicates => this.map.AllowDuplicates;

    /// <summary>
    /// Gets the number of elements in the set, including duplicates.
    /// </summary>
    public int Count => this.map.Count;

    /// <summary>
    /// Gets the number of elements the set can hold before it grows. It doubles when an element is added to a full set, and never shrinks.
    /// </summary>
    public int Capacity => this.map.Capacity;

    /// <summary>
    /// Gets the comparer used for non-null elements.
    /// </summary>
    public IEqualityComparer<T> Comparer => this.map.Comparer;

    /// <summary>
    /// Adds an element.
    /// </summary>
    /// <param name="item">The element, which may be <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the element was added; <see langword="false"/> if an equal element already exists and duplicates are not
    /// allowed.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Add(T? item)
        => this.map.Add(item, 0).NewlyAdded;

    /// <summary>
    /// Determines whether the set contains the specified element.
    /// </summary>
    /// <param name="item">The element.</param>
    /// <returns><see langword="true"/> if the element is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Contains(T? item)
        => this.map.ContainsKey(item);

    /// <summary>
    /// Removes one element equal to the specified element. When duplicates exist, which one is removed is unspecified.
    /// </summary>
    /// <param name="item">The element, which may be <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(T? item)
        => this.map.Remove(item);

    /// <summary>
    /// Removes all elements from the set. The capacity is unchanged.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Clear()
        => this.map.Clear();

    /// <summary>
    /// Copies the elements to a new array, in unspecified order.
    /// </summary>
    /// <returns>A new array with the elements, or an empty array if the set is empty.</returns>
    public T[] ToArray()
    {
        if (this.Count == 0)
        {
            return Array.Empty<T>();
        }

        var array = new T[this.Count];
        this.CopyTo(array, 0);
        return array;
    }

    /// <summary>
    /// Copies the elements to the specified array.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than the length of <paramref name="array"/>.</exception>
    /// <exception cref="ArgumentException">The destination array is too small.</exception>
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

        foreach (var item in this.map.Keys)
        {
            array[index++] = item;
        }
    }

    /// <summary>
    /// Returns a struct enumerator over the elements in unspecified order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public UnorderedMap<T, byte>.KeyEnumerable.Enumerator GetEnumerator()
        => this.map.Keys.GetEnumerator();

    IEnumerator<T> IEnumerable<T>.GetEnumerator()
        => this.map.Keys.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator()
        => this.map.Keys.GetEnumerator();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetCollectionCount(IEnumerable<T> collection)
    {
        if (collection is ICollection<T> collection1)
        {
            return collection1.Count;
        }

        if (collection is IReadOnlyCollection<T> collection2)
        {
            return collection2.Count;
        }

        return 0;
    }
}
