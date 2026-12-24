// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

#pragma warning disable SA1124
#pragma warning disable SA1202

namespace Arc.Collections;

/// <summary>
/// A thread-safe pool of byte arrays whose rentals are tracked by reference-counted handles, so that a buffer can be shared between several owners.
/// </summary>
/// <remarks>
/// <b>Use when:</b> A buffer is passed between components, threads, or asynchronous operations that finish at different times. For a buffer used
/// within one method, <see cref="SpanOwner{T}"/> or <see cref="System.Buffers.ArrayPool{T}"/> is simpler.<br/>
/// <b>Rent and return:</b> <see cref="Rent(int)"/> returns a <see cref="RentedArray"/> that owns one reference. Return or dispose each owned
/// reference exactly once. After the last one is returned, the handle and all of its views are invalid, because the array can go to another
/// renter.<br/>
/// <b>Views:</b> <see cref="RentedMemory"/> and <see cref="RentedReadOnlyMemory"/> are struct views of a range. Creating, copying, or slicing a view
/// does not add an owner; only <c>IncrementAndShare</c> and <c>TryIncrement</c> do.<br/>
/// <b>Array length and contents:</b> A pooled array has the power-of-two length of its bucket, which can exceed the requested length, so keep the
/// length yourself, for example with <see cref="RentedArray.AsMemory(int, int)"/>. Arrays are not cleared.<br/>
/// <b>Thread safety:</b> Renting, returning, and reference counting are thread-safe. <see cref="SetPoolLimit(int, int)"/> is not. Access to the bytes
/// is not synchronized.
/// </remarks>
/// <example>
/// <code>
/// var rented = BytePool.Default.Rent(100); // One owned reference.
/// Console.WriteLine(rented.Array.Length); // 128: the length of the bucket.
/// var view = rented.AsMemory(0, 100); // A view, not an owner.
/// view.Span.Clear(); // Rented arrays are not cleared.
///
/// var shared = view.IncrementAndShare(); // A second owned reference, for example for another thread.
/// Console.WriteLine(rented.ReferenceCount); // 2
/// rented.Return();
/// shared.Return(); // The last return: every handle and view is now invalid.
/// </code>
/// </example>
public class BytePool
{
    /// <summary>
    /// The internal counter value that stands for a single owner. Use <see cref="RentedArray.ReferenceCount"/> to read the number of owners.
    /// </summary>
    public const int SingleCount = int.MaxValue;
    private const int DefaultMaxArrayLength = 1024 * 1024 * 16; // 16 MB
    private const int MaxPooledArrayLength = 1 << 30; // The largest power of two that fits in an int.
    private const int DefaultPoolLimit = 256;
    private const int StandardArrayLength = 1024 * 32; // 32 KB (TinyhandSerializer.InitialBufferSize, ByteSequence.DefaultVaultSize)
    private const int StandardPoolLimit = 1024;
    private const int UninitializedArrayLength = 1024 * 16; // From this length on, skipping the clearing outweighs the slower allocation path of the GC API.

    /// <summary>
    /// The shared pool for general use. It pools arrays of up to 16 MiB and retains about 200 MiB at most.
    /// </summary>
    /// <remarks>
    /// Each bucket retains 2 arrays of 16 MiB or 8 MiB, twice as many for each smaller size, up to 256 arrays of 64 KiB or less, except that the 32
    /// KiB bucket retains up to 1024 arrays. Longer arrays can be rented, but are not pooled.
    /// </remarks>
    public static readonly BytePool Default;

    static BytePool()
    {
        Default = BytePool.CreateExponential();
        Default.SetPoolLimit(StandardArrayLength, StandardPoolLimit);
    }

    /// <summary>
    /// A reference-counted handle to a byte array, returned by <see cref="Rent(int)"/> with one owned reference.
    /// </summary>
    /// <remarks>
    /// <b>Ownership:</b> Return or dispose each owned reference exactly once. To give the array another owner, call <see cref="IncrementAndShare"/>
    /// and return that reference separately; assigning the handle to another variable or creating a view does not add an owner.<br/>
    /// <b>After the last return:</b> Do not use this object or its views. The pool can reuse both the array and this object for another renter.
    /// </remarks>
    public class RentedArray : IDisposable
    {
        /// <summary>
        /// Creates a handle for an array that does not belong to a pool, for APIs that expect a <see cref="RentedArray"/>.
        /// </summary>
        /// <param name="array">The byte array to track. It is not copied.</param>
        /// <returns>A handle with one owned reference. It follows the same rules as a rented one, but the last return releases nothing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
        public static RentedArray CreateFrom(byte[] array)
        {
            return new(array);
        }

