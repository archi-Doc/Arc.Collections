// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Arc;
using Arc.Collections;
using Xunit;

namespace XunitTest;

public class QualityCoverageTest
{
    [Fact]
    public void FormattedValueNeverRetriesTheSameBufferSizeAfterClear()
    {
        var value = new RecordingFormattable(new string('x', 5000));
        var builder = new PooledStringBuilder();
        try
        {
            builder.Append('a');
            builder.Clear(); // Retains an empty chunk.
            builder.Append(value);

            Assert.Equal(value.Text, builder.ToString());
            Assert.True(value.Sizes.Count > 1);
            for (var i = 1; i < value.Sizes.Count; i++)
            {
                Assert.True(value.Sizes[i] > value.Sizes[i - 1]);
            }
        }
        finally
        {
            builder.Dispose();
        }
    }

    [Fact]
    public void SeparatorSearchAgreesWithIsSeparatorForEveryCharacter()
    {
        Span<char> text = stackalloc char[2];
        text[0] = 'x';
        for (var i = 0; i <= char.MaxValue; i++)
        {
            text[1] = (char)i;
            Assert.Equal(BaseHelper.IsSeparator((char)i) ? 1 : -1, ((ReadOnlySpan<char>)text).IndexOfSeparator());
        }
    }

    [Theory]
    [InlineData('x')]
    [InlineData('あ')]
    public void SeparatorSearchInLongTextAgreesWithIsSeparator(char filler)
    {
        // Long text is searched one character at a time first, and then with a separate vectorized set of separators.
        var separators = new List<char>();
        var text = new char[40];
        Array.Fill(text, filler);
        for (var i = 0; i <= char.MaxValue; i++)
        {
            var isSeparator = BaseHelper.IsSeparator((char)i);
            if (isSeparator)
            {
                separators.Add((char)i);
            }

            text[30] = (char)i;
            Assert.Equal(isSeparator ? 30 : -1, new ReadOnlySpan<char>(text).IndexOfSeparator());
        }

        Assert.Equal(24, separators.Count);
        foreach (var length in new[] { 15, 16, 17, 31, 32, 33, 47, 48, 49, 100 })
        {
            text = new char[length];
            Array.Fill(text, filler);
            Assert.Equal(-1, new ReadOnlySpan<char>(text).IndexOfSeparator());

            // Filled from the end, so the first separator is always followed by others.
            for (var i = length - 1; i >= 0; i--)
            {
                text[i] = separators[i % separators.Count];
                Assert.Equal(i, new ReadOnlySpan<char>(text).IndexOfSeparator());
            }
        }
    }

    [Fact]
    public void CountDecimalCharsMatchesFormattingAtEveryDigitAndBitBoundary()
    {
        var values = new List<ulong> { 0, ulong.MaxValue };
        for (var i = 0; i < 64; i++)
        {
            values.AddRange([(1ul << i) - 1, 1ul << i, (1ul << i) + 1]);
        }

        for (var power = 1ul; ; power *= 10)
        {
            values.AddRange([power - 1, power, power + 1]);
            if (power > ulong.MaxValue / 10)
            {
                break;
            }
        }

        foreach (var x in values)
        {
            Assert.Equal(x.ToString(CultureInfo.InvariantCulture).Length, BaseHelper.CountDecimalChars(x));
            foreach (var y in (long[])[unchecked((long)x), unchecked(-(long)x)])
            {
                Assert.Equal(y.ToString(CultureInfo.InvariantCulture).Length, BaseHelper.CountDecimalChars(y));
                Assert.Equal(((int)y).ToString(CultureInfo.InvariantCulture).Length, BaseHelper.CountDecimalChars((int)y));
                Assert.Equal(((uint)y).ToString(CultureInfo.InvariantCulture).Length, BaseHelper.CountDecimalChars((uint)y));
            }
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1000, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(1025, 2048)]
    [InlineData(0, 16 * 1024 * 1024)]
    [InlineData(-1, 16 * 1024 * 1024)]
    [InlineData(int.MaxValue, 1 << 30)]
    public void PoolFactoriesRoundTheLargestBucketAlike(int maxArrayLength, long largestBucket)
    {
        // Every bucket retains the minimum of two arrays, and bucket lengths are 1, 2, 4, ... up to the largest.
        var expected = 2 * ((2 * largestBucket) - 1);
        Assert.Equal(expected, BytePool.CreateFlat(maxArrayLength, 1).CalculateMaxMemoryUsage());
        Assert.Equal(expected, BytePool.CreateExponential(maxArrayLength, 1).CalculateMaxMemoryUsage());
    }

    [Fact]
    public void IntegerBatchesAreSortedForEveryIntegerType()
    {
        CheckBatches(static x => (sbyte)x);
        CheckBatches(static x => (byte)x);
        CheckBatches(static x => (short)x);
        CheckBatches(static x => (ushort)x);
        CheckBatches(static x => x);
        CheckBatches(static x => (uint)x);
        CheckBatches(static x => (long)x << 20);
        CheckBatches(static x => (ulong)x);
        CheckBatches(static x => (char)x);
        CheckBatches(static x => (Int128)x << 70);
        CheckBatches(static x => (UInt128)x);

        static void CheckBatches<T>(Func<int, T> convert)
        {
            var random = new Random(42);
            var expected = new List<T>();
            var list = new OrderedList<T>();
            for (var batch = 0; batch < 20; batch++)
            {
                var values = new T[random.Next(1, 200)];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = convert(random.Next(-1000, 1000));
                }

                list.AddRange(values);
                expected.AddRange(values);
                expected.Sort();
                Assert.Equal(expected, list);
                Assert.Equal(values.Order(), new OrderedList<T>(values));
            }
        }
    }

