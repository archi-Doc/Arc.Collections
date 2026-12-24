// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Arc.Collections;

/// <summary>
/// A thread-safe first-in, first-out queue with a fixed capacity, for any number of producers and consumers. Comparable to a bounded
/// <see cref="System.Collections.Concurrent.ConcurrentQueue{T}"/>.
/// </summary>
/// <typeparam name="T">The type of elements in the queue. <see langword="null"/> is allowed.</typeparam>
/// <remarks>
/// <b>Use when:</b> Threads exchange items without allocation and a full queue should reject items instead of growing or blocking. There is no
/// blocking or asynchronous wait; use <see cref="System.Threading.Channels.Channel{T}"/> for that.<br/>
/// <b>Capacity:</b> Fixed at construction, rounded up to a power of two between 2 and <see cref="MaximumCapacity"/>.<br/>
/// <b>Full or empty:</b> <see cref="TryEnqueue(T)"/> and <see cref="TryDequeue(out T)"/> return <see langword="false"/>. <see cref="TryEnqueue(T)"/>
/// can also return <see langword="false"/> briefly while a concurrent dequeue finishes, so retry it if the item must not be lost.<br/>
/// <b>Limits:</b> The queue cannot be enumerated, peeked, or cleared; dequeue until <see cref="TryDequeue(out T)"/> returns <see langword="false"/>.
/// <see cref="Count"/> is an estimate during concurrent access.
/// </remarks>
/// <example>
/// <code>
/// var queue = new CircularQueue&lt;int&gt;(3);
/// Console.WriteLine(queue.Capacity); // 4 (rounded up to a power of two)
/// queue.TryEnqueue(1);
/// queue.TryEnqueue(2);
/// while (queue.TryDequeue(out var item))
/// {
///     Console.WriteLine(item); // 1, 2
/// }
/// </code>
/// </example>
public sealed class CircularQueue<T>
{
    /// <summary>
    /// The largest capacity the queue can be created with (2^30). Larger requested capacities are clamped to this value.
    /// </summary>
    public const int MaximumCapacity = 1 << 30;

    private readonly Slot[] slotArray;
    private readonly int slotsMask;
    private PaddedHeadAndTail headAndTail;

    /// <summary>
    /// Initializes a new instance of the <see cref="CircularQueue{T}"/> class with the specified capacity. The storage is allocated immediately.
    /// </summary>
    /// <param name="capacity">The requested capacity, rounded up to a power of two and clamped between 2 and <see cref="MaximumCapacity"/>. Values
    /// below 2, including negative values, select 2.</param>
    public CircularQueue(int capacity)
    {
        if (capacity < 2)
        {
            // A single slot cannot distinguish a published item from the next enqueue lap.
            capacity = 2;
        }
        else if (capacity >= MaximumCapacity)
        {
            capacity = MaximumCapacity;
        }
        else
        {
            capacity = 1 << (32 - BitOperations.LeadingZeroCount((uint)capacity - 1));
        }

        var array = new Slot[capacity];
        for (var i = 0; i < array.Length; i++)
        {
            array[i].SequenceNumber = i;
        }

        this.slotArray = array;
        this.slotsMask = capacity - 1;
    }

    /// <summary>
    /// Gets the number of elements the queue can hold: the requested capacity rounded up to a power of two.
    /// </summary>
    public int Capacity => this.slotArray.Length;

    /// <summary>
    /// Gets the number of elements in the queue. The value is an estimate while other threads use the queue.
    /// </summary>
    /// <remarks>
    /// During concurrent access the value may be stale and includes elements that are still being enqueued, but it always lies between 0 and
    /// <see cref="Capacity"/>. Do not use it to decide whether <see cref="TryEnqueue(T)"/> or <see cref="TryDequeue(out T)"/> will succeed; check
    /// their results instead.
    /// </remarks>
    public int Count
    {
        get
        {
            var head = Volatile.Read(ref this.headAndTail.Head);
            var tail = Volatile.Read(ref this.headAndTail.Tail);
            var count = unchecked(tail - head);

            if ((uint)count > (uint)this.Capacity)
            {
                return count < 0 ? 0 : this.Capacity;
            }

            return count;
        }
    }

