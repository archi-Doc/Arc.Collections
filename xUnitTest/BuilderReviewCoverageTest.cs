// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using Arc;
using Arc.Collections;
using Xunit;

namespace XunitTest;

/// <summary>
/// Covers the append paths of the pooled builders: chunk boundaries, array ownership, finalization, and stack-allocated sources.
/// </summary>
public class BuilderReviewCoverageTest
{
    [Fact]
    public void StringBuilderAcceptsStackAllocatedSpans()
    {
        // The builder is declared outside the spans, so this compiles only while the span parameters are scoped.
        var builder = new PooledStringBuilder();
        try
        {
            Span<char> text = stackalloc char[3];
            "abc".CopyTo(text);
            Span<char> format = stackalloc char[2];
            "D4".CopyTo(format);

            builder.Append(text);
            builder.AppendLine(text);
            builder.Append(12, format, null);
            builder.AppendLine(34, format, null);

            text.Clear(); // The builder keeps its own copy.
            Assert.Equal("abcabc\n00120034\n", builder.ToString());
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Theory]
    [InlineData(PooledStringBuilder.DefaultInitialCapacity - 1)]
    [InlineData(PooledStringBuilder.DefaultInitialCapacity)]
    [InlineData(PooledStringBuilder.DefaultInitialCapacity + 1)]
    [InlineData(100_000)]
    public void StringBuilderAppendsCharactersOneByOneAcrossChunks(int count)
    {
        var expected = CreateText(count);
        var builder = new PooledStringBuilder();
        try
        {
            for (var round = 0; round < 3; round++)
            {
                foreach (var c in expected)
                {
                    builder.Append(c);
                }

                Assert.Equal(count, builder.Length);
                Assert.Equal(expected, builder.ToString());
                builder.GetLastTwoChars(out var previous, out var last);
                Assert.Equal(expected[^2], previous);
                Assert.Equal(expected[^1], last);

                // The builder can be reused after either call.
                if (round == 0)
                {
                    builder.Clear();
                }
                else
                {
                    builder.Dispose();
                }

                Assert.Equal(0, builder.Length);
                Assert.Same(string.Empty, builder.ToString());
            }
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(PooledStringBuilder.DefaultInitialCapacity)]
    [InlineData(PooledStringBuilder.MaxChunkCapacity)]
    [InlineData((3 * PooledStringBuilder.MaxChunkCapacity) + 1)]
    public void StringBuilderAppendsRangesFromEveryChunkState(int length)
    {
        // The current chunk is missing, partially filled, or full when the range is appended.
        var text = CreateText(length);
        foreach (var prefixLength in new[] { 0, 1, PooledStringBuilder.DefaultInitialCapacity - 1, PooledStringBuilder.DefaultInitialCapacity })
        {
            var prefix = new string('-', prefixLength);
            var builder = new PooledStringBuilder();
            try
            {
                builder.Append(prefix);
                builder.Append(text);
                Assert.Equal(prefixLength + length, builder.Length);
                builder.Append('!');
                Assert.Equal(prefix + text + "!", builder.ToString());
            }
            finally
            {
                builder.Dispose();
            }
        }
    }

    [Fact]
    public void StringBuilderReturnsEachArrayOnce()
    {
        // Commits chunks from every path: a character, a range, and a formatted value.
        var builder = new PooledStringBuilder();
        for (var i = 0; i < 3000; i++)
        {
            builder.Append('a');
            builder.Append("bcd");
            builder.Append(12345678);
        }

        Assert.Equal(3000 * 12, builder.Length);
        builder.Dispose();
        builder.Dispose();

        // An array returned twice would be rented twice.
        var pool = ArrayPool<char>.Shared;
        var rented = new List<char[]>();
        try
        {
            for (var capacity = PooledStringBuilder.DefaultInitialCapacity; capacity <= PooledStringBuilder.MaxChunkCapacity; capacity *= 2)
            {
                for (var i = 0; i < 8; i++)
                {
                    rented.Add(pool.Rent(capacity));
                }
            }

            Assert.Equal(rented.Count, new HashSet<char[]>(rented, ReferenceEqualityComparer.Instance).Count);
        }
        finally
        {
            foreach (var array in new HashSet<char[]>(rented, ReferenceEqualityComparer.Instance))
            {
                pool.Return(array);
            }
        }
    }

    [Fact]
    public void SequenceBuilderAcceptsStackAllocatedSpans()
    {
        // The builder is declared outside the span, so this compiles only while the span parameter is scoped.
        var builder = new SequenceBuilder<int>(4);
        try
        {
            Span<int> values = stackalloc int[10];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = i;
            }

            builder.AddRange(values);
            values.Clear(); // The builder keeps its own copy.
            builder.AddRange(values.Slice(0, 2));

            Assert.Equal([0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 0, 0], builder.ToReadOnlySequence().ToArray());
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData((3 * SequenceBuilder<int>.MaxChunkCapacity) + 1)]
    public void SequenceBuilderAppendsRangesFromEveryChunkState(int length)
    {
        // The current chunk is missing, partially filled, or full when the range is appended.
        var range = Enumerable.Range(1000, length).ToArray();
        foreach (var prefixLength in new[] { 0, 1, 15, 16 })
        {
            var prefix = Enumerable.Range(1, prefixLength).ToArray();
            var builder = new SequenceBuilder<int>(16);
            try
            {
                foreach (var x in prefix)
                {
                    builder.Add(x);
                }

                builder.AddRange(range);
                Assert.Equal(prefixLength + length, builder.Length);
                builder.Add(-1);
                builder.AddRange([]);
                Assert.Equal(prefixLength + length + 1, builder.Length);
                Assert.Equal([.. prefix, .. range, -1], builder.ToReadOnlySequence().ToArray());
                Assert.Equal(prefixLength + length + 1, builder.Length);
            }
            finally
            {
                builder.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(1, false)] // One chunk with room left.
    [InlineData(1, true)]
    [InlineData(16, false)] // One full chunk.
    [InlineData(16, true)]
    [InlineData(100, false)] // Two full chunks and a partially filled one.
    [InlineData(100, true)]
    public void SequenceBuilderReleasesEveryWrittenReference(int count, bool finalize)
    {
        // No other code uses the pool of Marker arrays, so the builder rents the arrays returned here.
        var pool = ArrayPool<Marker>.Shared;
        var arrays = new[] { pool.Rent(16), pool.Rent(32), pool.Rent(64) };
        foreach (var array in arrays)
        {
            pool.Return(array);
        }

        var markers = Enumerable.Range(0, count).Select(_ => new Marker()).ToArray();
        var builder = new SequenceBuilder<Marker>(16);
        try
        {
            foreach (var x in markers)
            {
                builder.Add(x);
            }

            if (finalize)
            {
                Assert.Equal(markers, builder.ToReadOnlySequence().ToArray());
            }

            Assert.SkipUnless(
                markers.SequenceEqual(arrays.SelectMany(x => x).Where(x => x is not null)),
                "The array pool was trimmed.");
        }
        finally
        {
            builder.Dispose();
        }

        Assert.All(arrays, array => Assert.All(array, Assert.Null));
    }

    [Theory]
    [InlineData(0)] // Nothing was written, so no chunk was rented.
    [InlineData(1)] // One chunk with room left.
    [InlineData(16)] // One full chunk.
    [InlineData(17)] // A full chunk and a partially filled one.
    [InlineData(48)] // Two full chunks.
    public void SequenceBuilderRejectsAdditionsOnceFinalized(int count)
    {
        CheckFinalizedBuilder(Enumerable.Range(1, count).ToArray(), -1);
        CheckFinalizedBuilder(Enumerable.Range(1, count).Select(x => x.ToString()).ToArray(), "rejected");
    }

    [Fact]
    public void TryAppendAcceptsStackAllocatedSpans()
    {
        var buffer = new char[7];
        Assert.True(TryFormat(buffer, out var written));
        Assert.Equal("0123-ab", new string(buffer, 0, written));
        Assert.False(TryFormat(buffer.AsSpan(0, 6), out written));
        Assert.Equal(5, written); // The span that did not fit was not counted.

        static bool TryFormat(Span<char> destination, out int charsWritten)
        {
            // The destination comes from the caller, so this compiles only while the source parameter is scoped.
            Span<char> digits = stackalloc char[4];
            "0123".CopyTo(digits);

            charsWritten = 0;
            return BaseHelper.TryAppend(ref destination, ref charsWritten, digits) &&
                BaseHelper.TryAppend(ref destination, ref charsWritten, '-') &&
                BaseHelper.TryAppend(ref destination, ref charsWritten, "ab");
        }
    }

    private static string CreateText(int length)
        => string.Create(length, 0, static (span, _) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)('!' + (i % 89)); // 89 is prime, so chunks never start with the same character.
            }
        });

    private static void CheckFinalizedBuilder<T>(T[] values, T rejected)
    {
        var builder = new SequenceBuilder<T>(16);
        try
        {
            foreach (var x in values)
            {
                builder.Add(x);
            }

            var sequence = builder.ToReadOnlySequence();
            for (var i = 0; i < 2; i++)
            {
                Assert.True(AddThrows(ref builder, rejected));
                Assert.True(AddRangeThrows(ref builder, rejected));
                Assert.Equal(values.Length, builder.Length);
                Assert.Equal(values, sequence.ToArray());
                Assert.Equal(values, builder.ToReadOnlySequence().ToArray());
            }
        }
        finally
        {
            builder.Dispose();
        }

        Assert.True(AddThrows(ref builder, rejected));
        Assert.True(AddRangeThrows(ref builder, rejected));
        Assert.Equal(0, builder.Length);
        Assert.True(builder.ToReadOnlySequence().IsEmpty);
        builder.Dispose();
    }

    private static bool AddThrows<T>(ref SequenceBuilder<T> builder, T value)
    {
        try
        {
            builder.Add(value);
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static bool AddRangeThrows<T>(ref SequenceBuilder<T> builder, T value)
    {
        try
        {
            builder.AddRange([value]);
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private sealed class Marker
    {
    }
}