        /// <summary>
        /// Initializes a new instance of the <see cref="RentedArray"/> class that tracks an unpooled byte array,
        /// for compatibility with conventional allocation (e.g., <c>new byte[]</c>).<br/>
        /// The byte array is not added to a pool after the final return.
        /// </summary>
        /// <param name="array">A byte array that does not belong to a pool.</param>
        internal RentedArray(byte[] array)
        {
            ArgumentNullException.ThrowIfNull(array);

            this.bucket = null;
            this.byteArray = array;
            this.ResetCount();
        }

        internal RentedArray(Bucket bucket)
        {
            this.bucket = bucket;
            this.byteArray = AllocateArray(bucket.ArrayLength);
            this.ResetCount();
        }

        #region FieldAndProperty

        private readonly byte[] byteArray;
        private readonly Bucket? bucket;
        private int count;

        /// <summary>
        /// Gets the underlying array. For a pooled array, its length is that of the bucket and can exceed the length passed to
        /// <see cref="Rent(int)"/>.
        /// </summary>
        public byte[] Array => this.byteArray;

        /// <summary>
        /// Gets a value indicating whether at least one owned reference has not been returned yet.
        /// </summary>
        public bool IsRented => Volatile.Read(ref this.count) > 0;

        /// <summary>
        /// Gets a value indicating whether every owned reference has been returned.
        /// </summary>
        public bool IsReturned => Volatile.Read(ref this.count) <= 0;

        /// <summary>
        /// Gets the number of owned references that have not been returned yet. The value is 0 after the last return.
        /// </summary>
        public int ReferenceCount
        {
            get
            {
                var c = Volatile.Read(ref this.count);
                if (c == SingleCount)
                {
                    return 1;
                }
                else
                {
                    return c;
                }
            }
        }

        #endregion

        /// <summary>
        /// Adds an owner. Call this before passing the array to another component that will return it independently.
        /// </summary>
        /// <returns>This instance. Return the added reference separately, exactly once.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has been returned, or the reference count is at the maximum.</exception>
        public RentedArray IncrementAndShare()
        {
            if (!this.TryIncrement())
            {
                throw new InvalidOperationException("The reference counter cannot be less than or equal to 0.");
            }

            return this;
        }

        /// <summary>
        /// Attempts to add an owner. Unlike <see cref="IncrementAndShare"/>, this returns <see langword="false"/> instead of throwing when the array
        /// has already been returned.
        /// </summary>
        /// <returns><see langword="true"/> if an owner was added, which must be returned separately; <see langword="false"/> if every owned reference
        /// has been returned.</returns>
        /// <exception cref="InvalidOperationException">The reference count is at the maximum.</exception>
        public bool TryIncrement()
        {
            int currentCount;
            int newCount;
            do
            {
                currentCount = Volatile.Read(ref this.count);
                if (currentCount <= 0)
                {
                    return false;
                }

                if (currentCount == SingleCount)
                {
                    newCount = 2;
                }
                else
                {
                    if (currentCount == SingleCount - 1)
                    {
                        throw new InvalidOperationException("The reference counter has reached its maximum value.");
                    }

                    newCount = currentCount + 1;
                }
            }
            while (Interlocked.CompareExchange(ref this.count, newCount, currentCount) != currentCount);

            return true;
        }

        /// <summary>
        /// Returns one owned reference. The last return offers a pooled array back to its pool.
        /// </summary>
        /// <returns>Always <see langword="null"/>, so that <c>owner = owner.Return();</c> clears the variable.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has already been returned.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public RentedArray? Return()
        {
            int currentCount;
            int newCount;
            do
            {
                currentCount = Volatile.Read(ref this.count);
                if (currentCount <= 0)
                {
                    throw new InvalidOperationException("The reference counter cannot be less than or equal to 0.");
                }

                newCount = currentCount == SingleCount ? 0 : currentCount - 1;
            }
            while (Interlocked.CompareExchange(ref this.count, newCount, currentCount) != currentCount);

            if (newCount == 0 && this.bucket != null)
            {
                this.bucket.Queue.TryEnqueue(this);
            }

            return null;
        }

