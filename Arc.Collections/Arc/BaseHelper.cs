// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text;

namespace Arc;

/// <summary>
/// Static helpers for text, UTF-8, sums, cyclic numbers, span output, embedded resources, and <see cref="IStringConvertible{T}"/> values.
/// </summary>
/// <remarks>
/// <b>Lines and text:</b> <see cref="SplitLines(ReadOnlySpan{char}, bool)"/>, <see cref="IndexOfLfOrCrLf(ReadOnlySpan{char}, out int)"/>,
/// <see cref="ConvertLfToCrLf(string)"/>, <see cref="RemoveCrAndLfChars(string)"/>,
/// <see cref="CountOccurrences(ReadOnlySpan{char}, ReadOnlySpan{char})"/>, <see cref="IndexOfSeparator(ReadOnlySpan{char})"/>.<br/>
/// <b>Span output:</b> <see cref="TryAppend(ref Span{char}, ref int, ReadOnlySpan{char})"/> and <see cref="CountDecimalChars(int)"/>, for
/// implementing <c>TryFormat</c>.<br/>
/// <b>UTF-8:</b> <see cref="TrimAtFirstNull(ReadOnlySpan{byte})"/> and <see cref="GetCompleteUtf8Length(ReadOnlySpan{byte})"/>.<br/>
/// <b>Cyclic numbers:</b> <see cref="CircularCompareTo(uint, uint)"/>, for sequence numbers that wrap around to zero.<br/>
/// <b>Conversion:</b> <see cref="ConvertToString{T}(T, IConversionOptions?)"/> and
/// <see cref="TryParseFromEnvironmentVariable{T}(string, out T, IConversionOptions?)"/>.<br/>
/// <b>Thread safety:</b> The methods keep no state and can be called concurrently.
/// </remarks>
/// <example>
/// <code>
/// string[] lines = BaseHelper.SplitLines("one\r\n\ntwo\n"); // ["one", "two"]: empty lines are omitted by default.
/// int count = BaseHelper.CountOccurrences("a,b,c", ","); // 2
/// int order = uint.MaxValue.CircularCompareTo(1u); // Negative: 1 comes after uint.MaxValue when the numbers wrap around.
/// </code>
/// </example>
public static class BaseHelper
{
    /// <summary>
    /// The library's limit, in elements, for <c>stackalloc</c> buffers. Pass a buffer of this size to <see cref="Arc.Collections.SpanOwner{T}"/>,
    /// which rents an array for longer lengths.
    /// </summary>
    public const int StackallocThreshold = 1024;

    /// <summary>
    /// The line feed character (<c>\n</c>).
    /// </summary>
    public const char LfChar = '\n';

    /// <summary>
    /// The carriage return character (<c>\r</c>).
    /// </summary>
    public const char CrChar = '\r';

    /// <summary>
    /// The space character.
    /// </summary>
    public const char SpaceChar = ' ';

    /// <summary>
    /// The maximum number of characters required to represent a 32-bit signed integer in decimal format, including the sign.
    /// </summary>
    public const int Int32MaxDecimalChars = 11;

    /// <summary>
    /// The maximum number of characters required to represent a 32-bit unsigned integer in decimal format.
    /// </summary>
    public const int UInt32MaxDecimalChars = 10;

    /// <summary>
    /// The maximum number of characters required to represent a 64-bit signed integer in decimal format, including the sign.
    /// </summary>
    public const int Int64MaxDecimalChars = 20;

    /// <summary>
    /// The maximum number of characters required to represent a 64-bit unsigned integer in decimal format.
    /// </summary>
    public const int UInt64MaxDecimalChars = 20;

    /// <summary>
    /// A 256-entry lookup table indicating whether a character in the range U+0000 to U+00FF
    /// is a separator or whitespace character. See <see cref="IsSeparator(char)"/>.<br/>
    /// The array is shared by the separator helpers; do not modify it.
    /// </summary>
    [Leash.Exempt("Explicit 256-entry lookup data enables direct indexed separator checks without computing character categories during initialization.")]
    public static readonly bool[] SeparatorCharFlags = [
        false, false, false, false, false, false, false, false, false, true, true, true, true, true, false, false, // 0x00-0x0F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x10-0x1F
        true, false, false, false, false, false, false, false, false, false, false, false, true, false, false, false, // 0x20-0x2F
        false, false, false, false, false, false, false, false, false, false, false, true, false, false, false, false, // 0x30-0x3F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x40-0x4F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x50-0x5F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x60-0x6F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x70-0x7F
        false, false, false, false, false, true, false, false, false, false, false, false, false, false, false, false, // 0x80-0x8F
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0x90-0x9F
        true, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xA0-0xAF
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xB0-0xBF
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xC0-0xCF
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xD0-0xDF
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xE0-0xEF
        false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, false, // 0xF0-0xFF
    ];

    private static readonly uint[] Pow10 = [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000,];
    private static readonly ulong[] Pow10B = [1, 10, 100, 1_000, 10_000, 100_000, 1_000_000, 10_000_000, 100_000_000, 1_000_000_000, 10_000_000_000, 100_000_000_000, 1_000_000_000_000, 10_000_000_000_000, 100_000_000_000_000, 1_000_000_000_000_000, 10_000_000_000_000_000, 100_000_000_000_000_000, 1_000_000_000_000_000_000, 10_000_000_000_000_000_000,];