    /// <summary>
    /// Attempts to remove the element at the head of the queue.
    /// </summary>
    /// <param name="item">When this method returns, the removed element; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if an element was removed; <see langword="false"/> if the queue is empty.</returns>
    /// <remarks>
    /// If a producer has reserved the head slot but not yet stored its element, this method spins until the element is available.
    /// </remarks>
    public bool TryDequeue([MaybeNullWhen(false)] out T item)
    {
        var array = this.slotArray;
        var currentHead = Volatile.Read(ref this.headAndTail.Head);
        SpinWait spinner = default;
        while (true)
        {
            var slotsIndex = currentHead & this.slotsMask;
            var sequenceNumber = Volatile.Read(ref array[slotsIndex].SequenceNumber);
            var diff = unchecked(sequenceNumber - (currentHead + 1));
            if (diff == 0)
            {
                var witnessed = Interlocked.CompareExchange(ref this.headAndTail.Head, unchecked(currentHead + 1), currentHead);
                if (witnessed == currentHead)
                {// The slot is now owned by this thread.
                    item = array[slotsIndex].Item!;
                    if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
                    {
                        array[slotsIndex].Item = default;
                    }

                    // Release the slot for the next enqueue lap.
                    Volatile.Write(ref array[slotsIndex].SequenceNumber, unchecked(currentHead + array.Length));
                    return true;
                }

                // CAS failed: its return value is the freshest head, so reuse it instead of re-reading.
                currentHead = witnessed;
                continue;
            }
            else if (diff < 0)
            {// The slot appears empty; confirm against the tail to distinguish "empty" from "an enqueuer is mid-publish".
                var currentTail = Volatile.Read(ref this.headAndTail.Tail);
                if (unchecked(currentTail - currentHead) <= 0)
                {
                    item = default;
                    return false;
                }

                // An enqueuer has claimed the slot but not published it yet: back off instead of
                // busy-spinning, which starves a preempted enqueuer (as ConcurrentQueue does).
                spinner.SpinOnce(sleep1Threshold: -1);
            }

            currentHead = Volatile.Read(ref this.headAndTail.Head);
        }
    }

    /// <summary>
    /// Attempts to add an element at the tail of the queue. Never blocks and never grows the queue.
    /// </summary>
    /// <param name="item">The element to add.</param>
    /// <returns><see langword="true"/> if the element was added; <see langword="false"/> if the queue is full, or a concurrent dequeue of the target
    /// slot has not finished yet.</returns>
    public bool TryEnqueue(T item)
    {
        var array = this.slotArray;
        var currentTail = Volatile.Read(ref this.headAndTail.Tail);
        while (true)
        {
            var slotsIndex = currentTail & this.slotsMask;
            var sequenceNumber = Volatile.Read(ref array[slotsIndex].SequenceNumber);
            var diff = unchecked(sequenceNumber - currentTail);
            if (diff == 0)
            {
                var witnessed = Interlocked.CompareExchange(ref this.headAndTail.Tail, unchecked(currentTail + 1), currentTail);
                if (witnessed == currentTail)
                {// The slot is now owned by this thread.
                    array[slotsIndex].Item = item;

                    // Publish the item (release) so that dequeuers observe a fully written Item.
                    Volatile.Write(ref array[slotsIndex].SequenceNumber, unchecked(currentTail + 1));
                    return true;
                }

                // CAS failed: its return value is the freshest tail, so reuse it instead of re-reading.
                currentTail = witnessed;
                continue;
            }
            else if (diff < 0)
            {// The slot is still occupied by a previous lap: the queue is full.
                return false;
            }

            currentTail = Volatile.Read(ref this.headAndTail.Tail);
        }
    }

    [DebuggerDisplay("Item = {Item}, SequenceNumber = {SequenceNumber}")]
    private struct Slot
    {
        public T? Item;
        public int SequenceNumber;
    }
}

[DebuggerDisplay("Head = {Head}, Tail = {Tail}")]
[StructLayout(LayoutKind.Explicit, Size = 3 * CacheLineSize)] // padding before/between/after fields
internal struct PaddedHeadAndTail
{
    // 128 unconditionally: ARM64 (e.g. Apple Silicon) uses 128-byte cache lines, and modern x64 CPUs
    // prefetch cache lines in 128-byte pairs (adjacent-line prefetcher), so 64 bytes is not enough
    // to prevent false sharing there either. TARGET_ARM64 is a runtime-repo define and is never set
    // in ordinary projects, so a #if on it silently picks the wrong value on ARM64.
    public const int CacheLineSize = 128;

    [FieldOffset(1 * CacheLineSize)]
    public int Head;

    [FieldOffset(2 * CacheLineSize)]
    public int Tail;
}