    [Fact]
    public void IntegerBatchAfterExistingElementsIsSortedInPlace()
    {
        var list = new OrderedList<int>(Enumerable.Range(0, 100));
        var enumerator = list.GetEnumerator();
        list.AddRange(Enumerable.Range(99, 100).Reverse().ToArray());

        Assert.Equal(Enumerable.Range(0, 100).Concat(Enumerable.Range(99, 100)), list);
        var moved = false;
        try
        {
            moved = enumerator.MoveNext();
            Assert.Fail("The enumerator must be invalidated.");
        }
        catch (InvalidOperationException)
        {
            Assert.False(moved);
        }
    }

    [Fact]
    public void EqualButDistinctValuesKeepTheirOrderInBatches()
    {
        // 0.0 and -0.0 compare equal, so an unsorted batch must still be sorted stably.
        var values = Enumerable.Range(0, 200).Select(x => x % 3 == 0 ? 0.0 : (x % 3 == 1 ? -0.0 : 1000 - x)).ToArray();
        var list = new OrderedList<double>(values);
        Assert.Equal(values.OrderBy(x => x).Select(BitConverter.DoubleToInt64Bits), list.Select(BitConverter.DoubleToInt64Bits));

        // Custom comparers can also treat different integers as equal.
        var byTens = Comparer<int>.Create(static (x, y) => (x / 10).CompareTo(y / 10));
        var integers = Enumerable.Range(0, 200).Reverse().ToArray();
        Assert.Equal(integers.OrderBy(x => x, byTens), new OrderedList<int>(integers, byTens));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void MovingAnyNodeToEitherEndMatchesLinkedList(int count)
    {
        for (var index = 0; index < count; index++)
        {
            foreach (var first in (bool[])[true, false])
            {
                var expected = Enumerable.Range(0, count).ToList();
                expected.RemoveAt(index);
                expected.Insert(first ? 0 : count - 1, index);

                var list = new UnorderedLinkedList<int>(Enumerable.Range(0, count));
                var node = list.Find(index)!;
                using var enumerator = ((IEnumerable<int>)list).GetEnumerator();
                if (first)
                {
                    list.MoveToFirst(node);
                }
                else
                {
                    list.MoveToLast(node);
                }

                Assert.Equal(expected, list);
                var backward = new List<int>();
                for (var x = list.Last; x is not null; x = x.Previous)
                {
                    backward.Add(x.Value);
                }

                backward.Reverse();
                Assert.Equal(expected, backward);

                if (index != (first ? 0 : count - 1))
                {
                    Assert.Throws<InvalidOperationException>(() => enumerator.MoveNext());
                }
                else
                {
                    Assert.True(enumerator.MoveNext()); // Nothing was moved.
                }
            }
        }
    }

    [Fact]
    public void ListConstructorRejectsANullKeyFromACustomDictionary()
    {
        var source = new NullKeyDictionary();
        Assert.Throws<ArgumentNullException>("key", () => new OrderedKeyValueList<string, int>(source));
    }

    [Fact]
    public void Utf8HashtableKeepsArrayKeysAndCopiesSpanKeys()
    {
        byte[][] keys = ["a"u8.ToArray(), "b"u8.ToArray(), "c"u8.ToArray(), "d"u8.ToArray(), "e"u8.ToArray(), "f"u8.ToArray()];
        var table = new Utf8Hashtable<int>();
        byte[]? received = null;

        Assert.True(table.TryAdd(keys[0], 0));
        table.AddOrUpdate(keys[1], 1);
        table.GetOrAdd(keys[2], x =>
        {
            received = x;
            return 2;
        });
        Assert.Same(keys[2], received);

        Assert.True(table.TryAdd(keys[3].AsSpan(), 3));
        table.AddOrUpdate(keys[4].AsSpan(), 4);
        table.GetOrAdd(keys[5].AsSpan(), x =>
        {
            received = x;
            return 5;
        });

        var stored = table.ToKeyValuePairs().OrderBy(x => x.Value).Select(x => x.Key).ToArray();
        Assert.Same(received, stored[5]);
        for (var i = 0; i < keys.Length; i++)
        {
            Assert.Equal(keys[i], stored[i]);
            Assert.Equal(i < 3, ReferenceEquals(keys[i], stored[i]));
        }
    }

    [Fact]
    public void ContainsValueHandlesNullInTheCollectionAndTheArgument()
    {
        var map = new OrderedMap<int, string?>();
        var multiMap = new OrderedMultiMap<int, string?>();
        Assert.False(map.ContainsValue(null));
        Assert.False(multiMap.ContainsValue(null));

        map.Add(1, "a");
        multiMap.Add(1, "a");
        Assert.False(map.ContainsValue(null));
        Assert.False(multiMap.ContainsValue(null));

        map.Add(0, null);
        multiMap.Add(1, null);
        Assert.True(map.ContainsValue(null));
        Assert.True(multiMap.ContainsValue(null));
        Assert.True(map.ContainsValue("a"));
        Assert.True(multiMap.ContainsValue("a"));
        Assert.False(map.ContainsValue("b"));
        Assert.False(multiMap.ContainsValue("b"));
    }

    private sealed class NullKeyDictionary : IDictionary<string, int>
    {
        private readonly string[] keys = ["b", null!, "a"];
        private readonly int[] values = [1, 2, 3];

        public ICollection<string> Keys => this.keys;

        public ICollection<int> Values => this.values;

        public int Count => this.keys.Length;

        public bool IsReadOnly => true;

        public int this[string key]
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Add(string key, int value) => throw new NotSupportedException();

        public void Add(KeyValuePair<string, int> item) => throw new NotSupportedException();

        public void Clear() => throw new NotSupportedException();

        public bool Contains(KeyValuePair<string, int> item) => throw new NotSupportedException();

        public bool ContainsKey(string key) => throw new NotSupportedException();

        public void CopyTo(KeyValuePair<string, int>[] array, int arrayIndex) => throw new NotSupportedException();

        public bool Remove(string key) => throw new NotSupportedException();

        public bool Remove(KeyValuePair<string, int> item) => throw new NotSupportedException();

        public bool TryGetValue(string key, out int value) => throw new NotSupportedException();

        public IEnumerator<KeyValuePair<string, int>> GetEnumerator() => throw new NotSupportedException();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw new NotSupportedException();
    }

    private sealed class RecordingFormattable : ISpanFormattable
    {
        public RecordingFormattable(string text)
        {
            this.Text = text;
        }

        public string Text { get; }

        public List<int> Sizes { get; } = new();

        public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
        {
            this.Sizes.Add(destination.Length);
            var copied = this.Text.AsSpan().TryCopyTo(destination);
            charsWritten = copied ? this.Text.Length : 0;
            return copied;
        }

        public string ToString(string? format, IFormatProvider? formatProvider) => this.Text;
    }
}
