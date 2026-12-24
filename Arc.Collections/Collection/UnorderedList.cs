// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

#pragma warning disable SA1401

namespace Arc.Collections;

#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1615 // Element return value should be documented

/// <summary>
/// A resizable array in insertion order with index and span access. Comparable to <see cref="List{T}"/>.
/// </summary>
/// <typeparam name="T">The type of elements in the list.</typeparam>
/// <remarks>
/// <b>Use when:</b> You need a <c>List&lt;T&gt;</c>-like container that exposes its storage through <see cref="AsSpan"/> without
/// <c>CollectionsMarshal</c>, or that can be subclassed (the backing fields are protected). Use <see cref="OrderedList{T}"/> to keep the elements
/// sorted.<br/>
/// <b>Duplicates and nulls:</b> Both are allowed. Searches (<see cref="Contains(T)"/>, <see cref="IndexOf(T)"/>, <see cref="Remove(T)"/>) are linear
/// and use <see cref="EqualityComparer{T}.Default"/>.<br/>
/// <b>Complexity:</b> Appending is O(1) amortized; inserting or removing elsewhere shifts the following elements, O(n).<br/>
/// <b>Enumeration:</b> Adding, removing, or replacing elements through the list makes its enumerators throw <see cref="InvalidOperationException"/>.
/// Writes through <see cref="AsSpan"/> are not detected.<br/>
/// <b>Not provided:</b> <c>Sort</c>, <c>Find</c>, and other algorithm methods of <see cref="List{T}"/>. Use <see cref="MemoryExtensions"/> on
/// <see cref="AsSpan"/> instead.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var list = new UnorderedList&lt;int&gt;();
/// list.AddRange([3, 1, 2]);
/// list.AsSpan().Sort(); // Sorts the backing array in place.
/// Console.WriteLine(string.Join(", ", list)); // 1, 2, 3
/// </code>
/// </example>
public class UnorderedList<T> : IList<T>, IReadOnlyList<T>
{
    private const int DefaultCapacity = 4;

    /// <summary>
    /// The backing array. Only the first <see cref="Count"/> elements are in use.
    /// </summary>
    protected T[] items;

    /// <summary>
    /// The number of elements in use.
    /// </summary>
    protected int size;

