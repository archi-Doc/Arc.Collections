// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1315 // Parameters should match inherited names (the IList<T> members take positions, not indexes)

/// <summary>
/// A ring buffer whose elements are addressed by a stable <b>position</b> instead of a zero-based index, and whose window slides forward as elements
/// at the head are removed.
/// </summary>
/// <typeparam name="T">The type of the elements. It must be a reference type, because <see langword="null"/> marks an empty slot.</typeparam>
/// <remarks>
/// <b>Use when:</b> Items are appended in order, looked up by the number <see cref="Add(T)"/> returned, and removed in roughly the same order, for
/// example in the send window of a sequenced protocol. For a plain FIFO queue use <see cref="CircularQueue{T}"/> or <see cref="Queue{T}"/>.<br/>
/// <b>Positions:</b> <see cref="Add(T)"/> returns the position of the new element, which identifies it until it is removed. Positions increase by one
/// per element, from 0 to <see cref="int.MaxValue"/>, and then wrap around to 0. Valid positions are from <see cref="StartPosition"/> up to, but not
/// including, <see cref="StartPosition"/> + <see cref="Capacity"/>, modulo 2^31.<br/>
/// <b>Holes:</b> Removing the first element slides the window forward. Removing any other element leaves a hole that occupies a slot until the window
/// slides past it. <see cref="UsedSlotCount"/> includes holes; enumeration, <see cref="ToArray"/>, and <c>CopyTo</c> skip them.<br/>
/// <b>Full list:</b> The capacity does not grow automatically. <see cref="Add(T)"/> returns -1 when no slot is free; call <see cref="Resize(int)"/>
/// to enlarge the list.<br/>
/// <b>Number of elements:</b> <c>Count</c> is implemented explicitly: use <c>((ICollection&lt;T&gt;)list).Count</c> for the elements without
/// holes.<br/>
/// <b>IList members take positions:</b> This applies to the indexer, <see cref="IndexOf(T)"/>, <see cref="Insert(int, T)"/>, and
/// <see cref="RemoveAt(int)"/>. <see cref="Insert(int, T)"/> overwrites a slot instead of shifting elements. Code that passes indexes from 0 to
/// <c>Count - 1</c>, including LINQ operators such as <c>First</c>, <c>Last</c>, <c>ElementAt</c>, and <c>Skip</c>, returns wrong elements or throws
/// unless <see cref="StartPosition"/> is 0 and there are no holes. Enumerate the list or call <see cref="ToArray"/> instead.<br/>
/// <b>Null elements:</b> Rejected with <see cref="ArgumentNullException"/>.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access. <see cref="GetFirstOrDefault"/> is a
/// write, because it can slide the window.
/// </remarks>
/// <example>
/// <code>
/// var window = new SlidingList&lt;string&gt;(3);
/// var a = window.Add("a"); // 0
/// var b = window.Add("b"); // 1
/// window.Add("c"); // 2
/// Console.WriteLine(window.Add("d")); // -1: the list is full.
///
/// window.TryRemoveAt(b); // Leaves a hole at position 1.
/// window.TryRemoveAt(a); // Removes the head and slides past the hole.
/// Console.WriteLine(window.StartPosition); // 2
/// Console.WriteLine(window.Add("d")); // 3
/// Console.WriteLine(window[3]); // d (the argument is a position)
/// </code>
/// </example>
public class SlidingList<T> : IList<T>, IReadOnlyList<T>
    where T : class
{
    private const int PositionMask = 0x7FFFFFFF;

    /// <summary>
    /// Initializes a new instance of the <see cref="SlidingList{T}"/> class with the specified capacity.
    /// </summary>
    /// <param name="capacity">The number of slots. The list does not grow automatically; use <see cref="Resize(int)"/> to change the
    /// capacity.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public SlidingList(int capacity)
    {
        if (capacity < 0)
        {
            throw ThrowHelper.CapacityOutOfRange();
        }

        this.items = capacity == 0 ? Array.Empty<T?>() : new T?[capacity];
    }

    #region FieldAndProperty

    private T?[] items;
    private int startPosition; // The position of items[headIndex] (always masked, 0..PositionMask).
    private int headIndex; // The head index in items (the first used item).
    private int consumed; // The number of slots (including holes) occupied from headIndex.
    private int count; // The number of live (non-null) elements.
    private int version;

    /// <summary>
    /// Gets the first valid position: that of the first slot in use, or, when no slot is in use, the position the next added element will receive.
    /// </summary>
    public int StartPosition => this.startPosition;

    /// <summary>
    /// Gets the position that <see cref="Add(T)"/> will return next if <see cref="CanAdd"/> is <see langword="true"/>: <see cref="StartPosition"/> +
    /// <see cref="UsedSlotCount"/>, modulo 2^31.
    /// </summary>
    public int EndPosition => PositionMask & (this.startPosition + this.consumed);

    /// <summary>
    /// Gets the number of slots, which is the maximum number of elements and the size of the window of valid positions.
    /// </summary>
    public int Capacity => this.items.Length;

    /// <summary>
    /// Gets the number of slots in use, counting both elements and the holes left by removed elements. It never exceeds <see cref="Capacity"/>.
    /// </summary>
    public int UsedSlotCount => this.consumed;

    /// <summary>
    /// Gets a value indicating whether a slot is free, that is, whether <see cref="Add(T)"/> will succeed.
    /// </summary>
    /// <remarks>
    /// Holes are not free slots. They are released when the window slides past them (<see cref="Slide"/> does this, and so do removing the element at
    /// <see cref="StartPosition"/> and <see cref="GetFirstOrDefault"/>), or by <see cref="Clear"/>.
    /// </remarks>
    public bool CanAdd => this.consumed < this.items.Length;

    /// <summary>
    /// Gets the number of live elements, excluding the holes counted by <see cref="UsedSlotCount"/>.
    /// </summary>
    int ICollection<T>.Count => this.count;

    /// <summary>
    /// Gets the number of live elements, excluding the holes counted by <see cref="UsedSlotCount"/>.
    /// </summary>
    int IReadOnlyCollection<T>.Count => this.count;

    #endregion

    /// <summary>
    /// Gets the first element, after sliding the window past any leading holes.
    /// </summary>
    /// <returns>The first element, or <see langword="null"/> if the list has no elements.</returns>
    /// <remarks>
    /// <b>This method can modify the list:</b> dropping leading holes advances <see cref="StartPosition"/> and invalidates enumerators.
    /// </remarks>
    public T? GetFirstOrDefault()
    {
        if (this.consumed == 0)
        {
            return null;
        }

        this.Slide();
        return this.items[this.headIndex];
    }

    /// <summary>
    /// Copies the elements to a new array in position order, skipping holes. O(n).
    /// </summary>
    /// <returns>A new array with the elements, or an empty array if there are none. Array indexes do not correspond to positions.</returns>
    public T[] ToArray()
    {
        var count = this.count;
        if (count == 0)
        {
            return Array.Empty<T>();
        }

        var array = new T[count];
        this.CopyLiveItems(array, 0, count);
        return array;
    }

    /// <summary>
    /// Changes the capacity, keeping every element and its position. O(n).
    /// </summary>
    /// <param name="capacity">The new capacity. It must be at least <see cref="UsedSlotCount"/>.</param>
    /// <returns><see langword="true"/> if the list now has the requested capacity; <see langword="false"/> if <paramref name="capacity"/> is smaller
    /// than <see cref="UsedSlotCount"/>, in which case nothing is changed.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative.</exception>
    public bool Resize(int capacity)
    {
        if (capacity < 0)
        {
            throw ThrowHelper.CapacityOutOfRange();
        }

        var items = this.items;
        if (items.Length == capacity)
        {// Identical
            return true;
        }
        else if (this.consumed > capacity)
        {
            return false;
        }

        var array = capacity == 0 ? Array.Empty<T?>() : new T?[capacity];
        CopyWindow(items, this.headIndex, this.consumed, array, 0);
        this.items = array;
        this.headIndex = 0; // startPosition is unchanged: it still designates items[0].
        this.version++;
        return true;
    }

    /// <summary>
    /// Slides the window past the holes at its head, freeing their slots for <see cref="Add(T)"/>. Calling it is rarely necessary, because removing
    /// the first element does the same.
    /// </summary>
    /// <returns>The number of slots freed; 0 if the first slot holds an element or no slot is in use.</returns>
    /// <remarks>
    /// The skipped positions become invalid. A nonzero result invalidates enumerators.
    /// </remarks>
    public int Slide()
    {
        var consumed = this.consumed;
        if (consumed == 0)
        {
            return 0;
        }

        var items = this.items;
        var length = items.Length;
        var i = this.headIndex;
        var n = 0;
        while (items[i] is null)
        {
            if (++i == length)
            {
                i = 0;
            }

            if (++n == consumed)
            {
                break;
            }
        }

        if (n == 0)
        {
            return 0;
        }

        this.headIndex = i;
        this.startPosition = PositionMask & (this.startPosition + n);
        this.consumed = consumed - n;
        this.version++;
        return n;
    }

    /// <summary>
    /// Adds an element after the last slot in use, at <see cref="EndPosition"/>.
    /// </summary>
    /// <param name="value">The element to add.</param>
    /// <returns>The position of the new element, to be passed to <see cref="GetOrDefault(int)"/> or <see cref="TryRemoveAt(int)"/>; or -1 if the list
    /// is full (see <see cref="CanAdd"/>).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    public int Add(T value)
    {
        if (value is null)
        {
            throw ThrowHelper.ValueNull();
        }

        var consumed = this.consumed;
        var items = this.items;
        if (consumed >= items.Length)
        {// No space
            return -1;
        }

        // Unsigned, because headIndex + consumed can exceed int.MaxValue when the capacity is above 2^30.
        var i = (uint)this.headIndex + (uint)consumed;
        if (i >= (uint)items.Length)
        {
            i -= (uint)items.Length;
        }

        items[i] = value;
        this.consumed = consumed + 1;
        this.count++;
        this.version++;
        return PositionMask & (this.startPosition + consumed);
    }

    /// <summary>
    /// Removes the element at the specified position. Removing the first element slides the window; removing any other element leaves a hole.
    /// </summary>
    /// <param name="position">The position of the element, as returned by <see cref="Add(T)"/>.</param>
    /// <returns><see langword="true"/> if an element was removed; <see langword="false"/> if <paramref name="position"/> is outside the window or its
    /// slot is empty.</returns>
    public bool TryRemoveAt(int position)
    {
        var offset = this.PositionToOffset(position);
        if (offset < 0)
        {
            return false;
        }

        var index = this.OffsetToIndex(offset);
        if (this.items[index] is null)
        {
            return false;
        }

        this.items[index] = null;
        this.count--;
        this.version++;
        if (offset == 0)
        {
            this.Slide();
        }

        return true;
    }

    /// <summary>
    /// Gets the element at the specified position.
    /// </summary>
    /// <param name="position">The position of the element, as returned by <see cref="Add(T)"/>.</param>
    /// <returns>The element, or <see langword="null"/> if <paramref name="position"/> is outside the window or its slot is empty.</returns>
    public T? GetOrDefault(int position)
    {
        var offset = this.PositionToOffset(position);
        return offset < 0 ? null : this.items[this.OffsetToIndex(offset)];
    }

    /// <summary>
    /// Stores an element at the specified position, replacing any element there. The position can be anywhere in the window, including holes and
    /// slots not used yet.
    /// </summary>
    /// <param name="position">The position of the slot.</param>
    /// <param name="value">The element to store.</param>
    /// <returns><see langword="true"/> if the element was stored; <see langword="false"/> if <paramref name="position"/> is outside the
    /// window.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Storing at or beyond <see cref="EndPosition"/> extends the slots in use and leaves any slots in between as holes.
    /// </remarks>
    public bool TrySet(int position, T value)
    {
        if (value is null)
        {
            throw ThrowHelper.ValueNull();
        }

        var offset = this.PositionToOffset(position);
        if (offset < 0)
        {
            return false;
        }

        var index = this.OffsetToIndex(offset);
        if (this.items[index] is null)
        {
            this.count++;
        }

        this.items[index] = value;
        if (offset >= this.consumed)
        {
            this.consumed = offset + 1;
        }

        this.version++;
        return true;
    }

    /// <summary>
    /// Converts a position into an offset from <see cref="StartPosition"/>.
    /// </summary>
    /// <param name="position">The position to convert.</param>
    /// <returns>The offset in the range <c>[0, Capacity)</c>, or <c>-1</c> if <paramref name="position"/> is outside the window.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int PositionToOffset(int position)
    {
        if (position < 0)
        {
            return -1;
        }

        // (position - startPosition) modulo 2^31. Always non-negative.
        var offset = PositionMask & (position - this.startPosition);
        return offset < this.items.Length ? offset : -1;
    }

    /// <summary>
    /// Converts an offset from <see cref="StartPosition"/> into an index in <see cref="items"/>.
    /// </summary>
    /// <param name="offset">The offset, which must be in the range <c>[0, Capacity)</c>.</param>
    /// <returns>The corresponding index in <see cref="items"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int OffsetToIndex(int offset)
    {
        // Unsigned, because headIndex + offset can exceed int.MaxValue when the capacity is above 2^30.
        var index = (uint)this.headIndex + (uint)offset;
        var length = (uint)this.items.Length;
        return (int)(index < length ? index : index - length);
    }

    private void CopyLiveItems(T[] array, int arrayIndex, int count)
    {
        if (count == this.consumed)
        {
            CopyWindow(this.items, this.headIndex, count, array!, arrayIndex);
            return;
        }

        var source = this.items;
        var length = source.Length;
        var i = this.headIndex;
        var j = arrayIndex;
        for (var remaining = this.consumed; remaining > 0; remaining--)
        {
            var item = source[i];
            if (++i == length)
            {
                i = 0;
            }

            if (item is not null)
            {
                array[j++] = item;
                if (j - arrayIndex == count)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Copies a window of a ring buffer to a destination array in one or two block copies.
    /// </summary>
    /// <param name="source">The ring buffer to copy from.</param>
    /// <param name="head">The index in <paramref name="source"/> at which the window starts.</param>
    /// <param name="consumed">The number of slots to copy. It must not exceed the length of either array.</param>
    /// <param name="destination">The array to copy to.</param>
    /// <param name="destinationIndex">The index at which copying begins.</param>
    private static void CopyWindow(T?[] source, int head, int consumed, T?[] destination, int destinationIndex)
    {
        if (consumed == 0)
        {
            return;
        }

        var first = source.Length - head;
        if (first >= consumed)
        {
            Array.Copy(source, head, destination, destinationIndex, consumed);
        }
        else
        {
            Array.Copy(source, head, destination, destinationIndex, first);
            Array.Copy(source, 0, destination, destinationIndex + first, consumed - first);
        }
    }

    #region ICollection

    /// <summary>
    /// Gets a value indicating whether the <see cref="SlidingList{T}"/> is read-only. Always <see langword="false"/>.
    /// </summary>
    public bool IsReadOnly => false;

    /// <summary>
    /// Removes all elements from the <see cref="SlidingList{T}"/>.
    /// </summary>
    /// <remarks>The empty window starts at the former <see cref="EndPosition"/>. Earlier positions become invalid
    /// and are not reused until the 31-bit position counter wraps around.</remarks>
    public void Clear()
    {
        var first = Math.Min(this.consumed, this.items.Length - this.headIndex);
        Array.Clear(this.items, this.headIndex, first);
        if (first < this.consumed)
        {
            Array.Clear(this.items, 0, this.consumed - first);
        }

        this.startPosition = PositionMask & (this.startPosition + this.consumed);
        this.headIndex = 0;
        this.consumed = 0;
        this.count = 0;
        this.version++;
    }

    /// <summary>
    /// Determines whether an element is in the <see cref="SlidingList{T}"/>, using <see cref="EqualityComparer{T}.Default"/>.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns><see langword="true"/> if <paramref name="value"/> is found; otherwise, <see langword="false"/>.
    /// A <see langword="null"/> argument always returns <see langword="false"/>.</returns>
    public bool Contains(T value) => this.IndexOf(value) >= 0;

    /// <summary>
    /// Copies the live elements to an array, in order from <see cref="StartPosition"/>, skipping holes.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="array">The one-dimensional array that is the destination of the copied elements.</param>
    /// <param name="arrayIndex">The zero-based index in <paramref name="array"/> at which copying begins.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="arrayIndex"/> is negative or greater than the length of <paramref name="array"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="array"/> has fewer than <see cref="ICollection{T}.Count"/> elements
    /// available from <paramref name="arrayIndex"/>.</exception>
    public void CopyTo(T[] array, int arrayIndex)
    {
        if (array is null)
        {
            throw ThrowHelper.ArrayNull();
        }

        if ((uint)arrayIndex > (uint)array.Length)
        {
            throw ThrowHelper.ArrayIndexOutOfRange();
        }

        var count = this.count;
        if (array.Length - arrayIndex < count)
        {
            throw ThrowHelper.ArrayTooSmall();
        }

        if (count > 0)
        {
            this.CopyLiveItems(array, arrayIndex, count);
        }
    }

    /// <summary>
    /// Copies the live elements to the beginning of an array, in order from <see cref="StartPosition"/>, skipping holes.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="array">The one-dimensional array that is the destination of the copied elements.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="array"/> has fewer than <see cref="ICollection{T}.Count"/> elements.</exception>
    public void CopyTo(T[] array) => this.CopyTo(array, 0);

    /// <summary>
    /// Removes the first occurrence of a value, searching from <see cref="StartPosition"/> with <see cref="EqualityComparer{T}.Default"/>.
    /// The element is removed as with <see cref="TryRemoveAt(int)"/>, so a hole is left unless it is at <see cref="StartPosition"/>.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> if an element was removed; <see langword="false"/> if <paramref name="value"/> is
    /// not found or is <see langword="null"/>.</returns>
    public bool Remove(T value)
    {
        var position = this.IndexOf(value);
        return position >= 0 && this.TryRemoveAt(position);
    }

    /// <summary>
    /// Adds an element at <see cref="EndPosition"/>. The element is silently dropped if the list is full;
    /// use <see cref="Add(T)"/> to detect that case.
    /// </summary>
    /// <param name="item">The value to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    void ICollection<T>.Add(T item)
    {
        if (item is null)
        {
            throw ThrowHelper.ItemNull();
        }

        this.Add(item);
    }

    #endregion

    #region IList

    /// <summary>
    /// Gets or sets the element at the specified position. The parameter is a position, not a zero-based index.
    /// </summary>
    /// <param name="position">The position of the element.</param>
    /// <returns>The element at <paramref name="position"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is outside the window, or, when getting,
    /// the slot is empty. Use <see cref="GetOrDefault(int)"/> or <see cref="TrySet(int, T)"/> to test instead of throwing.</exception>
    /// <exception cref="ArgumentNullException">The value being set is <see langword="null"/>.</exception>
    public T this[int position]
    {
        get
        {
            return this.GetOrDefault(position) ?? throw ThrowHelper.PositionOutOfRange();
        }

        set
        {
            if (!this.TrySet(position, value))
            {
                throw ThrowHelper.PositionOutOfRange();
            }
        }
    }

    /// <summary>
    /// Searches from <see cref="StartPosition"/> and returns the position of the first occurrence of a value,
    /// using <see cref="EqualityComparer{T}.Default"/>. The result is a position, not a zero-based index.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns>The position of the first occurrence of <paramref name="value"/>, or <c>-1</c> if it is not found
    /// or <paramref name="value"/> is <see langword="null"/>.</returns>
    public int IndexOf(T value)
    {
        if (value is null)
        {
            return -1;
        }

        var items = this.items;
        var length = items.Length;
        var consumed = this.consumed;
        var i = this.headIndex;
        var comparer = EqualityComparer<T>.Default;
        for (var offset = 0; offset < consumed; offset++)
        {
            var item = items[i];
            if (++i == length)
            {
                i = 0;
            }

            if (item is not null && comparer.Equals(item, value))
            {
                return PositionMask & (this.startPosition + offset);
            }
        }

        return -1;
    }

    /// <summary>
    /// Stores an element at the specified position. The parameter is a position, not a zero-based index.
    /// Unlike the usual <see cref="IList{T}.Insert(int, T)"/> contract, this overwrites the slot and does not shift
    /// the subsequent elements; it is <see cref="TrySet(int, T)"/> with an exception instead of a <see langword="false"/> result.
    /// </summary>
    /// <param name="position">The position at which the item is stored.</param>
    /// <param name="item">The object to store.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is outside the window.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="item"/> is <see langword="null"/>.</exception>
    public void Insert(int position, T item)
    {
        if (item is null)
        {
            throw ThrowHelper.ItemNull();
        }

        this[position] = item;
    }

    /// <summary>
    /// Removes the element at the specified position. The parameter is a position, not a zero-based index;
    /// it is <see cref="TryRemoveAt(int)"/> with an exception instead of a <see langword="false"/> result.
    /// </summary>
    /// <param name="position">The position of the element to remove.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is outside the window, or the slot is already empty.</exception>
    public void RemoveAt(int position)
    {
        if (!this.TryRemoveAt(position))
        {
            throw ThrowHelper.PositionOutOfRange();
        }
    }

    #endregion

    #region Enumerator

    /// <summary>
    /// Returns a struct enumerator over the elements in position order, skipping holes, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first element.</returns>
    public Enumerator GetEnumerator() => new Enumerator(this);

    /// <inheritdoc cref="GetEnumerator"/>
    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);

    /// <inheritdoc cref="GetEnumerator"/>
    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    /// <summary>
    /// Enumerates the elements of a <see cref="SlidingList{T}"/> in position order, skipping holes.
    /// </summary>
    public struct Enumerator : IEnumerator<T>, IEnumerator
    {
        private readonly SlidingList<T> list;
        private readonly int version;
        private int index; // The index in items.
        private int remaining; // The number of slots left to scan.
        private T? current;

        /// <summary>
        /// Initializes a new instance of the <see cref="Enumerator"/> struct.
        /// </summary>
        /// <param name="list">The list to enumerate.</param>
        internal Enumerator(SlidingList<T> list)
        {
            this.list = list;
            this.index = list.headIndex;
            this.remaining = list.consumed;
            this.version = list.version;
            this.current = null;
        }

        /// <summary>
        /// Releases the resources used by the enumerator. This is a no-op.
        /// </summary>
        public void Dispose()
        {
        }

        /// <summary>
        /// Advances the enumerator to the next live element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator moved to the next element; <see langword="false"/> if it passed the end.</returns>
        /// <exception cref="InvalidOperationException">The list was modified after the enumerator was created.</exception>
        public bool MoveNext()
        {
            var list = this.list;
            if (this.version != list.version)
            {
                throw ThrowHelper.VersionMismatch();
            }

            var items = list.items;
            var length = items.Length;
            var i = this.index;
            var remaining = this.remaining;
            while (remaining > 0)
            {
                var item = items[i];
                if (++i == length)
                {
                    i = 0;
                }

                remaining--;
                if (item is not null)
                {
                    this.index = i;
                    this.remaining = remaining;
                    this.current = item;
                    return true;
                }
            }

            this.index = i;
            this.remaining = 0;
            this.current = null;
            return false;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        /// <remarks>The value is undefined before the first <see cref="MoveNext"/> and after it returns <see langword="false"/>.</remarks>
        public T Current => this.current!;

        /// <inheritdoc cref="Current"/>
        object IEnumerator.Current
        {
            get
            {
                if (this.version != this.list.version)
                {
                    throw ThrowHelper.VersionMismatch();
                }

                return this.current ?? throw new InvalidOperationException("The enumerator is not positioned on an element.");
            }
        }

        /// <summary>
        /// Sets the enumerator back to its initial position, before the first element.
        /// </summary>
        /// <exception cref="InvalidOperationException">The list was modified after the enumerator was created.</exception>
        void IEnumerator.Reset()
        {
            if (this.version != this.list.version)
            {
                throw ThrowHelper.VersionMismatch();
            }

            this.index = this.list.headIndex;
            this.remaining = this.list.consumed;
            this.current = null;
        }
    }

    #endregion

    /// <summary>
    /// Exception factories. Keeping them out of line keeps the hot paths small enough for the JIT to inline.
    /// </summary>
    private static class ThrowHelper
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception VersionMismatch()
            => new InvalidOperationException("List was modified after the enumerator was instantiated.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception CapacityOutOfRange()
            => new ArgumentOutOfRangeException("capacity", "Capacity must be a non-negative value.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception ValueNull()
            => new ArgumentNullException("value");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception ItemNull()
            => new ArgumentNullException("item");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception ArrayNull()
            => new ArgumentNullException("array");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception ArrayIndexOutOfRange()
            => new ArgumentOutOfRangeException("arrayIndex");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception ArrayTooSmall()
            => new ArgumentException("The destination array is too small.", "array");

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static Exception PositionOutOfRange()
            => new ArgumentOutOfRangeException("position");
    }
}