        /// <summary>
        /// Creates a writable view of the whole array, including any bytes beyond the requested length.
        /// </summary>
        /// <returns>A view that does not add an owner.</returns>
        public RentedMemory AsMemory()
            => new(this);

        /// <summary>
        /// Creates a writable view from the specified index to the end of the array, including any bytes beyond the requested length.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <returns>A view that does not add an owner.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative or greater than the array length.</exception>
        public RentedMemory AsMemory(int start)
            => new(this, this.byteArray, start, this.byteArray.Length - start);

        /// <summary>
        /// Creates a writable view of the specified range. Use <c>AsMemory(0, length)</c> to get a view of exactly the requested length.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view that does not add an owner.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside the array.</exception>
        public RentedMemory AsMemory(int start, int length)
            => new(this, this.byteArray, start, length);

        /// <summary>
        /// Creates a read-only view of the whole array, including any bytes beyond the requested length.
        /// </summary>
        /// <returns>A view that does not add an owner.</returns>
        public RentedReadOnlyMemory AsReadOnlyMemory()
            => new(this);

        /// <summary>
        /// Creates a read-only view from the specified index to the end of the array, including any bytes beyond the requested length.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <returns>A view that does not add an owner.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative or greater than the array length.</exception>
        public RentedReadOnlyMemory AsReadOnlyMemory(int start)
            => new(this, this.byteArray, start, this.byteArray.Length - start);

        /// <summary>
        /// Creates a read-only view of the specified range.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view that does not add an owner.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside the array.</exception>
        public RentedReadOnlyMemory AsReadOnlyMemory(int start, int length)
            => new(this, this.byteArray, start, length);

        /// <summary>
        /// Gets a span over the whole array, including any bytes beyond the requested length.
        /// </summary>
        /// <returns>A span that must not be used after the last return.</returns>
        public Span<byte> AsSpan()
            => new(this.byteArray);

        /// <summary>
        /// Gets a span from the specified index to the end of the array, including any bytes beyond the requested length.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <returns>A span that must not be used after the last return.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative or greater than the array length.</exception>
        public Span<byte> AsSpan(int start)
            => new(this.byteArray, start, this.byteArray.Length - start);

        /// <summary>
        /// Gets a span over the specified range.
        /// </summary>
        /// <param name="start">The index of the first byte.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A span that must not be used after the last return.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside the array.</exception>
        public Span<byte> AsSpan(int start, int length)
            => new(this.byteArray, start, length);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ResetCount()
            => this.count = SingleCount;

        /// <summary>
        /// Releases one owned reference, as <see cref="Return"/> does.
        /// </summary>
        /// <exception cref="InvalidOperationException">Every owned reference has already been returned.</exception>
        public void Dispose()
            => this.Return();
    }