    /// <summary>
    /// The modification counter used to invalidate enumerators.
    /// </summary>
    protected int version;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedList{T}"/> class that is empty. No array is allocated until an element is added.
    /// </summary>
    public UnorderedList()
    {
        this.items = Array.Empty<T>();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedList{T}"/> class that is empty and has the specified capacity.
    /// </summary>
    /// <param name="capacity">The number of elements the list can hold before it grows.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative or greater than
    /// <see cref="Array.MaxLength"/>.</exception>
    public UnorderedList(int capacity)
    {
        if (capacity < 0 || capacity > Array.MaxLength)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        this.items = capacity == 0 ? Array.Empty<T>() : new T[capacity];
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedList{T}"/> class with the elements of a sequence, in the same order.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedList(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection is ICollection<T> c)
        {
            var count = c.Count;
            if (count == 0)
            {
                this.items = Array.Empty<T>();
            }
            else
            {
                this.items = new T[count];
                c.CopyTo(this.items, 0);
                this.size = count;
            }
        }
        else
        {
            this.items = Array.Empty<T>();
            this.AddEach(collection);
        }
    }

    #region ICollection

    /// <summary>
    /// Gets the number of elements in the list.
    /// </summary>
    public int Count => this.size;

    /// <summary>
    /// Gets a value indicating whether the collection is read-only. Always <see langword="false"/>.
    /// </summary>
    public bool IsReadOnly => false;

    /// <summary>
    /// Adds an element to the end of the list. O(1) amortized.
    /// </summary>
    /// <param name="value">The element to add.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T value)
    {
        var size = this.size;
        var items = this.items;
        if ((uint)size < (uint)items.Length)
        {
            items[size] = value;
            this.size = size + 1;
            this.version++;
            return;
        }

        this.AddWithResize(value);
    }

    /// <summary>
    /// Adds the elements of the specified collection to the end of the list.
    /// </summary>
    /// <param name="collection">The collection whose elements are added. It may be this list.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public void AddRange(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);
        if (collection is ICollection<T> c)
        {
            var count = c.Count;
            if (count > 0)
            {
                var size = this.size;
                if (this.items.Length - size < count)
                {
                    this.Grow(size + count);
                }

                // Bulk copy; also safe when the collection is this instance, because the
                // source range [0, size) never overlaps the destination range [size, size + count).
                var destination = this.items;
                try
                {
                    c.CopyTo(destination, size);
                }
                catch when (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                {
                    // A source may write a prefix before throwing. Clear the uncommitted slots.
                    var end = size + count;
                    var firstUnused = Math.Clamp(this.size, size, end);
                    Array.Clear(destination, firstUnused, end - firstUnused);
                    throw;
                }

                this.size = size + count;
                this.version++;
            }
        }
        else
        {
            this.AddEach(collection);
        }
    }

    /// <summary>
    /// Adds the elements of the specified array to the end of the list.
    /// </summary>
    /// <param name="array">The array whose elements are added.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <remarks>This overload also disambiguates arrays, which convert to both
    /// <see cref="IEnumerable{T}"/> and <see cref="ReadOnlySpan{T}"/>.</remarks>
    public void AddRange(T[] array)
    {
        ArgumentNullException.ThrowIfNull(array);
        this.AddRange(new ReadOnlySpan<T>(array));
    }

    /// <summary>
    /// Adds the elements of the specified span to the end of the list.
    /// </summary>
    /// <param name="source">The elements to add. It may be a span over this list.</param>
    public void AddRange(ReadOnlySpan<T> source)
    {
        if (!source.IsEmpty)
        {
            var size = this.size;
            if (this.items.Length - size < source.Length)
            {
                this.Grow(size + source.Length);
            }

            source.CopyTo(this.items.AsSpan(size));
            this.size = size + source.Length;
            this.version++;
        }
    }

    /// <summary>
    /// Removes all elements from the list. The capacity is unchanged.
    /// </summary>
    public void Clear()
    {
        var size = this.size;
        if (size > 0)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            {
                Array.Clear(this.items, 0, size);
            }

            this.size = 0;
        }

        this.version++;
    }

    /// <summary>
    /// Determines whether the list contains the specified value, using <see cref="EqualityComparer{T}.Default"/>. O(n).
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns><see langword="true"/> if the value is found; otherwise, <see langword="false"/>.</returns>
    public bool Contains(T value) => this.IndexOf(value) >= 0;

    /// <summary>
    /// Copies the elements to an array.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="arrayIndex">The zero-based destination index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="arrayIndex"/> is negative.</exception>
    /// <exception cref="ArgumentException">The elements do not fit in <paramref name="array"/> from <paramref name="arrayIndex"/>.</exception>
    public void CopyTo(T[] array, int arrayIndex)
        => Array.Copy(this.items, 0, array, arrayIndex, this.size);

    /// <summary>
    /// Copies the elements to the beginning of an array.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The elements do not fit in <paramref name="array"/>.</exception>
    public void CopyTo(T[] array) => this.CopyTo(array, 0);

    /// <summary>
    /// Copies the elements to a new array.
    /// </summary>
    /// <returns>A new array containing the elements, or <see cref="Array.Empty{T}"/> if the list is empty.</returns>
    public T[] ToArray()
    {
        var size = this.size;
        if (size == 0)
        {
            return Array.Empty<T>();
        }

        var array = new T[size];
        Array.Copy(this.items, array, size);
        return array;
    }

    /// <summary>
    /// Removes the first occurrence of the specified value, using <see cref="EqualityComparer{T}.Default"/>. O(n).
    /// </summary>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(T value)
    {
        var index = this.IndexOf(value);
        if (index < 0)
        {
            return false;
        }

        this.RemoveAt(index);
        return true;
    }

    #endregion

    #region IList

    /// <summary>
    /// Gets or sets the element at the specified index.
    /// </summary>
    /// <param name="index">The zero-based index of the element.</param>
    /// <returns>The element at <paramref name="index"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public T this[int index]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if ((uint)index >= (uint)this.size)
            {
                ThrowIndexOutOfRange();
            }

