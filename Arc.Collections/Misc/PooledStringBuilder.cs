// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

#pragma warning disable SA1401 // Fields should be private
#pragma warning disable SA1405 // Debug.Assert should provide message text

namespace Arc.Collections;

/// <summary>
/// Builds a string in pooled character arrays, so that only the final string is allocated. A stack-only alternative to
/// <see cref="System.Text.StringBuilder"/>.
/// </summary>
/// <remarks>
/// <b>Use when:</b> A method builds a string from several parts. Declare the builder with <c>using</c> and call <see cref="ToString"/> at the
/// end.<br/>
/// <b>Values:</b> <c>Append</c> accepts characters, spans, strings, Boolean values, and any <see cref="ISpanFormattable"/> such as numbers and dates.
/// Without a format provider, values are formatted with the invariant culture.<br/>
/// <b>Line endings:</b> <c>AppendLine</c> appends <c>\n</c> on every platform.<br/>
/// <b>Lifetime:</b> The string returned by <see cref="ToString"/> is independent and stays valid after <see cref="Clear"/> and
/// <see cref="Dispose"/>.<br/>
/// <b>Do not copy:</b> Pass the builder by <c>ref</c>; copies would return the same arrays twice.<br/>
/// <b>Exceptions:</b> If formatting a value throws, the exception propagates and the builder keeps its previous contents.
/// </remarks>
/// <example>
/// <code>
/// using var builder = new PooledStringBuilder();
/// builder.Append("Total: ");
/// builder.Append(1234.5); // Invariant culture.
/// builder.AppendLine();
/// builder.Append(255, "X4", null);
/// Console.WriteLine(builder.ToString()); // Total: 1234.5 / 00FF
/// </code>
/// </example>
public ref struct PooledStringBuilder
{
    /// <summary>
    /// The minimum size, in characters, of the first chunk.
    /// </summary>
    public const int DefaultInitialCapacity = 512;

    /// <summary>
    /// The maximum size, in characters, that the builder requests for a chunk. A formatted value that does not fit in a chunk of this size is
    /// appended through its string representation.
    /// </summary>
    public const int MaxChunkCapacity = 32 * 1024;

    /// <summary>
    /// The maximum number of internal segment objects retained for reuse.
    /// </summary>
    public const int SegmentPoolCapacity = 1024;

    private static readonly IFormatProvider DefaultFormatProvider = CultureInfo.InvariantCulture;
    private static readonly ArrayPool<char> CharPool = ArrayPool<char>.Shared;
    private static readonly ObjectPool<Segment> SegmentPool = new(static () => new(), SegmentPoolCapacity);

    private char[]? currentArray;
    private Segment? firstSegment;
    private Segment? lastSegment;

    private int length;
    private int currentIndex;
    private int nextChunkCapacity;

    /// <summary>
    /// Gets the number of characters written to this builder.
    /// </summary>
    public readonly int Length => this.length;

    /// <summary>
    /// Appends a character.
    /// </summary>
    /// <param name="value">The character to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(char value)
    {
        var array = this.currentArray;
        var index = this.currentIndex;

        if (array is null)
        {
            array = this.RentChunk(DefaultInitialCapacity);
            this.currentArray = array;
        }
        else if ((uint)index >= (uint)array.Length)
        {
            this.AddSegment(array, index);

            array = this.RentChunk(DefaultInitialCapacity);
            this.currentArray = array;
            index = 0;
        }

        array[index] = value;

        this.currentIndex = index + 1;
        this.length++;
    }

    /// <summary>
    /// Appends the text of a value, formatted with the invariant culture and without allocating an intermediate string.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append<T>(T value)
        where T : ISpanFormattable
    {
        this.Append<T>(value, default, DefaultFormatProvider);
    }

    /// <summary>
    /// Appends the text of a value, formatted with the specified format and format provider.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value to append.</param>
    /// <param name="format">The format string, or an empty span for the default format.</param>
    /// <param name="formatProvider">The format provider. <see langword="null"/> selects the default of <typeparamref name="T"/>, which is the current
    /// culture for built-in numbers and dates; pass <see cref="CultureInfo.InvariantCulture"/> for culture-independent output.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append<T>(T value, scoped ReadOnlySpan<char> format, IFormatProvider? formatProvider)
        where T : ISpanFormattable
    {
        var array = this.currentArray;
        var index = this.currentIndex;

        if (array is not null)
        {
            var destination = array.AsSpan(index);
            if (value.TryFormat(destination, out var charsWritten, format, formatProvider))
            {
                this.currentIndex = index + charsWritten;
                this.length += charsWritten;
                return;
            }
        }

        this.AppendFormattedSlow(value, format, formatProvider, array, index);
    }

    /// <summary>
    /// Appends characters or a string. They are copied, so the span can be stack-allocated and reused.
    /// </summary>
    /// <param name="value">The characters to append. A <see langword="null"/> string appends nothing.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(scoped ReadOnlySpan<char> value)
    {
        if (value.IsEmpty)
        {
            return;
        }

        var array = this.currentArray;
        var index = this.currentIndex;

        if (array is not null)
        {
            var availableLength = array.Length - index;

            // Common fast path: the entire input fits in the current chunk.
            if ((uint)value.Length <= (uint)availableLength)
            {
                value.CopyTo(array.AsSpan(index));

                this.currentIndex = index + value.Length;
                this.length += value.Length;
                return;
            }
        }

        this.AppendSlow(value, array, index);
    }

    /// <summary>
    /// Appends <c>True</c> or <c>False</c>.
    /// </summary>
    /// <param name="value">The Boolean value to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(bool value)
        => this.Append(value ? "True" : "False");

    /// <summary>
    /// Appends a line feed (<c>\n</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine()
        => this.Append(BaseHelper.LfChar);

    /// <summary>
    /// Appends characters or a string, followed by a line feed (<c>\n</c>).
    /// </summary>
    /// <param name="value">The characters to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine(scoped ReadOnlySpan<char> value)
    {
        this.Append(value);
        this.Append(BaseHelper.LfChar);
    }

    /// <summary>
    /// Appends the text of a value, formatted with the invariant culture, followed by a line feed (<c>\n</c>).
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine<T>(T value)
        where T : ISpanFormattable
    {
        this.Append(value);
        this.Append(BaseHelper.LfChar);
    }

    /// <summary>
    /// Appends the text of a value, formatted with the specified format and format provider, followed by a line feed (<c>\n</c>).
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="value">The value to append.</param>
    /// <param name="format">The format string, or an empty span for the default format.</param>
    /// <param name="formatProvider">The format provider. <see langword="null"/> selects the default of <typeparamref name="T"/>, which is the current
    /// culture for built-in numbers and dates; pass <see cref="CultureInfo.InvariantCulture"/> for culture-independent output.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine<T>(T value, scoped ReadOnlySpan<char> format, IFormatProvider? formatProvider)
        where T : ISpanFormattable
    {
        this.Append(value, format, formatProvider);
        this.Append('\n');
    }

    /// <summary>
    /// Creates a string with the contents of the builder. The builder is not changed, and more text can be appended.
    /// </summary>
    /// <returns>A new string, or <see cref="string.Empty"/> if the builder is empty. It stays valid after the builder is cleared or
    /// disposed.</returns>
    public override readonly string ToString()
    {
        if (this.length == 0)
        {
            return string.Empty;
        }

        var array = this.currentArray;
        var index = this.currentIndex;
        var first = this.firstSegment;

        // Most instances use only one rented array.
        if (first is null)
        {
            return new string(array!, 0, index);
        }

        return string.Create(
            this.length,
            new StringCreationState(first, array, index),
            static (destination, state) =>
            {
                var destinationIndex = 0;
                var segment = state.FirstSegment;

                do
                {
                    var writtenLength = segment.WrittenLength;

                    segment.Array!.AsSpan(0, writtenLength).CopyTo(destination.Slice(destinationIndex, writtenLength));

                    destinationIndex += writtenLength;
                    segment = segment.Next;
                }
                while (segment is not null);

                var currentIndex = state.CurrentIndex;
                if (currentIndex != 0)
                {
                    state.CurrentArray.AsSpan(0, currentIndex).CopyTo(destination.Slice(destinationIndex, currentIndex));
                }
            });
    }

    /// <summary>
    /// Removes all characters but keeps the current array, so that the builder can be used for another string.
    /// </summary>
    public void Clear()
    {
        this.ReturnSegments();

        this.firstSegment = null;
        this.lastSegment = null;
        this.currentIndex = 0;
        this.length = 0;
    }

    /// <summary>
    /// Returns the pooled arrays and empties the builder.
    /// </summary>
    /// <remarks>
    /// Strings created by <see cref="ToString"/> stay valid. The builder can be used again, in which case it must be disposed again. Calling this
    /// method more than once is safe.
    /// </remarks>
    public void Dispose()
    {
        if (this.currentArray is not null)
        {
            // char contains no managed references, so clearing is unnecessary.
            CharPool.Return(this.currentArray);
        }

        this.ReturnSegments();

        this = default;
    }

    /// <summary>
    /// Gets the last character written to this builder.
    /// </summary>
    /// <param name="last">
    /// The last character, or <c>'\0'</c> if the builder is empty.
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void GetLastChar(out char last)
    {
        var index = this.currentIndex;
        if (index != 0)
        {
            last = this.currentArray![index - 1];
            return;
        }

        var segment = this.lastSegment;
        if (segment is not null)
        {
            last = segment.Array![segment.WrittenLength - 1];
            return;
        }

        last = default;
    }

    /// <summary>
    /// Gets the last character and the character immediately preceding it.
    /// </summary>
    /// <param name="previous">
    /// The character immediately preceding the last character,
    /// or <c>'\0'</c> if none exists.
    /// </param>
    /// <param name="last">The last character, or <c>'\0'</c> if none exists.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Leash.Exempt("The public API writes the two trailing characters directly to caller-provided outputs; preserve its signature and allocation-free access across pooled segments.")]
    public readonly void GetLastTwoChars(out char previous, out char last)
    {
        var array = this.currentArray;
        var index = this.currentIndex;

        // Both characters are in the current array.
        if (index >= 2)
        {
            previous = array![index - 2];
            last = array[index - 1];
            return;
        }

        var lastSegment = this.lastSegment;

        // The current array contains exactly one character.
        if (index == 1)
        {
            last = array![0];
            previous = lastSegment is null ? default : lastSegment.Array![lastSegment.WrittenLength - 1];
            return;
        }

        // The builder is empty.
        if (lastSegment is null)
        {
            previous = default;
            last = default;
            return;
        }

        // The current array is empty, so read from the last segment.
        var writtenLength = lastSegment.WrittenLength;
        var lastSegmentArray = lastSegment.Array!;

        last = lastSegmentArray[writtenLength - 1];
        if (writtenLength >= 2)
        {
            previous = lastSegmentArray[writtenLength - 2];
            return;
        }

        // The last segment contains only one character.
        // Find the segment immediately preceding it.
        Segment? precedingSegment = null;
        var segment = this.firstSegment;
        while (segment != lastSegment)
        {
            precedingSegment = segment;
            segment = segment!.Next;
        }

        previous = precedingSegment is null ? default : precedingSegment.Array![precedingSegment.WrittenLength - 1];
    }

    /// <summary>
    /// Appends a space, unless the builder is empty or already ends with a space or a line feed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureTrailingSpace()
    {
        char last;

        if (this.currentIndex != 0)
        {
            last = this.currentArray![this.currentIndex - 1];
        }
        else
        {
            var segment = this.lastSegment;
            if (segment is null)
            {
                return;
            }

            last = segment.Array![segment.WrittenLength - 1];
        }

        if (last != BaseHelper.SpaceChar && last != BaseHelper.LfChar)
        {
            this.Append(BaseHelper.SpaceChar);
        }
    }

    /// <summary>
    /// Appends line feeds as needed to end the text with a blank line (<c>\n\n</c>). An empty builder, or one that contains only a line feed, is not
    /// changed.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureTrailingBlankLine()
    {
        if (this.length == 0)
        {// Empty
            return;
        }

        this.GetLastTwoChars(out char previous, out char last);

        if (last != BaseHelper.LfChar)
        {// Text
            this.Append(BaseHelper.LfChar);
            this.Append(BaseHelper.LfChar);
        }
        else if (this.length > 1 && previous != BaseHelper.LfChar)
        {// A\n
            this.Append(BaseHelper.LfChar);
        }

        /*this.GetLastTwoChars(out char previous, out char last);

        if (last != BaseHelper.LfChar)
        {
            this.Append(BaseHelper.LfChar);
            this.Append(BaseHelper.LfChar);
        }
        else if (previous != BaseHelper.LfChar)
        {
            this.Append(BaseHelper.LfChar);
        }*/
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetNextChunkCapacity(int currentCapacity)
    {
        if (currentCapacity >= MaxChunkCapacity / 2)
        {
            return MaxChunkCapacity;
        }

        return currentCapacity << 1;
    }

    /// <summary>
    /// Appends a range across chunks. The state is updated after each chunk,
    /// so the builder stays consistent even if renting the next chunk throws.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AppendSlow(scoped ReadOnlySpan<char> value, char[]? array, int index)
    {
        while (!value.IsEmpty)
        {
            if (array is not null && index >= array.Length)
            {
                this.AddSegment(array, index);
                array = null;
            }

            if (array is null)
            {
                array = this.RentChunk(value.Length);
                this.currentArray = array;
                index = 0;
            }

            var copyLength = Math.Min(array.Length - index, value.Length);
            value.Slice(0, copyLength).CopyTo(array.AsSpan(index));
            value = value.Slice(copyLength);

            index += copyLength;
            this.currentIndex = index;
            this.length += copyLength;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void AppendFormattedSlow<T>(T value, scoped ReadOnlySpan<char> format, IFormatProvider? formatProvider, char[]? array, int index)
        where T : ISpanFormattable
    {
        var minimumCapacity = DefaultInitialCapacity;
        if (array is not null)
        {
            if (index != 0)
            {
                this.AddSegment(array, index);
            }
            else
            {// The value has just failed to fit in this whole chunk, so start with a larger one.
                minimumCapacity = GetNextChunkCapacity(array.Length);
                this.currentArray = null;
                CharPool.Return(array);
            }
        }

        while (true)
        {
            array = this.RentChunk(minimumCapacity);

            bool succeeded;
            int charsWritten;

            try
            {
                succeeded = value.TryFormat(array, out charsWritten, format, formatProvider);
            }
            catch
            {
                CharPool.Return(array);
                throw;
            }

            if (succeeded)
            {
                this.currentArray = array;
                this.currentIndex = charsWritten;
                this.length += charsWritten;
                return;
            }

            var currentLength = array.Length;

            CharPool.Return(array);

            if (currentLength >= MaxChunkCapacity)
            {
                var formatString = format.IsEmpty ? null : format.ToString();
                this.Append(value.ToString(formatString, formatProvider));
                return;
            }

            minimumCapacity = GetNextChunkCapacity(currentLength);
        }
    }

    /// <summary>
    /// Rents a chunk for the expected write, up to <see cref="MaxChunkCapacity"/>, while preserving geometric growth for small writes.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private char[] RentChunk(int minimumCapacity)
    {
        var capacity = this.nextChunkCapacity;
        if (capacity <= 0)
        {
            capacity = DefaultInitialCapacity;
        }

        // Avoid creating many small segments when a large span is appended.
        if (minimumCapacity > capacity)
        {
            capacity = minimumCapacity;
            if (capacity > MaxChunkCapacity)
            {
                capacity = MaxChunkCapacity;
            }
        }

        var array = CharPool.Rent(capacity);
        this.nextChunkCapacity = GetNextChunkCapacity(capacity);
        return array;
    }

    /// <summary>
    /// Adds the full or partially filled current chunk to the end of the segment list. The segment takes over the array,
    /// so the array is returned to the pool only once even if renting the next chunk throws.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddSegment(char[] array, int writtenLength)
    {
        Debug.Assert(writtenLength > 0);
        Debug.Assert(writtenLength <= array.Length);

        var segment = SegmentPool.Rent();
        segment.Array = array;
        segment.WrittenLength = writtenLength;
        segment.Next = null;

        var last = this.lastSegment;
        if (last is null)
        {
            this.firstSegment = segment;
        }
        else
        {
            last.Next = segment;
        }

        this.lastSegment = segment;
        this.currentArray = null;
        this.currentIndex = 0;
    }

    private void ReturnSegments()
    {
        var segment = this.firstSegment;
        while (segment is not null)
        {
            var next = segment.Next;
            var array = segment.Array;

            if (array is not null)
            {
                CharPool.Return(array);
            }

            segment.Array = null;
            segment.Next = null;
            segment.WrittenLength = 0;

            SegmentPool.Return(segment);
            segment = next;
        }
    }

    private readonly struct StringCreationState
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public StringCreationState(Segment firstSegment, char[]? currentArray, int currentIndex)
        {
            this.FirstSegment = firstSegment;
            this.CurrentArray = currentArray;
            this.CurrentIndex = currentIndex;
        }

        public readonly Segment FirstSegment;

        public readonly char[]? CurrentArray;

        public readonly int CurrentIndex;
    }

    private sealed class Segment
    {
        internal char[]? Array;
        internal Segment? Next;
        internal int WrittenLength;
    }
}
