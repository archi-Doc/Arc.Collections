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
/// Builds strings using pooled character arrays.
/// </summary>
/// <remarks>
/// Dispose the builder to return its resources, and do not copy it while it owns resources.
/// <see cref="ToString" /> returns an independent string that remains valid after disposal.
/// Overloads without a format provider format values with the invariant culture,
/// and <c>AppendLine</c> appends a line feed (<c>'\n'</c>) only.
/// If formatting a value throws, the exception propagates and the builder keeps its previous contents.
/// </remarks>
public ref struct PooledStringBuilder
{
    /// <summary>
    /// The default size, in characters, of the first rented chunk.
    /// </summary>
    public const int DefaultInitialCapacity = 512;

    /// <summary>
    /// The maximum requested size, in characters, of a rented chunk.<br/>
    /// A formatted value that does not fit in a chunk of this size is appended through its string representation.
    /// </summary>
    public const int MaxChunkCapacity = 32 * 1024;

    /// <summary>
    /// The maximum number of reusable segments retained in the segment pool.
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
    /// Appends the formatted representation of a value using the invariant culture.
    /// </summary>
    /// <typeparam name="T">The type of value to append.</typeparam>
    /// <param name="value">The value to format and append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append<T>(T value)
        where T : ISpanFormattable
    {
        this.Append<T>(value, default, DefaultFormatProvider);
    }

    /// <summary>
    /// Appends the formatted representation of a value using the specified format and format provider.
    /// </summary>
    /// <typeparam name="T">The type of value to append.</typeparam>
    /// <param name="value">The value to format and append.</param>
    /// <param name="format">The optional format string to apply during formatting.</param>
    /// <param name="formatProvider">
    /// The format provider that supplies culture-specific formatting information,
    /// or <see langword="null"/> to use the default of <typeparamref name="T"/>
    /// (the current culture for built-in numeric and date and time types).
    /// </param>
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
    /// Appends a contiguous range of characters.
    /// </summary>
    /// <param name="value">The characters to append.</param>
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
    /// Appends the invariant string representation of a Boolean value.
    /// </summary>
    /// <param name="value">The Boolean value to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Append(bool value)
        => this.Append(value ? "True" : "False");

    /// <summary>
    /// Appends a line feed character.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine()
        => this.Append(BaseHelper.LfChar);

    /// <summary>
    /// Appends a contiguous range of characters followed by a line feed character.
    /// </summary>
    /// <param name="value">The characters to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine(scoped ReadOnlySpan<char> value)
    {
        this.Append(value);
        this.Append(BaseHelper.LfChar);
    }

    /// <summary>
    /// Appends the formatted representation of a value using the invariant culture,
    /// followed by a line feed character.
    /// </summary>
    /// <typeparam name="T">The type of value to append.</typeparam>
    /// <param name="value">The value to format and append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine<T>(T value)
        where T : ISpanFormattable
    {
        this.Append(value);
        this.Append(BaseHelper.LfChar);
    }

    /// <summary>
    /// Appends the formatted representation of a value using the specified format
    /// and format provider, followed by a line feed character.
    /// </summary>
    /// <typeparam name="T">The type of value to append.</typeparam>
    /// <param name="value">The value to format and append.</param>
    /// <param name="format">The optional format string to apply during formatting.</param>
    /// <param name="formatProvider">
    /// The format provider that supplies culture-specific formatting information,
    /// or <see langword="null"/> to use the default of <typeparamref name="T"/>
    /// (the current culture for built-in numeric and date and time types).
    /// </param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AppendLine<T>(T value, scoped ReadOnlySpan<char> format, IFormatProvider? formatProvider)
        where T : ISpanFormattable
    {
        this.Append(value, format, formatProvider);
        this.Append('\n');
    }

    /// <summary>
    /// Creates a string containing all characters written to this builder.
    /// </summary>
    /// <returns>
    /// A string containing the builder's current contents, or <see cref="string.Empty"/> if the builder is empty.
    /// </returns>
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
    /// Removes all characters from this builder while retaining the current
    /// character array for subsequent writes.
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
    /// Returns all rented character arrays and segments to their pools and resets the builder.
    /// </summary>
    /// <remarks>The builder can be reused after disposal, and calling this method more than once is safe.</remarks>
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
    /// Ensures that the builder ends with a space unless it already ends with a space or line feed.
    /// </summary>
    /// <remarks>An empty builder is unchanged.</remarks>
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
    /// Ensures that the builder ends with a blank line represented by two consecutive line feed characters.
    /// </summary>
    /// <remarks>An empty builder or a single line feed is unchanged.</remarks>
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
