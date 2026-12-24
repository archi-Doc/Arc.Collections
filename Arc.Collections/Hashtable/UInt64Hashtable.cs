// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;

#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1401
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

namespace Arc.Collections;

/// <summary>
/// A thread-safe hash table with <see langword="ulong"/> keys and lock-free lookups. Comparable to
/// <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey, TValue}"/>, but with a single write lock: it suits tables that are read much
/// more often than written.
/// </summary>
/// <typeparam name="TValue">The type of values in the hashtable.</typeparam>
/// <remarks>
/// <b>Use when:</b> Several threads share the table and most operations are lookups. For single-threaded use, choose
/// <see cref="UnorderedMapSlim{TKey, TValue}"/>.<br/>
/// <b>Existing keys:</b> <see cref="TryAdd"/> keeps the stored value and returns <see langword="false"/>; <see cref="AddOrUpdate"/> replaces it;
/// <see cref="GetOrAdd"/> returns it.<br/>
/// <b>Limits:</b> There is no indexer and no enumerator. <see cref="ToArray"/> returns a snapshot of the values.<br/>
/// <b>Thread safety:</b> All members can be called concurrently. Writes take an internal lock; lookups do not, and see each key either before or
/// after a concurrent write. <see cref="Count"/> is updated separately and may briefly lag behind lookups. Access to the values themselves is not
/// synchronized.<br/>
/// <b>Key distribution:</b> The hash code is the XOR of the two 32-bit halves of the key, without further mixing, so regular patterns such as
/// multiples of a large power of two share a bucket and slow down lookups.<br/>
/// <b>Maximum size:</b> 2^29 (536,870,912) items. Adding another key throws <see cref="InvalidOperationException"/>.
/// </remarks>
/// <example>
/// <code>
/// var table = new UInt64Hashtable&lt;string&gt;();
/// Console.WriteLine(table.TryAdd(1UL, "one")); // True
/// Console.WriteLine(table.TryAdd(1UL, "ONE")); // False: the value is kept.
/// var two = table.GetOrAdd(2UL, static key =&gt; $"value {key}");
/// Console.WriteLine(two); // value 2
/// Console.WriteLine(table.TryGetValue(1UL, out var one) ? one : "none"); // one
/// </code>
/// </example>
public class UInt64Hashtable<TValue>
{
    private const int MaximumCapacity = 1 << 30;

    private sealed class Item
    {
        internal readonly ulong Key;
        internal readonly TValue Value;
        internal readonly Item? Next;

        internal Item(ulong key, TValue value, Item? next)
        {
            this.Key = key;
            this.Value = value;
            this.Next = next;
        }
    }

    private readonly Lock lockObject = new();
    private Item?[] table;
    private int count;

    /// <summary>
    /// Gets the number of items in the hashtable. During concurrent writes the value may be slightly out of date.
    /// </summary>
    public int Count => Volatile.Read(ref this.count);

    /// <summary>
    /// Initializes a new instance of the <see cref="UInt64Hashtable{TValue}"/> class that is empty.
    /// </summary>
    /// <param name="capacity">The number of items the hashtable can hold before it grows for the first time.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative or greater than 2^29 (536,870,912).</exception>
    public UInt64Hashtable(int capacity = 4)
    {
        this.table = new Item?[HashtableHelper.CalculateCapacity(capacity)];
    }

    /// <summary>
    /// Copies all values to a new array, in no particular order. Keys are not available from the hashtable.
    /// </summary>
    /// <returns>A consistent snapshot of the values, or an empty array if the hashtable is empty.</returns>
    /// <remarks>
    /// The snapshot is taken under the write lock.
    /// </remarks>
    public TValue[] ToArray()
    {
        using (this.lockObject.EnterScope())
        {
            if (this.count == 0)
            {
                return Array.Empty<TValue>();
            }

            var count = this.count;
            var values = new TValue[count];
            var table = this.table;
            var n = 0;

            for (var i = 0; i < table.Length; i++)
            {
                var item = table[i];

                while (item is not null)
                {
                    values[n++] = item.Value;
                    item = item.Next;
                }
            }

            return values;
        }
    }