    /// <summary>
    /// Appends text and a line feed (<c>\n</c>), on every platform. <see cref="StringBuilder.AppendLine(string)"/> uses the line ending of the
    /// platform instead.
    /// </summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <param name="value">The text to append before the line feed.</param>
    /// <returns><paramref name="sb"/>, for call chaining.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StringBuilder AppendLf(this StringBuilder sb, string value)
    {
        return sb.Append(value).Append(LfChar);
    }

    /// <summary>
    /// Appends a line feed (<c>\n</c>), on every platform.
    /// </summary>
    /// <param name="sb">The string builder to append to.</param>
    /// <returns><paramref name="sb"/>, for call chaining.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StringBuilder AppendLf(this StringBuilder sb)
    {
        return sb.Append(LfChar);
    }

    /// <summary>
    /// Counts the number of leading space characters in the specified span.
    /// </summary>
    /// <param name="span">The character span to examine.</param>
    /// <returns>
    /// The number of consecutive space characters (<see cref="SpaceChar"/>) at the beginning of the span.<br/>
    /// Returns 0 if the span is empty or does not start with a space character.
    /// </returns>
    public static int CountLeadingSpaces(ReadOnlySpan<char> span)
    {
        var index = span.IndexOfAnyExcept(SpaceChar);
        return index < 0 ? span.Length : index;
    }

    /// <summary>
    /// Splits text into lines at LF (<c>\n</c>) and CRLF (<c>\r\n</c>). A carriage return that is not followed by a line feed stays in the line.
    /// </summary>
    /// <param name="source">The text to split.</param>
    /// <param name="includeEmptyLines"><see langword="true"/> to keep empty lines; <see langword="false"/> (the default) to omit them.</param>
    /// <returns>The lines, without their line endings. If <paramref name="includeEmptyLines"/> is <see langword="true"/>, there is always one more
    /// line than there are line feeds, so text that ends with a line ending yields an empty last line, and empty text yields one empty
    /// line.</returns>
    public static string[] SplitLines(ReadOnlySpan<char> source, bool includeEmptyLines = false)
    {
        if (!includeEmptyLines)
        {
            return SplitNonEmptyLines(source);
        }

        var result = new string[source.Count(LfChar) + 1];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = new string(ReadLine(ref source));
        }

