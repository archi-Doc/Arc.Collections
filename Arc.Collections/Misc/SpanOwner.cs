// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

// ============================================================================
//  SpanOwner.cs
//
//  A tiny ref struct that folds the common
//  "stackalloc if small, ArrayPool.Rent if large, Return at the end"
//  boilerplate into a single `using` declaration, with zero overhead.
//
//  This is the same technique as the .NET runtime's internal ValueStringBuilder:
//  because C# cannot return a stackalloc'd span from a callee, the CALLER
//  always stackallocs a fixed-size scratch buffer and hands it in; the struct
//  uses it when the requested length fits and rents from the pool otherwise.
//
//  Usage:
//      using var owner = new SpanOwner<byte>(stackalloc byte[BaseHelper.StackallocThreshold], length);
//      Span<byte> buffer = owner.Span;
//      // ... use buffer ...
//      // Dispose (emitted by `using`) returns the pooled array, if any.
//
//  Notes:
//  - `stackalloc byte[CONSTANT]` compiles to a constant stack-pointer bump and,
//    combined with [SkipLocalsInit], involves no zeroing — this is typically
//    *cheaper* than the variable-length `stackalloc byte[length]` in the
//    original pattern (which needs stack probing and defeats constant folding).
//  - The `using` statement's try/finally also makes the pool Return
//    exception-safe, which the hand-written pattern usually is not.
//  - Being a ref struct, it cannot be used in async methods or iterators
//    (neither can stackalloc/Span locals, so nothing is lost).
// ============================================================================

using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text
#pragma warning disable SA1629 // Documentation text should end with a period

/// <summary>
/// A temporary buffer that uses a caller-supplied (usually stack-allocated) span when it is large enough, and an array from
/// <see cref="ArrayPool{T}.Shared"/> otherwise.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <remarks>
/// <b>Use when:</b> A method needs a buffer whose length is known only at run time. Declare it with <c>using</c>, and read the buffer from
/// <see cref="Span"/>.<br/>
/// <b>Contents:</b> A rented buffer is not cleared and can contain old data. The caller-supplied span is used as is.<br/>
/// <b>Lifetime:</b> Do not use the span after disposal, and do not copy an owner: disposing both copies returns the array twice. Rented arrays that
/// contain references are cleared when they are returned.<br/>
/// <b>Ref struct:</b> It cannot be stored in a field of a class or kept across <c>await</c>. Use <see cref="BytePool"/> for buffers that outlive the
/// method.
/// </remarks>
/// <example>
/// <code>
/// var length = 4096;
/// using var owner = new SpanOwner&lt;byte&gt;(stackalloc byte[BaseHelper.StackallocThreshold], length); // Rents, because 4096 &gt; 1024.
/// Span&lt;byte&gt; buffer = owner.Span;
/// Console.WriteLine(buffer.Length); // 4096: exactly the requested length.
/// buffer.Clear(); // The contents are undefined until written.
/// </code>
/// </example>
public ref struct SpanOwner<T>
{
    private readonly Span<T> span;
    private T[]? arrayToReturn;

    /// <summary>
    /// Initializes a buffer of exactly <paramref name="length"/> elements: the start of <paramref name="scratchBuffer"/> if it is large enough, and
    /// otherwise a rented array.
    /// </summary>
    /// <param name="scratchBuffer">The buffer to use for small lengths, typically a <c>stackalloc</c> of a constant size such as
    /// <see cref="Arc.BaseHelper.StackallocThreshold"/>.</param>
    /// <param name="length">The required number of elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    /// <remarks>
    /// The caller's <c>stackalloc</c> is zero-initialized unless <see cref="SkipLocalsInitAttribute"/> is applied to the method that performs it (or
    /// to its type or module).
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SpanOwner(Span<T> scratchBuffer, int length)
    {
        if ((uint)length <= (uint)scratchBuffer.Length)
        {
            this.span = scratchBuffer.Slice(0, length);
            this.arrayToReturn = null;
        }
        else
        {
            T[] array = ArrayPool<T>.Shared.Rent(length);
            this.arrayToReturn = array;
            this.span = array.AsSpan(0, length);
        }
    }

    /// <summary>
    /// Initializes a buffer of exactly <paramref name="length"/> elements in a rented array, for callers without a scratch buffer.
    /// </summary>
    /// <param name="length">The required number of elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="length"/> is negative.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public SpanOwner(int length)
    {
        T[] array = ArrayPool<T>.Shared.Rent(length);
        this.arrayToReturn = array;
        this.span = array.AsSpan(0, length);
    }

    /// <summary>
    /// Gets the buffer. Its length is exactly the requested length.
    /// </summary>
    public readonly Span<T> Span
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => this.span;
    }

    /// <summary>
    /// Returns the rented array to the pool, if one was rented. The span must not be used afterward.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Dispose()
    {
        T[]? array = this.arrayToReturn;
        if (array is not null)
        {
            this.arrayToReturn = null;
            ArrayPool<T>.Shared.Return(array, RuntimeHelpers.IsReferenceOrContainsReferences<T>());
        }
    }
}