    /// <summary>
    /// Adds a key-value pair if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the pair was added; <see langword="false"/> if the key already exists.</returns>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public bool TryAdd(ulong key, TValue value)
        => this.AddInternal(key, value, false);

    /// <summary>
    /// Adds a key-value pair, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public void AddOrUpdate(ulong key, TValue value)
        => this.AddInternal(key, value, true);

    /// <summary>
    /// Gets the value associated with the specified key, or adds a value created by a factory if the key does not exist.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="valueFactory">The function that creates the value. It receives <paramref name="key"/>.</param>
    /// <returns>The existing value, or the newly added value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="valueFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="valueFactory"/> modified this hashtable in a way that invalidates the insertion,
    /// or the hashtable already holds the maximum number of items.</exception>
    /// <remarks>
    /// The factory runs under the write lock, at most once per call and only while the key is absent; other writers wait until it returns, so keep it
    /// short. It must not modify this hashtable. A modification that would invalidate the insertion (to the same bucket, a resize, or
    /// <see cref="Clear"/>) throws <see cref="InvalidOperationException"/>. If the factory or the insertion throws, nothing is added; side effects of
    /// the factory are not rolled back, and a created value is not disposed.
    /// </remarks>
    public TValue GetOrAdd(ulong key, Func<ulong, TValue> valueFactory)
    {
        ArgumentNullException.ThrowIfNull(valueFactory);

        if (this.TryGetValue(key, out var value))
        {
            return value;
        }

        return this.GetOrAddSlow(key, valueFactory);
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key, without taking a lock.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(ulong key, [MaybeNullWhen(false)] out TValue value)
    {
        var table = Volatile.Read(ref this.table);
        var hash = GetHashCode(key);
        var item = Volatile.Read(ref table[hash & (table.Length - 1)]);

        while (item is not null)
        {
            if (item.Key == key)
            {
                value = item.Value;
                return true;
            }

            item = item.Next;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Determines whether the hashtable contains the specified key, without taking a lock.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(ulong key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Attempts to remove the item with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    public bool TryRemove(ulong key)
        => this.TryRemove(key, out _);

    /// <summary>
    /// Attempts to remove the item with the specified key, and returns its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the removed value if the key was found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    public bool TryRemove(ulong key, [MaybeNullWhen(false)] out TValue value)
    {
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var bucketIndex = GetHashCode(key) & (table.Length - 1);
            var head = table[bucketIndex];

            for (var item = head; item is not null; item = item.Next)
            {
                if (item.Key != key)
                {
                    continue;
                }

                value = item.Value;

                // Rebuild the chain without the target, cloning only the prefix,
                // so that nodes visible to lock-free readers are never mutated.
                var newHead = item.Next;
                for (var p = head; !ReferenceEquals(p, item); p = p.Next!)
                {
                    newHead = new Item(p!.Key, p.Value, newHead);
                }

                Volatile.Write(ref table[bucketIndex], newHead);
                Volatile.Write(ref this.count, this.count - 1);
                return true;
            }

            value = default;
            return false;
        }
    }

    /// <summary>
    /// Removes all items. The capacity is unchanged.
    /// </summary>
    public void Clear()
    {
        using (this.lockObject.EnterScope())
        {
            if (this.count == 0)
            {
                return;
            }

            var table = new Item?[this.table.Length];

            Volatile.Write(ref this.table, table);
            Volatile.Write(ref this.count, 0);
        }
    }

    private bool AddInternal(ulong key, TValue value, bool updateValue)
    {
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var hash = GetHashCode(key);
            var bucketIndex = hash & (table.Length - 1);
            var head = table[bucketIndex];

            for (var item = head; item is not null; item = item.Next)
            {
                if (item.Key != key)
                {
                    continue;
                }

                if (!updateValue)
                {
                    return false;
                }

                var newHead = ReplaceValue(head!, item, value);

                Volatile.Write(ref table[bucketIndex], newHead);

                return false;
            }

            if (this.count >= (table.Length >> 1))
            {
                this.RebuildTable();

                table = this.table;
                bucketIndex = hash & (table.Length - 1);
                head = table[bucketIndex];
            }

            var newItem = new Item(key, value, head);

            // Publish the fully initialized immutable chain.
            Volatile.Write(ref table[bucketIndex], newItem);
            Volatile.Write(ref this.count, this.count + 1);

            return true;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private TValue GetOrAddSlow(ulong key, Func<ulong, TValue> valueFactory)
    {
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var hash = GetHashCode(key);
            var bucketIndex = hash & (table.Length - 1);
            var head = table[bucketIndex];
            var item = head;

            while (item is not null)
            {
                if (item.Key == key)
                {
                    return item.Value;
                }

                item = item.Next;
            }

            var value = valueFactory(key);

            if (!ReferenceEquals(table, this.table) || !ReferenceEquals(head, table[bucketIndex]))
            {// The lock is reentrant, so a factory calling back into this hashtable is not blocked.
                HashtableHelper.ThrowFactoryModifiedTable();
            }

            if (this.count >= (table.Length >> 1))
            {
                this.RebuildTable();

                table = this.table;
                bucketIndex = hash & (table.Length - 1);
            }

            var newItem = new Item(key, value, table[bucketIndex]);

            Volatile.Write(ref table[bucketIndex], newItem);
            Volatile.Write(ref this.count, this.count + 1);

            return value;
        }
    }

    private void RebuildTable()
    {
        var table = this.table;

        if (table.Length >= MaximumCapacity)
        {
            throw new InvalidOperationException(
                "The maximum capacity of the hashtable has been reached.");
        }

        var nextTable = new Item?[table.Length << 1];
        var mask = nextTable.Length - 1;

        for (var i = 0; i < table.Length; i++)
        {
            var head = table[i];
            if (head is null)
            {
                continue;
            }

            // The final run that stays in one bucket can be shared with readers of the old table.
            var item = head;
            var lastRun = item;
            var lastBucketIndex = GetHashCode(item.Key) & mask;
            for (var next = item.Next; next is not null; next = next.Next)
            {
                var bucketIndex = GetHashCode(next.Key) & mask;
                if (bucketIndex != lastBucketIndex)
                {
                    lastBucketIndex = bucketIndex;
                    lastRun = next;
                }
            }

            nextTable[lastBucketIndex] = lastRun;

            // Only the prefix whose links change needs new immutable nodes.
            for (; !ReferenceEquals(item, lastRun); item = item.Next!)
            {
                var bucketIndex = GetHashCode(item.Key) & mask;
                nextTable[bucketIndex] = new Item(item.Key, item.Value, nextTable[bucketIndex]);
            }
        }

        // Publish the completely built table atomically.
        Volatile.Write(ref this.table, nextTable);
    }

    /// <summary>
    /// Replaces a value without mutating nodes visible to lock-free readers.
    /// </summary>
    private static Item ReplaceValue(Item head, Item target, TValue value)
    {
        var newHead = new Item(target.Key, value, target.Next);

        // Clone only the prefix that points to the replaced node.
        var item = head;

        while (!ReferenceEquals(item, target))
        {
            newHead = new Item(item.Key, item.Value, newHead);
            item = item.Next!;
        }

        return newHead;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetHashCode(ulong key)
    {
        return key.GetHashCode();

        // Fibonacci hashing: a single multiply whose high bits are well mixed.
        // ulong.GetHashCode() only XOR-folds the two halves, which degenerates into
        // pathological collision chains under the power-of-two mask for strided or
        // aligned keys (multiples of 4096, pointer-like values, and so on); this
        // costs one multiplication and is robust for such patterns.
        // return (int)((key * 0x9E3779B97F4A7C15UL) >> 32);
    }
}