    /// <summary>
    /// A writable view of a range of bytes, usually of a <see cref="RentedArray"/> that tracks its owners.
    /// </summary>
    /// <remarks>
    /// <b>Ownership:</b> Creating, copying, slicing, or converting a view does not add an owner; <see cref="IncrementAndShare"/> does.
    /// <see cref="Return"/> and <see cref="Dispose"/> return one owned reference of the underlying array, so call one of them once per owned
    /// reference, not once per view.<br/>
    /// <b>Untracked views:</b> A view without an <see cref="Owner"/> (<see cref="Empty"/>, or created by
    /// <see cref="CreateFrom(ReadOnlyMemory{byte})"/>) needs no return; returning it does nothing.<br/>
    /// <b>After returning:</b> This struct and its copies are not cleared. Do not use them once every owned reference has been returned.
    /// </remarks>
    public readonly struct RentedMemory : IDisposable
    {
        /// <summary>
        /// An empty <see cref="RentedMemory"/>.
        /// </summary>
        public static readonly RentedMemory Empty = default;

        /// <summary>
        /// Creates a tracked view of an array that does not belong to a pool, for APIs that expect a <see cref="RentedMemory"/>.
        /// </summary>
        /// <param name="source">The byte array. It is not copied.</param>
        /// <returns>A view with one owned reference. It follows the same rules as a rented one, but the last return releases nothing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        public static RentedMemory CreateFrom(byte[] source)
        {
            return new RentedArray(source).AsMemory();
        }

        /// <summary>
        /// Creates a tracked view of a range of an array that does not belong to a pool.
        /// </summary>
        /// <param name="source">The byte array. It is not copied.</param>
        /// <param name="start">The index of the first byte.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view with one owned reference. It follows the same rules as a rented one, but the last return releases nothing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside <paramref name="source"/>.</exception>
        public static RentedMemory CreateFrom(byte[] source, int start, int length)
        {
            return new RentedArray(source).AsMemory(start, length);
        }

        /// <summary>
        /// Creates an untracked view of existing memory, without copying it. The view needs no return.
        /// </summary>
        /// <param name="source">The memory. It must be backed by an array.</param>
        /// <returns>A view over the same bytes, or an empty view if <paramref name="source"/> is not backed by an array.</returns>
        /// <remarks>
        /// The view is writable even though <paramref name="source"/> is read-only; do not write to memory that must not change.
        /// </remarks>
        public static RentedMemory CreateFrom(ReadOnlyMemory<byte> source)
        {
            if (MemoryMarshal.TryGetArray<byte>(source, out var segment) &&
                segment.Array is not null)
            {
                return new(null, segment.Array, segment.Offset, segment.Count);
            }

            return default;
        }

        internal RentedMemory(RentedArray array)
        {
            this.array = array;
            this.byteArray = array.Array;
            this.length = array.Array.Length;
        }

        internal RentedMemory(BytePool.RentedArray? array, byte[]? byteArray, int start, int length)
        {
            if (byteArray is null)
            {
                return;
            }
            else if ((ulong)(uint)start + (ulong)(uint)length > (ulong)(uint)byteArray.Length)
            {
                throw new ArgumentOutOfRangeException();
            }

            this.array = array;
            this.byteArray = byteArray;
            this.start = start;
            this.length = length;
        }

        #region FieldAndProperty

        private readonly BytePool.RentedArray? array;
        private readonly byte[]? byteArray;
        private readonly int start;
        private readonly int length;

        /// <summary>
        /// Gets a value indicating whether the underlying array has an owned reference that has not been returned yet. Always <see langword="false"/>
        /// for an untracked view.
        /// </summary>
        public bool IsRented => this.array != null && this.array.IsRented;

        /// <summary>
        /// Gets a value indicating whether every owned reference has been returned. Always <see langword="true"/> for an untracked view.
        /// </summary>
        public bool IsReturned => this.array == null || this.array.IsReturned;

        /// <summary>
        /// Gets a value indicating whether the view has no bytes.
        /// </summary>
        public bool IsEmpty => this.length == 0;

        /// <summary>
        /// Gets the number of bytes in the view.
        /// </summary>
        public int Length => this.length;

        /// <summary>
        /// Gets the handle that tracks the owners of the underlying array, or <see langword="null"/> for an untracked view.
        /// </summary>
        public RentedArray? Owner => this.array;

        /// <summary>
        /// Gets a span over the bytes of the view.
        /// </summary>
        public Span<byte> Span => new(this.byteArray, this.start, this.length);

        /// <summary>
        /// Gets a <see cref="Memory{T}"/> over the bytes of the view. It does not track ownership.
        /// </summary>
        public Memory<byte> Memory => new(this.byteArray, this.start, this.length);

        /// <summary>
        /// Gets a read-only view of the same bytes, without adding an owner.
        /// </summary>
        public RentedReadOnlyMemory ReadOnly => new(this.array, this.byteArray, this.start, this.length);

        #endregion

        /// <summary>
        /// Adds an owner. Call this before passing the view to another component that will return it independently.
        /// </summary>
        /// <returns>A view of the same bytes. Return the added reference separately, exactly once. For an untracked view, nothing is counted and no
        /// return is needed.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has been returned, or the reference count is at the maximum.</exception>
        public RentedMemory IncrementAndShare()
        {
            // An untracked view wraps an ordinary byte array, so no reference is counted.
            this.array?.IncrementAndShare();
            return this;
        }

        /// <summary>
        /// Adds an owner and returns a read-only view. Call this before passing the view to another component that will return it independently.
        /// </summary>
        /// <returns>A read-only view of the same bytes. Return the added reference separately, exactly once. For an untracked view, nothing is
        /// counted and no return is needed.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has been returned, or the reference count is at the maximum.</exception>
        public RentedReadOnlyMemory IncrementAndShareReadOnly()
        {
            // An untracked view wraps an ordinary byte array, so no reference is counted.
            this.array?.IncrementAndShare();
            return this.ReadOnly;
        }

        /// <summary>
        /// Attempts to add an owner. Unlike <see cref="IncrementAndShare"/>, this returns <see langword="false"/> instead of throwing when the array
        /// has already been returned.
        /// </summary>
        /// <returns><see langword="true"/> if an owner was added, which must be returned separately, or the view is untracked;
        /// <see langword="false"/> if every owned reference has been returned.</returns>
        /// <exception cref="InvalidOperationException">The reference count is at the maximum.</exception>
        public bool TryIncrement()
        {
            if (this.array == null)
            {// Since the data is an ordinary byte array, Increment/Return operations will not be performed.
                return true;
            }

            return this.array.TryIncrement();
        }

        /// <summary>
        /// Creates a view from the specified offset to the end of this view, without adding an owner.
        /// </summary>
        /// <param name="start">The offset of the first byte in this view.</param>
        /// <returns>A view of the remaining bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative or greater than <see cref="Length"/>.</exception>
        public RentedMemory Slice(int start)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)this.length, nameof(start));
            return new(this.array, this.byteArray, this.start + start, this.length - start);
        }

        /// <summary>
        /// Creates a view of a range of this view, without adding an owner.
        /// </summary>
        /// <param name="start">The offset of the first byte in this view.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view of the specified range.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside this view.</exception>
        public RentedMemory Slice(int start, int length)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)this.length, nameof(start));
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)(this.length - start), nameof(length));
            return new(this.array, this.byteArray, this.start + start, length);
        }

        /// <summary>
        /// Returns one owned reference of the underlying array. The last return offers a pooled array back to its pool. Does nothing for an untracked
        /// view.
        /// </summary>
        /// <returns>Always an empty view, so that <c>memory = memory.Return();</c> clears the variable. Copies are not cleared.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has already been returned.</exception>
        public RentedMemory Return()
        {
            this.array?.Return();
            return default;
        }

        /// <summary>
        /// Releases one owned reference, as <see cref="Return"/> does.
        /// </summary>
        /// <exception cref="InvalidOperationException">The tracked owner has already been returned.</exception>
        public void Dispose()
            => this.Return();
    }

    /// <summary>
    /// A read-only view of a range of bytes, usually of a <see cref="RentedArray"/> that tracks its owners.
    /// </summary>
    /// <remarks>
    /// <b>Ownership:</b> Creating, copying, slicing, or converting a view does not add an owner; <see cref="IncrementAndShare"/> does.
    /// <see cref="Return"/> and <see cref="Dispose"/> return one owned reference of the underlying array, so call one of them once per owned
    /// reference, not once per view.<br/>
    /// <b>Untracked views:</b> A view without an <see cref="Owner"/> (<see cref="Empty"/>, or created by
    /// <see cref="CreateFrom(ReadOnlyMemory{byte})"/>) needs no return; returning it does nothing.<br/>
    /// <b>After returning:</b> This struct and its copies are not cleared. Do not use them once every owned reference has been returned.
    /// </remarks>
    public readonly struct RentedReadOnlyMemory : IDisposable
    {
        /// <summary>
        /// An empty <see cref="RentedReadOnlyMemory"/>.
        /// </summary>
        public static readonly RentedReadOnlyMemory Empty = default;

        /// <summary>
        /// Creates a tracked view of an array that does not belong to a pool, for APIs that expect a <see cref="RentedReadOnlyMemory"/>.
        /// </summary>
        /// <param name="source">The byte array. It is not copied.</param>
        /// <returns>A view with one owned reference. It follows the same rules as a rented one, but the last return releases nothing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        public static RentedReadOnlyMemory CreateFrom(byte[] source)
        {
            return new RentedArray(source).AsReadOnlyMemory();
        }

        /// <summary>
        /// Creates a tracked view of a range of an array that does not belong to a pool.
        /// </summary>
        /// <param name="source">The byte array. It is not copied.</param>
        /// <param name="start">The index of the first byte.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view with one owned reference. It follows the same rules as a rented one, but the last return releases nothing.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside <paramref name="source"/>.</exception>
        public static RentedReadOnlyMemory CreateFrom(byte[] source, int start, int length)
        {
            return new RentedArray(source).AsReadOnlyMemory(start, length);
        }

        /// <summary>
        /// Creates an untracked view of existing memory, without copying it. The view needs no return.
        /// </summary>
        /// <param name="source">The memory. It must be backed by an array.</param>
        /// <returns>A view over the same bytes, or an empty view if <paramref name="source"/> is not backed by an array.</returns>
        public static RentedReadOnlyMemory CreateFrom(ReadOnlyMemory<byte> source)
        {
            if (MemoryMarshal.TryGetArray<byte>(source, out var segment) &&
                segment.Array is not null)
            {
                return new(null, segment.Array, segment.Offset, segment.Count);
            }

            return default;
        }

        internal RentedReadOnlyMemory(RentedArray array)
        {
            this.array = array;
            this.byteArray = array.Array;
            this.length = array.Array.Length;
        }

        internal RentedReadOnlyMemory(BytePool.RentedArray? array, byte[]? byteArray, int start, int length)
        {
            if (byteArray is null)
            {
                return;
            }
            else if ((ulong)(uint)start + (ulong)(uint)length > (ulong)(uint)byteArray.Length)
            {
                throw new ArgumentOutOfRangeException();
            }

            this.array = array;
            this.byteArray = byteArray;
            this.start = start;
            this.length = length;
        }

        #region FieldAndProperty

        private readonly BytePool.RentedArray? array;
        private readonly byte[]? byteArray;
        private readonly int start;
        private readonly int length;

        /// <summary>
        /// Gets a value indicating whether the underlying array has an owned reference that has not been returned yet. Always <see langword="false"/>
        /// for an untracked view.
        /// </summary>
        public bool IsRented => this.array != null && this.array.IsRented;

        /// <summary>
        /// Gets a value indicating whether every owned reference has been returned. Always <see langword="true"/> for an untracked view.
        /// </summary>
        public bool IsReturned => this.array == null || this.array.IsReturned;

        /// <summary>
        /// Gets a value indicating whether the view has no bytes.
        /// </summary>
        public bool IsEmpty => this.length == 0;

        /// <summary>
        /// Gets the number of bytes in the view.
        /// </summary>
        public int Length => this.length;

        /// <summary>
        /// Gets the handle that tracks the owners of the underlying array, or <see langword="null"/> for an untracked view.
        /// </summary>
        public RentedArray? Owner => this.array;

        /// <summary>
        /// Gets a read-only span over the bytes of the view.
        /// </summary>
        public ReadOnlySpan<byte> Span => new(this.byteArray, this.start, this.length);

        /// <summary>
        /// Gets a <see cref="ReadOnlyMemory{T}"/> over the bytes of the view. It does not track ownership.
        /// </summary>
        public ReadOnlyMemory<byte> Memory => new(this.byteArray, this.start, this.length);

        /// <summary>
        /// Gets a writable view of the same bytes, without adding an owner. Write to it only if no other user of the bytes expects them to stay
        /// unchanged.
        /// </summary>
        public RentedMemory UnsafeMemory => new(this.array, this.byteArray, this.start, this.length);

        #endregion

        /// <summary>
        /// Adds an owner. Call this before passing the view to another component that will return it independently.
        /// </summary>
        /// <returns>A view of the same bytes. Return the added reference separately, exactly once. For an untracked view, nothing is counted and no
        /// return is needed.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has been returned, or the reference count is at the maximum.</exception>
        public RentedReadOnlyMemory IncrementAndShare()
        {
            // An untracked view wraps an ordinary byte array, so no reference is counted.
            this.array?.IncrementAndShare();
            return this;
        }

        /// <summary>
        /// Attempts to add an owner. Unlike <see cref="IncrementAndShare"/>, this returns <see langword="false"/> instead of throwing when the array
        /// has already been returned.
        /// </summary>
        /// <returns><see langword="true"/> if an owner was added, which must be returned separately, or the view is untracked;
        /// <see langword="false"/> if every owned reference has been returned.</returns>
        /// <exception cref="InvalidOperationException">The reference count is at the maximum.</exception>
        public bool TryIncrement()
        {
            if (this.array == null)
            {// Since the data is an ordinary byte array, Increment/Return operations will not be performed.
                return true;
            }

            return this.array.TryIncrement();
        }

        /// <summary>
        /// Creates a view from the specified offset to the end of this view, without adding an owner.
        /// </summary>
        /// <param name="start">The offset of the first byte in this view.</param>
        /// <returns>A view of the remaining bytes.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="start"/> is negative or greater than <see cref="Length"/>.</exception>
        public RentedReadOnlyMemory Slice(int start)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)this.length, nameof(start));
            return new(this.array, this.byteArray, this.start + start, this.length - start);
        }

        /// <summary>
        /// Creates a view of a range of this view, without adding an owner.
        /// </summary>
        /// <param name="start">The offset of the first byte in this view.</param>
        /// <param name="length">The number of bytes.</param>
        /// <returns>A view of the specified range.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The range is outside this view.</exception>
        public RentedReadOnlyMemory Slice(int start, int length)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)start, (uint)this.length, nameof(start));
            ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)length, (uint)(this.length - start), nameof(length));
            return new(this.array, this.byteArray, this.start + start, length);
        }

        /// <summary>
        /// Returns one owned reference of the underlying array. The last return offers a pooled array back to its pool. Does nothing for an untracked
        /// view.
        /// </summary>
        /// <returns>Always an empty view, so that <c>memory = memory.Return();</c> clears the variable. Copies are not cleared.</returns>
        /// <exception cref="InvalidOperationException">Every owned reference has already been returned.</exception>
        public RentedReadOnlyMemory Return()
        {
            this.array?.Return();
            return default;
        }

        /// <summary>
        /// Releases one owned reference, as <see cref="Return"/> does.
        /// </summary>
        /// <exception cref="InvalidOperationException">The tracked owner has already been returned.</exception>
        public void Dispose()
            => this.Return();
    }

    internal sealed class Bucket
    {
        public Bucket(int arrayLength, int poolLimit)
        {
            this.ArrayLength = arrayLength;
            this.Queue = new(poolLimit);
        }

        public int ArrayLength { get; }

        public int PoolLimit => this.Queue.Capacity;

#pragma warning disable SA1401 // Fields should be private
        internal CircularQueue<RentedArray> Queue;
#pragma warning restore SA1401 // Fields should be private

        public override string ToString()
            => $"{this.ArrayLength} (?/{this.PoolLimit})";
    }

    private BytePool()
    {
        this.buckets = new Bucket[33];
    }

    /// <summary>
    /// Creates a pool that retains more arrays of small lengths than of large ones: 2 arrays of the largest length and of the next smaller one, and
    /// then twice as many for each smaller length, up to the limit.
    /// </summary>
    /// <param name="maxArrayLength">The largest pooled array length, rounded up to a power of two. Nonpositive values select 16 MiB; values above
    /// 2^30 select 2^30.</param>
    /// <param name="poolLimit">The maximum number of arrays to retain per length, rounded up to a power of two (at least 2).</param>
    /// <returns>A new, empty pool.</returns>
    public static BytePool CreateExponential(int maxArrayLength = DefaultMaxArrayLength, int poolLimit = DefaultPoolLimit)
    {
        var bytePool = new BytePool();
        var limit = 1;
        for (var i = GetFirstBucketIndex(maxArrayLength); i <= 32; i++)
        {
            bytePool.buckets[i] = new(1 << (32 - i), limit);
            limit <<= 1;
            limit = limit > poolLimit ? poolLimit : limit;
        }

        return bytePool;
    }

    /// <summary>
    /// Creates a pool that retains the same number of arrays for every length.
    /// </summary>
    /// <param name="maxArrayLength">The largest pooled array length, rounded up to a power of two. Nonpositive values select 16 MiB; values above
    /// 2^30 select 2^30.</param>
    /// <param name="poolLimit">The maximum number of arrays to retain per length, rounded up to a power of two (at least 2).</param>
    /// <returns>A new, empty pool.</returns>
    /// <remarks>
    /// Check <see cref="CalculateMaxMemoryUsage"/>: retaining many arrays of large lengths can hold a lot of memory.
    /// </remarks>
    public static BytePool CreateFlat(int maxArrayLength = DefaultMaxArrayLength, int poolLimit = DefaultPoolLimit)
    {
        var bytePool = new BytePool();
        for (var i = GetFirstBucketIndex(maxArrayLength); i <= 32; i++)
        {
            bytePool.buckets[i] = new(1 << (32 - i), poolLimit);
        }

        return bytePool;
    }

    /// <summary>
    /// Allocates an array for the pool. Rented arrays are not cleared, so large ones skip the initial clearing too.
    /// </summary>
    private static byte[] AllocateArray(int length)
        => length < UninitializedArrayLength ? new byte[length] : GC.AllocateUninitializedArray<byte>(length);

    /// <summary>
    /// Gets the index of the largest bucket; buckets above the rounded-up maximum array length stay null.
    /// </summary>
    private static int GetFirstBucketIndex(int maxArrayLength)
    {
        maxArrayLength = maxArrayLength <= 0 ? DefaultMaxArrayLength : Math.Min(maxArrayLength, MaxPooledArrayLength);
        return BitOperations.LeadingZeroCount((uint)maxArrayLength - 1);
    }

    #region FieldAndProperty

    private readonly Bucket?[] buckets;

    #endregion

    /// <summary>
    /// Sets how many arrays are retained in the bucket that serves the specified length, creating the bucket if necessary.
    /// </summary>
    /// <param name="arrayLength">A length served by the bucket. Values below 1 or above 2^30 are ignored.</param>
    /// <param name="poolLimit">The maximum number of arrays to retain, rounded up to a power of two (at least 2).</param>
    /// <remarks>
    /// Arrays already retained in the bucket are discarded. This is not thread-safe; call it before the pool is shared.
    /// </remarks>
    public void SetPoolLimit(int arrayLength, int poolLimit)
    {
        if (arrayLength < 1 || arrayLength > MaxPooledArrayLength)
        {
            return;
        }

        var i = BitOperations.LeadingZeroCount((uint)arrayLength - 1);
        if (this.buckets[i] is null)
        {
            this.buckets[i] = new(1 << (32 - i), poolLimit);
        }
        else
        {
            this.buckets[i]!.Queue = new(poolLimit);
        }
    }

    /// <summary>
    /// Rents an array of at least the specified length, allocating one if the pool has none.
    /// </summary>
    /// <param name="minimumLength">The minimum length of the array.</param>
    /// <returns>A handle with one owned reference; call <see cref="RentedArray.Return"/> or <see cref="RentedArray.Dispose"/> when
    /// finished.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="minimumLength"/> is negative.</exception>
    /// <remarks>
    /// The array is not cleared, and a pooled array is as long as its bucket: the next power of two. A length of 0, or above the largest bucket,
    /// gives an unpooled array of exactly that length, whose handle follows the same rules.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public RentedArray Rent(int minimumLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(minimumLength);

        var bucket = this.buckets[BitOperations.LeadingZeroCount((uint)minimumLength - 1)];
        if (bucket == null)
        {// Since the bucket is empty, allocate and return the byte array using the conventional method.
            return new RentedArray(minimumLength == 0 ? Array.Empty<byte>() : AllocateArray(minimumLength));
        }

        if (!bucket.Queue.TryDequeue(out var array))
        {// Allocate a new byte array.
            return new RentedArray(bucket);
        }

        // Rent a byte array from the pool.
        array.ResetCount();
        return array;
    }

    /// <summary>
    /// Calculates the maximum number of bytes the pool can retain when every bucket is full.
    /// </summary>
    /// <returns>The upper bound of the pooled memory, in bytes.</returns>
    public long CalculateMaxMemoryUsage()
    {
        var usage = 0L;
        foreach (var x in this.buckets)
        {
            if (x is not null)
            {
                usage += (long)x.ArrayLength * (long)x.PoolLimit;
            }
        }

        return usage;
    }
}