        return result;
    }

    /// <summary>
    /// Determines whether the specified <see cref="Type"/> implements the <see cref="IStringConvertible{T}"/> interface for itself.
    /// </summary>
    /// <param name="type">The type to check. Must not be <see langword="null"/>.</param>
    /// <returns>
    /// <see langword="true"/> if the type implements <see cref="IStringConvertible{T}"/> where <c>T</c> is the type itself; otherwise, <see langword="false"/>.
    /// A derived type that only inherits <see cref="IStringConvertible{T}"/> for its base type returns <see langword="false"/>.
    /// </returns>
    public static bool ImplementsIStringConvertible([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type)
    {
        foreach (var interfaces in type.GetInterfaces())
        {
            if (!interfaces.IsGenericType)
            {
                continue;
            }

            if (interfaces.GetGenericTypeDefinition() != typeof(IStringConvertible<>))
            {
                continue;
            }

            var arg = interfaces.GetGenericArguments()[0];
            if (arg == type)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds the first separator: white space, a comma, or a semicolon. <see cref="IsSeparator(char)"/> lists the exact characters.
    /// </summary>
    /// <param name="span">The characters to search.</param>
    /// <returns>The index of the first separator, or -1 if there is none.</returns>
    public static int IndexOfSeparator(this ReadOnlySpan<char> span)
    {
        const int HeadLength = 16;

        for (var i = 0; i < span.Length; i++)
        {
            if (i == HeadLength && span.Length >= HeadLength * 2)
            {// Separators usually appear earlier, where this loop is faster than a vectorized search.
                var index = span.Slice(HeadLength).IndexOfAny(SeparatorSearch.Values);
                return index < 0 ? -1 : HeadLength + index;
            }

            if (IsSeparator(span[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static class SeparatorSearch
    {// Created on first use. The characters must match IsSeparator.
        internal static readonly SearchValues<char> Values = SearchValues.Create(
            "\t\n\v\f\r ,;\u0085\u00A0\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200A\u2028\u2029\u3000");
    }

    /// <summary>
    /// Determines whether a character is a separator: white space, a comma, or a semicolon.
    /// </summary>
    /// <param name="value">The character to test.</param>
    /// <returns><see langword="true"/> for U+0009 to U+000D, U+0020, <c>,</c>, <c>;</c>, U+0085, U+00A0, U+2000 to U+200A, U+2028, U+2029, and
    /// U+3000; otherwise, <see langword="false"/>. Other Unicode white space is not included.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool IsSeparator(char value)
    {
        if (value <= 0xFF)
        {
            return SeparatorCharFlags[value];
        }

        if (value >= '\u2000' && value <= '\u200A')
        {// U+2000 to U+200A
            return true;
        }
        else if (value == '\u2028' || value == '\u2029' || value == '\u3000')
        {// U+2028, U+2029, U+3000
            return true;
        }

        return false;
    }

    /// <summary>
    /// Counts the non-overlapping occurrences of a substring, using ordinal comparison.
    /// </summary>
    /// <param name="text">The text to search.</param>
    /// <param name="value">The substring to count.</param>
    /// <returns>The number of occurrences, or 0 if <paramref name="value"/> is empty.</returns>
    public static int CountOccurrences(ReadOnlySpan<char> text, ReadOnlySpan<char> value)
        => text.Count(value); // MemoryExtensions.Count is non-overlapping and returns 0 for an empty value.

    /// <summary>
    /// Returns the earlier of two cyclic numbers, as ordered by <see cref="CircularCompareTo(ulong, ulong)"/>.
    /// </summary>
    /// <param name="value1">The first value.</param>
    /// <param name="value2">The second value.</param>
    /// <returns>The value that comes first when the numbers wrap around to zero after their maximum.</returns>
    public static ulong CircularMin(ulong value1, ulong value2)
        => CircularCompareTo(value1, value2) < 0 ? value1 : value2;

    /// <summary>
    /// Returns the later of two cyclic numbers, as ordered by <see cref="CircularCompareTo(ulong, ulong)"/>.
    /// </summary>
    /// <param name="value1">The first value.</param>
    /// <param name="value2">The second value.</param>
    /// <returns>The value that comes last when the numbers wrap around to zero after their maximum.</returns>
    public static ulong CircularMax(ulong value1, ulong value2)
        => CircularCompareTo(value1, value2) >= 0 ? value1 : value2;

    /// <summary>
    /// Compares this value with a specified <see langword="ulong"/> value in a situation where the variables are cyclical (i.e., they reset to zero after reaching their maximum value).<br/>
    /// <paramref name="value1"/> is greater when <c>value1 - value2</c> (with wrap-around) is between 1 and 2^63 - 1.
    /// A difference of exactly 2^63 falls back to ordinary numeric comparison, so the result stays antisymmetric.
    /// </summary>
    /// <remarks>Use within a window narrower than half the integer range. Circular ordering is not transitive over the full range and is unsuitable for unrestricted sorting.</remarks>
    /// <param name="value1">The first value to compare.</param>
    /// <param name="value2">The second value to compare.</param>
    /// <returns>-1 if <paramref name="value1"/> is less than <paramref name="value2"/>; 0 if they are equal; 1 if <paramref name="value1"/> is greater than <paramref name="value2"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CircularCompareTo(this ulong value1, ulong value2)
    {
        var diff = value1 - value2;
        if (diff == 0x8000_0000_0000_0000)
        {
            return value1.CompareTo(value2);
        }
        else if (diff > 0x8000_0000_0000_0000)
        {
            return -1;
        }
        else if (diff > 0)
        {
            return 1;
        }
        else
        {
            return 0;
        }
    }

    /// <summary>
    /// Compares this value with a specified <see langword="uint"/> value in a situation where the variables are cyclical (i.e., they reset to zero after reaching their maximum value).<br/>
    /// <paramref name="value1"/> is greater when <c>value1 - value2</c> (with wrap-around) is between 1 and 2^31 - 1.
    /// A difference of exactly 2^31 falls back to ordinary numeric comparison, so the result stays antisymmetric.
    /// </summary>
    /// <remarks>Use within a window narrower than half the integer range. Circular ordering is not transitive over the full range and is unsuitable for unrestricted sorting.</remarks>
    /// <param name="value1">The first value to compare.</param>
    /// <param name="value2">The second value to compare.</param>
    /// <returns>-1 if <paramref name="value1"/> is less than <paramref name="value2"/>; 0 if they are equal; 1 if <paramref name="value1"/> is greater than <paramref name="value2"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CircularCompareTo(this uint value1, uint value2)
    {
        var diff = value1 - value2;
        if (diff == 0x8000_0000)
        {
            return value1.CompareTo(value2);
        }
        else if (diff > 0x8000_0000)
        {
            return -1;
        }
        else if (diff > 0)
        {
            return 1;
        }
        else
        {
            return 0;
        }
    }

    /// <summary>
    /// Removes every occurrence of a character in place. Use the returned span: the length of <paramref name="input"/> itself does not change.
    /// </summary>
    /// <param name="input">The characters to modify.</param>
    /// <param name="value">The character to remove.</param>
    /// <returns>The start of <paramref name="input"/> that holds the remaining characters. The contents of <paramref name="input"/> after it are
    /// unspecified.</returns>
    public static Span<char> RemoveAllOccurrences(Span<char> input, char value)
    {
        var idx = input.IndexOf(value);
        if (idx < 0)
        {
            return input;
        }

        var sourcePosition = idx + 1;
        var destinationPosition = idx;
        while (true)
        {
            idx = input.Slice(sourcePosition).IndexOf(value);
            if (idx < 0)
            {
                var span = input.Slice(sourcePosition);
                span.CopyTo(input.Slice(destinationPosition));
                destinationPosition += span.Length;
                return input.Slice(0, destinationPosition);
            }
            else
            {
                var span = input.Slice(sourcePosition, idx);
                span.CopyTo(input.Slice(destinationPosition));
                destinationPosition += idx;
                sourcePosition += idx + 1;
            }
        }
    }

    /// <summary>
    /// Removes every occurrence of a character from a string.
    /// </summary>
    /// <param name="input">The string to process.</param>
    /// <param name="value">The character to remove.</param>
    /// <returns>A string without the character, or <paramref name="input"/> itself if it is <see langword="null"/>, empty, or does not contain the
    /// character.</returns>
    public static string RemoveAllOccurrences(string input, char value)
    {
        if (string.IsNullOrEmpty(input))
        {
            return input;
        }

        var newlineCount = input.AsSpan().Count(value);
        if (newlineCount == 0)
        {
            return input;
        }

        var resultLength = input.Length - newlineCount;
        return string.Create(resultLength, (Input: input, Value: value), static (span, state) =>
        {
            var source = state.Input.AsSpan();
            if (source.Length - span.Length > (source.Length >> 4))
            {// Dense: copying character by character is faster than searching for each occurrence.
                var position = 0;
                foreach (var c in state.Input)
                {
                    if (c != state.Value)
                    {
                        span[position++] = c;
                    }
                }

                return;
            }

            // Sparse: copy the runs between occurrences.
            while (true)
            {
                var index = source.IndexOf(state.Value);
                if (index < 0)
                {
                    source.CopyTo(span);
                    return;
                }

                source.Slice(0, index).CopyTo(span);
                span = span.Slice(index);
                source = source.Slice(index + 1);
            }
        });
    }

    /// <summary>
    /// Removes every carriage return and line feed from a string.
    /// </summary>
    /// <param name="input">The string to process.</param>
    /// <returns>A string without line endings, <paramref name="input"/> itself if it contains none, or <see cref="string.Empty"/> if it is
    /// <see langword="null"/> or empty.</returns>
    public static string RemoveCrAndLfChars(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var firstNewline = input.AsSpan().IndexOfAny(CrChar, LfChar);
        if (firstNewline < 0)
        {
            return input;
        }

        var rest = input.AsSpan(firstNewline + 1);
        var newlineCount = 1 + rest.Count(CrChar) + rest.Count(LfChar);

        var resultLength = input.Length - newlineCount;
        return string.Create(resultLength, input, static (span, src) =>
        {
            if (src.Length - span.Length > (src.Length >> 4))
            {// Dense: copying character by character is faster than searching for each newline.
                var position = 0;
                for (var i = 0; i < src.Length; i++)
                {
                    if (src[i] != CrChar && src[i] != LfChar)
                    {
                        span[position++] = src[i];
                    }
                }

                return;
            }

            // Sparse: copy the runs between newlines.
            var source = src.AsSpan();
            while (true)
            {
                var index = source.IndexOfAny(CrChar, LfChar);
                if (index < 0)
                {
                    source.CopyTo(span);
                    return;
                }

                source.Slice(0, index).CopyTo(span);
                span = span.Slice(index);
                source = source.Slice(index + 1);
            }
        });
    }

    /// <summary>
    /// Finds where to cut a buffer of UTF-8 text so that a character split at its end is left for the next read.
    /// </summary>
    /// <param name="bytes">The UTF-8 bytes received so far.</param>
    /// <returns>The length without an incomplete trailing character. Only the last bytes are inspected, so this does not validate the text.</returns>
    public static int GetCompleteUtf8Length(ReadOnlySpan<byte> bytes)
    {
        var length = bytes.Length;
        if (length == 0)
        {// Empty buffer
            return 0;
        }

        var i = length - 1;
        if (bytes[i] <= 0x7F)
        {// ASCII byte
            return length;
        }

        var continuationCount = 0;
        while (i >= 0 && (bytes[i] & 0b1100_0000) == 0b1000_0000)
        {
            continuationCount++;
            i--;
        }

        if (i < 0)
        {
            return 0;
        }

        int sequenceLength;
        if ((bytes[i] & 0b1110_0000) == 0b1100_0000)
        {
            sequenceLength = 2;
        }
        else if ((bytes[i] & 0b1111_0000) == 0b1110_0000)
        {
            sequenceLength = 3;
        }
        else if ((bytes[i] & 0b1111_1000) == 0b1111_0000)
        {
            sequenceLength = 4;
        }
        else
        {
            return i + 1;
        }

        var expectedContinuationCount = sequenceLength - 1;
        if (continuationCount < expectedContinuationCount)
        {
            return i;
        }

        return continuationCount == expectedContinuationCount ? length : i + sequenceLength;
    }

    /// <summary>
    /// Computes the sum of signed bytes, using SIMD instructions when available.
    /// </summary>
    /// <param name="data">The values to add.</param>
    /// <returns>The sum. A sum outside the range of <see cref="int"/> wraps around without an exception.</returns>
    public static int Sum(ReadOnlySpan<sbyte> data)
    {
        long sum = 0;
        int i = 0;

        if (Avx2.IsSupported && data.Length >= 32)
        {
            var signBit = Vector256.Create((byte)0x80);
            var accumulator = Vector256<ulong>.Zero;
            var start = i;

            for (; i <= data.Length - 32; i += 32)
            {
                var values = Unsafe.ReadUnaligned<Vector256<byte>>(ref Unsafe.As<sbyte, byte>(ref Unsafe.Add(ref MemoryMarshal.GetReference(data), i)));
                var shifted = Avx2.Xor(values, signBit);
                var partialSums = Avx2.SumAbsoluteDifferences(shifted, Vector256<byte>.Zero).AsUInt64();
                accumulator = Avx2.Add(accumulator, partialSums);
            }

            sum += (long)(accumulator.GetElement(0) + accumulator.GetElement(1) + accumulator.GetElement(2) + accumulator.GetElement(3)) - ((long)(i - start) * 128);
        }

        if (Sse2.IsSupported)
        {
            var signBit = Vector128.Create((byte)0x80);
            var accumulator = Vector128<ulong>.Zero;
            var start = i;

            for (; i <= data.Length - 16; i += 16)
            {
                var values = Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.As<sbyte, byte>(ref Unsafe.Add(ref MemoryMarshal.GetReference(data), i)));
                var shifted = Sse2.Xor(values, signBit);
                var partialSums = Sse2.SumAbsoluteDifferences(shifted, Vector128<byte>.Zero).AsUInt64();
                accumulator = Sse2.Add(accumulator, partialSums);
            }

            sum += (long)(accumulator.GetElement(0) + accumulator.GetElement(1)) - ((long)(i - start) * 128);
        }

        for (; i < data.Length; i++)
        {
            sum += data[i];
        }

        return unchecked((int)sum);
    }

    /// <summary>
    /// Computes the sum of unsigned bytes, using SIMD instructions when available.
    /// </summary>
    /// <param name="data">The values to add.</param>
    /// <returns>The sum.</returns>
    public static ulong Sum(ReadOnlySpan<byte> data)
    {
        ulong acc = 0;
        ref byte p = ref MemoryMarshal.GetReference(data);
        int len = data.Length;
        int i = 0;

        if (Avx2.IsSupported)
        {
            var accumulator = Vector256<ulong>.Zero;
            for (; i <= len - 32; i += 32)
            {
                var v256 = Unsafe.ReadUnaligned<Vector256<byte>>(ref Unsafe.Add(ref p, i));
                var sad = Avx2.SumAbsoluteDifferences(v256, Vector256<byte>.Zero).AsUInt64();
                accumulator = Avx2.Add(accumulator, sad);
            }

            acc += accumulator.GetElement(0) + accumulator.GetElement(1) + accumulator.GetElement(2) + accumulator.GetElement(3);
        }

        if (Sse2.IsSupported)
        {
            var accumulator = Vector128<ulong>.Zero;
            for (; i <= len - 16; i += 16)
            {
                var v128 = Unsafe.ReadUnaligned<Vector128<byte>>(ref Unsafe.Add(ref p, i));
                var sad = Sse2.SumAbsoluteDifferences(v128, Vector128<byte>.Zero).AsUInt64();
                accumulator = Sse2.Add(accumulator, sad);
            }

            acc += accumulator.GetElement(0) + accumulator.GetElement(1);
        }

        for (; i < len; i++)
        {
            acc += data[i];
        }

        return acc;
    }

    /// <summary>
    /// Finds the first LF or CRLF line ending. Standalone carriage returns are ignored.
    /// </summary>
    /// <param name="text">The span of characters to search.</param>
    /// <param name="newLineLength">When this method returns, contains the length of the detected line ending:
    /// 1 for LF (<see cref="LfChar"/>), 2 for CRLF (<c>\r\n</c>), or 0 if no line ending is found.</param>
    /// <returns>The zero-based index of the line ending (the carriage return of a CRLF pair) in the text span, or -1 if no line ending is found.</returns>
    public static int IndexOfLfOrCrLf(ReadOnlySpan<char> text, out int newLineLength)
    {// \r\n (CrLf) or \n (Lf)
        var index = text.IndexOf(LfChar);
        if (index < 0)
        {// Not found
            newLineLength = 0;
            return -1;
        }
        else if (index > 0 && text[index - 1] == CrChar)
        {// \r\n (CrLf)
            newLineLength = 2;
            return index - 1;
        }
        else
        {// \n (Lf)
            newLineLength = 1;
            return index;
        }
    }

    /// <summary>
    /// Converts all line feed (<see cref="LfChar"/>) characters in the input string to carriage return and line feed ("\r\n") pairs,
    /// except where the line feed is already preceded by a carriage return. Standalone carriage returns are unchanged.
    /// </summary>
    /// <param name="text">The input string to convert line endings for. Must not be <see langword="null"/>.</param>
    /// <returns>
    /// A new string with all line feed characters converted to CRLF pairs, unless already in CRLF format.
    /// If no conversion is necessary, returns the original string.
    /// </returns>
    public static string ConvertLfToCrLf(string text)
    {
        var firstLf = text.IndexOf(LfChar);
        if (firstLf < 0)
        {// No line feed
            return text;
        }

        var extra = CountLfWithoutCr(text, firstLf);
        if (extra == 0)
        {
            return text;
        }

        return extra > (text.Length >> 6)
            ? string.Create(text.Length + extra, text, static (destination, source) => CopyLfToCrLfDense(source, destination))
            : string.Create(text.Length + extra, text, static (destination, source) => CopyLfToCrLfSparse(source, destination));
    }

    /// <summary>
    /// Writes a character to the start of a span and advances the span, for implementing <c>TryFormat</c> methods.
    /// </summary>
    /// <param name="destination">The remaining buffer. When the method succeeds, it starts after the written character.</param>
    /// <param name="written">The total number of characters written. It is increased when the method succeeds.</param>
    /// <param name="c">The character to write.</param>
    /// <returns><see langword="true"/> if the character was written; <see langword="false"/> if the span is empty, in which case nothing
    /// changes.</returns>
    public static bool TryAppend(scoped ref Span<char> destination, ref int written, char c)
    {
        if (destination.Length == 0)
        {
            return false;
        }

        written += 1;
        destination[0] = c;
        destination = destination.Slice(1);
        return true;
    }

    /// <summary>
    /// Writes characters to the start of a span and advances the span, for implementing <c>TryFormat</c> methods.
    /// </summary>
    /// <param name="destination">The remaining buffer. When the method succeeds, it starts after the written characters.</param>
    /// <param name="written">The total number of characters written. It is increased when the method succeeds.</param>
    /// <param name="span">The characters to write.</param>
    /// <returns><see langword="true"/> if all characters were written; <see langword="false"/> if they do not fit, in which case nothing
    /// changes.</returns>
    public static bool TryAppend(scoped ref Span<char> destination, ref int written, scoped ReadOnlySpan<char> span)
    {
        if (destination.Length < span.Length)
        {
            return false;
        }

        span.CopyTo(destination);
        destination = destination.Slice(span.Length);
        written += span.Length;
        return true;
    }

    /// <summary>
    /// Returns the number of characters required to represent a 32-bit signed integer in decimal format, including the sign if negative.
    /// </summary>
    /// <param name="value">The 32-bit signed integer value.</param>
    /// <returns>The number of decimal characters required to represent the value.</returns>
    public static int CountDecimalChars(int value)
    {
        return value >= 0
            ? CountDecimalChars((uint)value)
            : CountDecimalChars(unchecked((uint)-value)) + 1;
    }

    /// <summary>
    /// Returns the number of characters required to represent a 32-bit unsigned integer in decimal format.
    /// </summary>
    /// <param name="value">The 32-bit unsigned integer value.</param>
    /// <returns>The number of decimal characters required to represent the value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CountDecimalChars(uint value)
    {
        if (value == 0)
        {
            return 1;
        }

        int bits = 32 - BitOperations.LeadingZeroCount(value);
        int log10 = (bits * 1233) >> 12;
        return log10 + ((value >= Pow10[log10]) ? 1 : 0);
    }

    /// <summary>
    /// Returns the number of characters required to represent a 64-bit signed integer in decimal format, including the sign if negative.
    /// </summary>
    /// <param name="value">The 64-bit signed integer value.</param>
    /// <returns>The number of decimal characters required to represent the value.</returns>
    public static int CountDecimalChars(long value)
    {
        return value >= 0
            ? CountDecimalChars((ulong)value)
            : CountDecimalChars(unchecked((ulong)-value)) + 1;
    }

    /// <summary>
    /// Returns the number of characters required to represent a 64-bit unsigned integer in decimal format.
    /// </summary>
    /// <param name="value">The 64-bit unsigned integer value.</param>
    /// <returns>The number of decimal characters required to represent the value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CountDecimalChars(ulong value)
    {
        if (value == 0)
        {
            return 1;
        }

        int bits = 64 - BitOperations.LeadingZeroCount(value);
        int log10 = (bits * 1233) >> 12;
        return log10 + ((value >= Pow10B[log10]) ? 1 : 0);
    }

    /// <summary>
    /// Loads an embedded resource of an assembly as a byte array.
    /// </summary>
    /// <param name="assembly">The assembly that contains the resource, for example <c>typeof(Program).Assembly</c>. <see langword="null"/> selects
    /// Arc.Collections itself, not the calling assembly.</param>
    /// <param name="resourceName">The resource name without the assembly name, for example <c>Resources.Data.txt</c>. The resource that is loaded is
    /// <c>{assembly name}.{resourceName}</c>.</param>
    /// <param name="data">The contents of the resource, or <see langword="null"/> if it was not loaded.</param>
    /// <returns><see langword="true"/> if the resource was loaded; <see langword="false"/> if it was not found or any exception occurred.</returns>
    public static bool TryLoadResource(Assembly? assembly, string resourceName, [MaybeNullWhen(false)] out byte[] data)
    {
        try
        {
            assembly ??= Assembly.GetExecutingAssembly();
            using var stream = assembly.GetManifestResourceStream(assembly.GetName().Name + "." + resourceName);
            if (stream is null)
            {
                data = default;
                return false;
            }

            var length = checked((int)stream.Length);
            data = GC.AllocateUninitializedArray<byte>(length);
            stream.ReadExactly(data);
            return true;
        }
        catch
        {
            data = default;
            return false;
        }
    }

    /// <summary>
    /// Throws an <see cref="ArgumentOutOfRangeException"/> indicating a size mismatch.
    /// </summary>
    /// <param name="argumentName">The name of the argument.</param>
    /// <param name="expectedSize">The expected size, in bytes.</param>
    /// <exception cref="ArgumentOutOfRangeException">Always thrown.</exception>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowSizeMismatchException(string argumentName, int expectedSize)
    {
        throw new ArgumentOutOfRangeException(argumentName, $"The {argumentName} length must be {expectedSize} bytes.");
    }

    /// <summary>
    /// Gets the bytes before the first null byte, for reading null-terminated UTF-8 text from a fixed-size buffer.
    /// </summary>
    /// <param name="utf8">The bytes to trim.</param>
    /// <returns>The bytes before the first null byte, or all bytes if there is none.</returns>
    public static ReadOnlySpan<byte> TrimAtFirstNull(ReadOnlySpan<byte> utf8)
    {
        var firstNull = utf8.IndexOf((byte)0);
        if (firstNull < 0)
        {
            return utf8;
        }
        else
        {
            return utf8.Slice(0, firstNull);
        }
    }

    /// <summary>
    /// Gets the bytes before the first null byte, for reading null-terminated UTF-8 text from a fixed-size buffer.
    /// </summary>
    /// <param name="utf8">The bytes to trim.</param>
    /// <returns>A copy of the bytes before the first null byte, or <paramref name="utf8"/> itself if it contains no null byte.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="utf8"/> is <see langword="null"/>.</exception>
    public static byte[] TrimAtFirstNull(byte[] utf8)
    {
        var firstNull = Array.IndexOf(utf8, (byte)0);
        if (firstNull < 0)
        {
            return utf8;
        }
        else
        {
            return utf8.AsSpan(0, firstNull).ToArray();
        }
    }

    /// <summary>
    /// Parses a value from text, and from an environment variable if the text cannot be parsed. Useful for command-line options with a fallback.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="source">The text to parse first. It may be empty.</param>
    /// <param name="environmentVariableName">The name of the environment variable to parse if <paramref name="source"/> cannot be parsed.</param>
    /// <param name="result">The parsed value, or the default value if neither was parsed.</param>
    /// <param name="conversionOptions">Options passed to the parser, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if a value was parsed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environmentVariableName"/> is <see langword="null"/> and <paramref name="source"/>
    /// cannot be parsed.</exception>
    /// <remarks>
    /// Characters after the parsed value are ignored, because the number of characters read by <see cref="IStringConvertible{T}.TryParse"/> is not
    /// checked.
    /// </remarks>
    public static bool TryParseFromSourceOrEnvironmentVariable<T>(ReadOnlySpan<char> source, string environmentVariableName, [MaybeNullWhen(false)] out T result, IConversionOptions? conversionOptions = default)
        where T : IStringConvertible<T>
    {
        // 1st Source
        if (T.TryParse(source, out result!, out _, conversionOptions))
        {// source.Length > 0 &&
            return true;
        }

        // 2nd: Environment variable
        if (Environment.GetEnvironmentVariable(environmentVariableName) is { } source2)
        {
            if (T.TryParse(source2, out result!, out _, conversionOptions))
            {
                return true;
            }
        }

        result = default;
        return false;
    }

    /// <summary>
    /// Parses a value from an environment variable.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="environmentVariableName">The name of the environment variable.</param>
    /// <param name="result">The parsed value, or the default value if parsing failed.</param>
    /// <param name="conversionOptions">Options passed to the parser, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if the variable exists and was parsed; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environmentVariableName"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// Characters after the parsed value are ignored, because the number of characters read by <see cref="IStringConvertible{T}.TryParse"/> is not
    /// checked.
    /// </remarks>
    public static bool TryParseFromEnvironmentVariable<T>(string environmentVariableName, [MaybeNullWhen(false)] out T result, IConversionOptions? conversionOptions = default)
        where T : IStringConvertible<T>
    {
        if (Environment.GetEnvironmentVariable(environmentVariableName) is { } source &&
            T.TryParse(source, out result!, out _, conversionOptions))
        {
            return true;
        }

        // Do not expose a partial result reported by a failed parse.
        result = default;
        return false;
    }

    /// <summary>
    /// Formats an <see cref="IStringConvertible{T}"/> value as a string.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="obj">The value to format.</param>
    /// <param name="conversionOptions">Options passed to the formatter, or <see langword="null"/>.</param>
    /// <returns>The formatted string, or an empty string if neither length is available or <see cref="IStringConvertible{T}.TryFormat"/> returns
    /// <see langword="false"/>.</returns>
    /// <remarks>
    /// The buffer has the length <see cref="IStringConvertible{T}.GetStringLength"/>, or <see cref="IStringConvertible{T}.MaxStringLength"/> when
    /// that is negative. It is not enlarged if <paramref name="conversionOptions"/> require more space. Exceptions from the formatter propagate.
    /// </remarks>
    [SkipLocalsInit]
    public static string ConvertToString<T>(this T obj, IConversionOptions? conversionOptions = default)
        where T : IStringConvertible<T>
    { // MemoryMarshal.CreateSpan<char>(ref MemoryMarshal.GetReference(str.AsSpan()), str.Length);
        var length = obj.GetStringLength();
        if (length < 0)
        {
            length = T.MaxStringLength;
        }

        if (length < 0)
        {
            return string.Empty;
        }

        using var owner = new Arc.Collections.SpanOwner<char>(stackalloc char[StackallocThreshold], length);
        return obj.TryFormat(owner.Span, out var written, conversionOptions)
            ? new string(owner.Span.Slice(0, written))
            : string.Empty;
    }

    /// <summary>
    /// Formats an <see cref="IStringConvertible{T}"/> value as UTF-8 bytes.
    /// </summary>
    /// <typeparam name="T">The type of the value.</typeparam>
    /// <param name="obj">The value to format.</param>
    /// <param name="conversionOptions">Options passed to the formatter, or <see langword="null"/>.</param>
    /// <returns>The UTF-8 bytes, or an empty array if neither length is available or <see cref="IStringConvertible{T}.TryFormat"/> returns
    /// <see langword="false"/>.</returns>
    /// <remarks>
    /// The value is formatted as in <see cref="ConvertToString{T}(T, IConversionOptions?)"/> and then encoded. <see cref="IUtf8Convertible{T}"/> is
    /// not used.
    /// </remarks>
    [SkipLocalsInit]
    public static byte[] ConvertToUtf8<T>(this T obj, IConversionOptions? conversionOptions = default)
        where T : IStringConvertible<T>
    { // MemoryMarshal.CreateSpan<char>(ref MemoryMarshal.GetReference(str.AsSpan()), str.Length);
        var length = obj.GetStringLength();
        if (length < 0)
        {
            length = T.MaxStringLength;
        }

        if (length < 0)
        {
            return Array.Empty<byte>();
        }

        using var owner = new Arc.Collections.SpanOwner<char>(stackalloc char[StackallocThreshold], length);
        if (!obj.TryFormat(owner.Span, out var written, conversionOptions))
        {
            return Array.Empty<byte>();
        }

        var result = owner.Span.Slice(0, written);
        var array = GC.AllocateUninitializedArray<byte>(Encoding.UTF8.GetByteCount(result));
        length = Encoding.UTF8.GetBytes(result, array);
        Debug.Assert(length == array.Length, string.Empty);
        return array;
    }

    [SkipLocalsInit]
    private static string[] SplitNonEmptyLines(ReadOnlySpan<char> source)
    {
        // Collect the lines in a single scan, then allocate the result with its exact length.
        Span<(int Start, int Length)> lines = stackalloc (int Start, int Length)[StackallocThreshold / 8];
        (int Start, int Length)[]? rentedArray = null;
        var count = 0;
        var rest = source;
        while (rest.Length > 0)
        {
            var start = source.Length - rest.Length;
            var length = ReadLine(ref rest).Length;
            if (length > 0)
            {
                if (count == lines.Length)
                {
                    GrowLines(ref lines, ref rentedArray);
                }

                lines[count++] = (start, length);
            }
        }

        var result = count == 0 ? [] : new string[count];
        for (var i = 0; i < result.Length; i++)
        {
            var (start, length) = lines[i];
            result[i] = new string(source.Slice(start, length));
        }

        if (rentedArray is not null)
        {
            ArrayPool<(int Start, int Length)>.Shared.Return(rentedArray);
        }

        return result;
    }

    /// <summary>
    /// Returns the first line of <paramref name="source"/> without its line break, and removes both from <paramref name="source"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ReadOnlySpan<char> ReadLine(ref ReadOnlySpan<char> source)
    {
        var line = source;
        var length = source.IndexOf(LfChar);
        if (length < 0)
        {// Last line: a trailing carriage return stays in the line.
            source = default;
            return line;
        }

        source = source.Slice(length + 1);
        if (length > 0 && line[length - 1] == CrChar)
        {
            length--;
        }

        return line.Slice(0, length);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void GrowLines(ref Span<(int Start, int Length)> lines, ref (int Start, int Length)[]? rentedArray)
    {
        var newArray = ArrayPool<(int Start, int Length)>.Shared.Rent(lines.Length * 2);
        lines.CopyTo(newArray);
        if (rentedArray is not null)
        {
            ArrayPool<(int Start, int Length)>.Shared.Return(rentedArray);
        }

        rentedArray = newArray;
        lines = newArray;
    }

    private static int CountLfWithoutCr(string text, int index)
    {
        var count = 0;
        if (index == 0)
        {// Nothing precedes the first character, which is a line feed.
            count++;
            index++;
        }

        ref var reference = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(text.AsSpan()));
        if (Vector256.IsHardwareAccelerated)
        {
            for (; index <= text.Length - Vector256<ushort>.Count; index += Vector256<ushort>.Count)
            {
                var lf = Vector256.Equals(Vector256.LoadUnsafe(ref reference, (nuint)index), Vector256.Create((ushort)LfChar));
                var afterCr = Vector256.Equals(Vector256.LoadUnsafe(ref reference, (nuint)index - 1), Vector256.Create((ushort)CrChar));
                count += Vector256.CountWhereAllBitsSet(Vector256.AndNot(lf, afterCr));
            }
        }

        if (Vector128.IsHardwareAccelerated)
        {
            for (; index <= text.Length - Vector128<ushort>.Count; index += Vector128<ushort>.Count)
            {
                var lf = Vector128.Equals(Vector128.LoadUnsafe(ref reference, (nuint)index), Vector128.Create((ushort)LfChar));
                var afterCr = Vector128.Equals(Vector128.LoadUnsafe(ref reference, (nuint)index - 1), Vector128.Create((ushort)CrChar));
                count += Vector128.CountWhereAllBitsSet(Vector128.AndNot(lf, afterCr));
            }
        }

        for (; index < text.Length; index++)
        {
            if (text[index] == LfChar && text[index - 1] != CrChar)
            {
                count++;
            }
        }

        return count;
    }

    private static void CopyLfToCrLfDense(string source, Span<char> destination)
    {
        var i = 0;
        var position = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            ref var sourceReference = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(source.AsSpan()));
            ref var destinationReference = ref Unsafe.As<char, ushort>(ref MemoryMarshal.GetReference(destination));
            while (i <= source.Length - Vector128<ushort>.Count)
            {
                // Copy a whole block, which fits because the rest of the destination is never shorter than the rest of the source,
                // then continue at the first line feed in it, if any.
                var block = Vector128.LoadUnsafe(ref sourceReference, (nuint)i);
                block.StoreUnsafe(ref destinationReference, (nuint)position);
                var lf = Vector128.Equals(block, Vector128.Create((ushort)LfChar)).ExtractMostSignificantBits();
                if (lf == 0)
                {
                    i += Vector128<ushort>.Count;
                    position += Vector128<ushort>.Count;
                    continue;
                }

                var offset = BitOperations.TrailingZeroCount(lf);
                i += offset;
                position += offset;
                if (i == 0 || source[i - 1] != CrChar)
                {
                    destination[position++] = CrChar;
                }

                destination[position++] = LfChar;
                i++;
                while ((uint)i < (uint)source.Length && source[i] == LfChar)
                {// Blank lines: no carriage return precedes these line feeds.
                    destination[position++] = CrChar;
                    destination[position++] = LfChar;
                    i++;
                }
            }
        }

        for (; i < source.Length; i++)
        {
            var c = source[i];
            if (c == LfChar && (i == 0 || source[i - 1] != CrChar))
            {
                destination[position++] = CrChar;
            }

            destination[position++] = c;
        }
    }

    private static void CopyLfToCrLfSparse(string source, Span<char> destination)
    {
        var span = source.AsSpan();
        while (true)
        {
            var index = span.IndexOf(LfChar);
            if (index < 0)
            {
                span.CopyTo(destination);
                return;
            }

            span.Slice(0, index).CopyTo(destination);
            destination = destination.Slice(index);
            if (index == 0 || span[index - 1] != CrChar)
            {// The character before index 0 is either nothing or the previous line feed.
                destination[0] = CrChar;
                destination = destination.Slice(1);
            }

            destination[0] = LfChar;
            destination = destination.Slice(1);
            span = span.Slice(index + 1);
        }
    }
}