            return this.items[index];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set
        {
            if ((uint)index >= (uint)this.size)
            {
                ThrowIndexOutOfRange();
            }

            this.items[index] = value;
            this.version++;
        }
    }

    /// <summary>
    /// Finds the first occurrence of the specified value, using <see cref="EqualityComparer{T}.Default"/>. O(n).
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns>The zero-based index of the first occurrence, or -1 if not found.</returns>
    public int IndexOf(T value)
        => Array.IndexOf(this.items, value, 0, this.size);

    /// <summary>
    /// Inserts an element at the specified index, shifting the following elements. O(n).
    /// </summary>
    /// <param name="index">The zero-based index of the new element. <see cref="Count"/> appends it.</param>
    /// <param name="item">The element to insert.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than <see cref="Count"/>.</exception>
    public void Insert(int index, T item)
    {
        var size = this.size;
        if ((uint)index > (uint)size)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (size == this.items.Length)
        {
            this.GrowForInsertion(index, size);
        }
        else if (index < size)
        {
            Array.Copy(this.items, index, this.items, index + 1, size - index);
        }

        this.items[index] = item;
        this.size = size + 1;
        this.version++;
    }

    /// <summary>
    /// Removes the element at the specified index, shifting the following elements. O(n).
    /// </summary>
    /// <param name="index">The zero-based index of the element to remove.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or not less than <see cref="Count"/>.</exception>
    public void RemoveAt(int index)
    {
        var size = this.size;
        if ((uint)index >= (uint)size)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        size--;
        if (index < size)
        {
            Array.Copy(this.items, index + 1, this.items, index, size - index);
        }

        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
        {
            this.items[size] = default!;
        }

        this.size = size;
        this.version++;
    }

    #endregion

    /// <summary>
    /// Gets or sets the number of elements the internal array can hold without resizing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The value is less than <see cref="Count"/> or greater than <see cref="Array.MaxLength"/>.
    /// </exception>
    public int Capacity
    {
        get
        {
            return this.items.Length;
        }

        set
        {
            if ((uint)value > (uint)Array.MaxLength || value < this.size)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            if (value == this.items.Length)
            {
                return;
            }

            if (value == 0)
            {
                this.items = Array.Empty<T>();
                return;
            }

            var newItems = new T[value];
            if (this.size > 0)
            {
                Array.Copy(this.items, 0, newItems, 0, this.size);
            }

            this.items = newItems;
        }
    }

    /// <summary>
    /// Reserves space for at least the specified number of elements, for example before a batch of additions.
    /// </summary>
    /// <param name="capacity">The minimum capacity, counting the elements already in the list. A smaller value than <see cref="Capacity"/> has no
    /// effect.</param>
    /// <returns>The capacity after the call. When the list grows, it at least doubles if possible, so the result can exceed
    /// <paramref name="capacity"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="capacity"/> is greater than <see cref="Array.MaxLength"/>.</exception>
    public int EnsureCapacity(int capacity)
    {
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        if (this.items.Length < capacity)
        {
            this.Grow(capacity);
        }

        return this.items.Length;
    }

    /// <summary>
    /// Releases unused capacity by reallocating the array to <see cref="Count"/> elements. Does nothing if the list is at least 90% full.
    /// </summary>
    public void TrimExcess()
    {
        var threshold = (int)(this.items.Length * 0.9);
        if (this.size < threshold)
        {
            this.Capacity = this.size;
        }
    }

    /// <summary>
    /// Gets a writable span over the elements, directly over the backing array.
    /// </summary>
    /// <returns>A span of <see cref="Count"/> elements.</returns>
    /// <remarks>
    /// Do not use the span after adding or removing elements or changing the capacity: it may refer to a discarded array. Writes through the span are
    /// not detected by enumerators.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> AsSpan() => new(this.items, 0, this.size);

    /// <summary>
    /// Gets a read-only span over the elements, directly over the backing array.
    /// </summary>
    /// <returns>A read-only span of <see cref="Count"/> elements.</returns>
    /// <remarks>
    /// Do not use the span after adding or removing elements or changing the capacity: it may refer to a discarded array.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<T> AsReadOnlySpan() => new(this.items, 0, this.size);

    #region Enumerator

    /// <summary>
    /// Returns a struct enumerator over the elements in index order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first element.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    /// <summary>
    /// Enumerates the elements of an <see cref="UnorderedList{T}"/>.
    /// </summary>
    /// <remarks>
    /// Adding, removing, or replacing elements through the list invalidates the enumerator;
    /// <see cref="MoveNext"/> and <see cref="IEnumerator.Reset"/> then throw <see cref="InvalidOperationException"/>.
    /// Writes through <see cref="AsSpan"/> are not detected.
    /// </remarks>
    public struct Enumerator : IEnumerator<T>
    {
        // The JIT keeps this struct in registers only while it has at most four fields and
        // no method that is not inlined takes its address, so MoveNext also ends the enumeration inline.
        private readonly UnorderedList<T> list;
        private readonly int version;
        private int index; // The index of the next element, or -1 after the end.
        private T current;

        internal Enumerator(UnorderedList<T> list)
        {
            this.list = list;
            this.version = list.version;
            this.index = 0;
            this.current = default!;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public readonly T Current => this.current;

        object? IEnumerator.Current
        {
            get
            {
                if (this.index <= 0)
                {
                    ThrowInvalidEnumeratorState();
                }

                return this.current;
            }
        }

        /// <summary>
        /// Releases the resources used by the enumerator. This is a no-op.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
        /// <exception cref="InvalidOperationException">The list was modified after the enumerator was created.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            var list = this.list;
            if (this.version != list.version)
            {
                ThrowVersionMismatch();
            }

            var index = this.index;
            if ((uint)index < (uint)list.size)
            {
                this.current = list.items[index];
                this.index = index + 1;
                return true;
            }

            this.index = -1;
            this.current = default!;
            return false;
        }

        void IEnumerator.Reset()
        {
            if (this.version != this.list.version)
            {
                ThrowVersionMismatch();
            }

            this.index = 0;
            this.current = default!;
        }

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowVersionMismatch()
            => throw new InvalidOperationException(
                "List was modified after the enumerator was instantiated.");

        [DoesNotReturn]
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInvalidEnumeratorState()
            => throw new InvalidOperationException(
                "Enumeration has either not started or has already finished.");
    }

    #endregion

    /// <summary>
    /// Adds the elements of a collection that does not support bulk copying.
    /// </summary>
    private void AddEach(IEnumerable<T> collection)
    {
        if (collection is IReadOnlyCollection<T> c)
        {// The count is only used to avoid repeated growth.
            var count = c.Count;
            if (this.items.Length - this.size < count)
            {
                this.Grow(this.size + count);
            }
        }

        foreach (var item in collection)
        {
            this.Add(item);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddWithResize(T value)
    {
        var size = this.size;
        this.Grow(size + 1);
        this.items[size] = value;
        this.size = size + 1;
        this.version++;
    }

    private void Grow(int min)
        => this.Capacity = this.GetNewCapacity(min);

    private void GrowForInsertion(int index, int size)
    {
        var newItems = new T[this.GetNewCapacity(size + 1)];
        if (index != 0)
        {
            Array.Copy(this.items, newItems, index);
        }

        if (index != size)
        {
            Array.Copy(this.items, index, newItems, index + 1, size - index);
        }

        this.items = newItems;
    }

    private int GetNewCapacity(int min)
    {
        if ((uint)min > (uint)Array.MaxLength)
        {
            ThrowCapacityExceeded();
        }

        var newCapacity = this.items.Length == 0
            ? DefaultCapacity
            : this.items.Length * 2;

        // The uint comparison also handles integer overflow from doubling.
        if ((uint)newCapacity > (uint)Array.MaxLength)
        {
            newCapacity = Array.MaxLength;
        }

        if (newCapacity < min)
        {
            newCapacity = min;
        }

        return newCapacity;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowIndexOutOfRange()
        => throw new ArgumentOutOfRangeException("index");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowCapacityExceeded()
        => throw new InvalidOperationException("The list has reached its maximum capacity.");
}
