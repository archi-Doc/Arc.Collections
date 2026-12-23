// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

#pragma warning disable SA1401 // Fields should be private

namespace Arc.Collections;

/// <summary>
/// Builds a <see cref="ReadOnlySequence{T}" /> backed by pooled arrays.
/// </summary>
/// <remarks>
/// Do not copy an instance that owns pooled resources; pass it by reference when needed.
/// <see cref="ToReadOnlySequence" /> finalizes the builder and prevents further additions.
/// The returned sequence is valid only until <see cref="Dispose" /> returns the pooled resources.
/// </remarks>
/// <typeparam name="T">The element type stored in the sequence.</typeparam>
public ref struct SequenceBuilder<T>
{
    /// <summary>
    /// The default size (in elements) for the first rented chunk.
    /// </summary>
    public const int DefaultInitialCapacity = 256;

    /// <summary>
    /// The target maximum chunk size (in elements).
    /// Rented arrays may be larger depending on <see cref="ArrayPool{T}"/>.
    /// </summary>
    public const int MaxChunkCapacity = 32 * 1024;

    /// <summary>
    /// The maximum number of reusable sequence segment instances kept in the segment pool.
    /// </summary>
    public const int SegmentPoolCapacity = 4 * 1024;

    private const byte ClearArrayInfer = 0;
    private const byte ClearArrayDisabled = 1;
    private const byte ClearArrayEnabled = 2;

    private static readonly ObjectPool<PooledSequenceSegment> SegmentPool = new(() => new(), SegmentPoolCapacity);

    private readonly byte clearArrayMode;
    private T[]? currentArray;
    private int currentIndex; // The number of elements in the current array.

    private PooledSequenceSegment? firstSegment;
    private PooledSequenceSegment? lastSegment;

    private long committedLength; // The number of elements in the segments, excluding the current array. The total length once finalized.
    private int nextChunkCapacity;
    private bool isFinalized;
    private ReadOnlySequence<T> sequence;

    /// <summary>
    /// Initializes a new instance of the <see cref="SequenceBuilder{T}"/> struct.
    /// </summary>
    /// <param name="initialCapacity">
    /// Minimum initial chunk size to rent from <see cref="ArrayPool{T}"/>. Must be greater than 0
    /// and less than or equal to <see cref="MaxChunkCapacity"/>.
    /// </param>
    /// <param name="clearArrayOnReturn">
    /// Controls whether the written elements are cleared before the rented arrays are returned to the pool.
    /// If <see langword="null"/>, the value is inferred from
    /// <see cref="RuntimeHelpers.IsReferenceOrContainsReferences{T}"/>.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="initialCapacity"/> is less than 1 or greater than <see cref="MaxChunkCapacity"/>.</exception>
    public SequenceBuilder(int initialCapacity, bool? clearArrayOnReturn = null)
    {
        if (initialCapacity <= 0 || initialCapacity > MaxChunkCapacity)
        {
            throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        }

        this.currentArray = null;
        this.currentIndex = 0;

        this.firstSegment = null;
        this.lastSegment = null;

        this.committedLength = 0;
        this.nextChunkCapacity = initialCapacity;
        this.isFinalized = false;
        this.sequence = ReadOnlySequence<T>.Empty;

        this.clearArrayMode = clearArrayOnReturn switch
        {
            true => ClearArrayEnabled,
            false => ClearArrayDisabled,
            _ => ClearArrayInfer,
        };
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SequenceBuilder{T}"/> struct
    /// with <see cref="DefaultInitialCapacity"/>.
    /// </summary>
    public SequenceBuilder()
        : this(DefaultInitialCapacity)
    {
    }

    /// <summary>
    /// Gets the number of elements written to the builder.
    /// </summary>
    public readonly long Length => this.isFinalized ? this.committedLength : this.committedLength + this.currentIndex;

    /// <summary>
    /// Appends a single value to the sequence under construction.
    /// </summary>
    /// <param name="value">The value to append.</param>
    /// <exception cref="InvalidOperationException">The builder has been finalized or disposed.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Add(T value)
    {
        var array = this.currentArray;
        var index = this.currentIndex;

        // Common fast path: the current chunk has room. A finalized builder never has any (see ToReadOnlySequence).
        if (array is not null && (uint)index < (uint)array.Length)
        {
            this.currentIndex = index + 1;
            array[index] = value;
            return;
        }

        this.AddSlow(value);
    }

    /// <summary>
    /// Appends a contiguous range of values to the sequence under construction.
    /// </summary>
    /// <param name="values">The values to append.</param>
    /// <remarks>Large ranges use larger chunks, up to <see cref="MaxChunkCapacity"/>, to reduce pool traffic.</remarks>
    /// <exception cref="InvalidOperationException">The builder has been finalized or disposed.</exception>
    public void AddRange(scoped ReadOnlySpan<T> values)
    {
        var array = this.currentArray;
        var index = this.currentIndex;

        // Common fast path: the range is not empty (0 - 1 wraps around) and fits in the current chunk.
        // A finalized builder never has any room (see ToReadOnlySequence).
        if (array is not null && (uint)(values.Length - 1) < (uint)(array.Length - index))
        {
            values.CopyTo(array.AsSpan(index));
            this.currentIndex = index + values.Length;
            return;
        }

        this.AddRangeSlow(values);
    }

    /// <summary>
    /// Finalizes this builder and returns the produced <see cref="ReadOnlySequence{T}"/>.
    /// </summary>
    /// <returns>
    /// A sequence over the data written to this builder. The returned value remains valid
    /// only until <see cref="Dispose"/> is called.
    /// </returns>
    /// <remarks>
    /// Later calls return the same sequence; after <see cref="Dispose"/>, the sequence is empty.
    /// </remarks>
    public ReadOnlySequence<T> ToReadOnlySequence()
    {
        if (this.isFinalized)
        {
            return this.sequence;
        }

        var length = this.Length;
        this.isFinalized = true;

        if (length == 0)
        {
            this.sequence = ReadOnlySequence<T>.Empty;
            return this.sequence;
        }

        // Fast path: only one array was used.
        // No ReadOnlySequenceSegment allocation is needed.
        if (this.firstSegment is null)
        {
            var array = this.currentArray!;
            this.sequence = new ReadOnlySequence<T>(array.AsMemory(0, this.currentIndex));
            this.committedLength = length;

            // The array is kept for Dispose. Marking it as full makes Add and AddRange take the slow path, which rejects the addition.
            this.currentIndex = array.Length;
            return this.sequence;
        }

        // Multi-chunk path.
        // Commit the current partially-filled chunk as the final segment.
        if (this.currentIndex > 0)
        {
            this.CommitCurrentChunk();
        }

        var first = this.firstSegment!;
        var last = this.lastSegment!;
        this.sequence = new ReadOnlySequence<T>(first, 0, last, last.Memory.Length);
        return this.sequence;
    }

    /// <summary>
    /// Returns all rented arrays and pooled segment instances used by this builder.
    /// </summary>
    /// <remarks>
    /// After disposal, previously returned sequences from this builder must be considered invalid,
    /// and the builder rejects further additions. Calling this method more than once is safe.
    /// </remarks>
    public void Dispose()
    {
        var clearElements = this.clearArrayMode switch
        {
            ClearArrayEnabled => true,
            ClearArrayDisabled => false,
            _ => RuntimeHelpers.IsReferenceOrContainsReferences<T>(),
        };

        var array = this.currentArray;
        if (array is not null)
        {
            // A finalized builder with a current array holds the whole sequence in it.
            ReturnArray(array, this.isFinalized ? (int)this.committedLength : this.currentIndex, clearElements);
            this.currentArray = null;
        }

        var segment = this.firstSegment;
        while (segment is not null)
        {
            var next = segment.GetNextSegment();
            ReturnArray(segment.Array!, segment.Memory.Length, clearElements);
            segment.ResetForPool();
            SegmentPool.Return(segment);
            segment = next;
        }

        this.currentIndex = 0;
        this.firstSegment = null;
        this.lastSegment = null;
        this.committedLength = 0;
        this.sequence = ReadOnlySequence<T>.Empty;
        this.isFinalized = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetNextChunkCapacity(int currentCapacity)
    {
        if (currentCapacity >= MaxChunkCapacity / 2)
        {
            return MaxChunkCapacity;
        }

        return currentCapacity * 2;
    }

    private static void ReturnArray(T[] array, int writtenLength, bool clearElements)
    {
        if (clearElements)
        {// The rest of the array was never written, so there is no need to clear the whole array.
            Array.Clear(array, 0, writtenLength);
        }

        ArrayPool<T>.Shared.Return(array);
    }

    [DoesNotReturn]
    private static void ThrowAlreadyFinalized()
        => throw new InvalidOperationException("The sequence has already been finalized.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddSlow(T value)
    {
        if (this.isFinalized)
        {
            ThrowAlreadyFinalized();
        }

        if (this.currentArray is not null)
        {
            this.CommitCurrentChunk();
        }

        var array = this.RentChunk();
        array[0] = value;

        this.currentArray = array;
        this.currentIndex = 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AddRangeSlow(scoped ReadOnlySpan<T> values)
    {
        if (this.isFinalized)
        {
            ThrowAlreadyFinalized();
        }

        while (!values.IsEmpty)
        {
            var array = this.currentArray;
            if (array is null)
            {
                array = this.RentChunk(values.Length);
                this.currentArray = array;
            }

            if ((uint)this.currentIndex >= (uint)array.Length)
            {
                this.CommitCurrentChunk();
                continue;
            }

            var destination = array.AsSpan(this.currentIndex);
            var copyLength = Math.Min(destination.Length, values.Length);

            values.Slice(0, copyLength).CopyTo(destination);

            this.currentIndex += copyLength;
            values = values.Slice(copyLength);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private T[] RentChunk(int minimumCapacity = 0)
    {
        var capacity = this.nextChunkCapacity;
        if (capacity <= 0)
        {
            capacity = DefaultInitialCapacity;
        }

        if (minimumCapacity > capacity)
        {
            capacity = Math.Min(minimumCapacity, MaxChunkCapacity);
        }

        var array = ArrayPool<T>.Shared.Rent(capacity);

        this.nextChunkCapacity = GetNextChunkCapacity(array.Length);

        return array;
    }

    /// <summary>
    /// Moves the current chunk, which must contain at least one element, to the end of the segment list.
    /// </summary>
    private void CommitCurrentChunk()
    {
        var array = this.currentArray;
        var written = this.currentIndex;
        Debug.Assert(array is not null && written > 0, "The current chunk must contain at least one element.");

        var segment = SegmentPool.Rent();
        segment.Initialize(array, written, this.committedLength);

        if (this.firstSegment is null)
        {
            this.firstSegment = segment;
        }
        else
        {
            this.lastSegment!.SetNext(segment);
        }

        this.lastSegment = segment;

        this.committedLength += written;
        this.currentArray = null;
        this.currentIndex = 0;
    }

    private sealed class PooledSequenceSegment : ReadOnlySequenceSegment<T>
    {
        internal T[]? Array;

        public void Initialize(T[] array, int length, long runningIndex)
        {
            this.Array = array;
            this.Memory = array.AsMemory(0, length);
            this.RunningIndex = runningIndex;
            this.Next = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetNext(PooledSequenceSegment next)
        {
            this.Next = next;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public PooledSequenceSegment? GetNextSegment()
        {
            return (PooledSequenceSegment?)this.Next;
        }

        public void ResetForPool()
        {
            this.Array = null;
            this.Memory = default;
            this.RunningIndex = 0;
            this.Next = null;
        }
    }
}
