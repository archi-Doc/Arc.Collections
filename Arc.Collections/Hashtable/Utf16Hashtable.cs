// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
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
/// A thread-safe hash table with string keys, lock-free lookups, and lookup by span without allocating a key.
/// </summary>
/// <typeparam name="TValue">The type of values in the hashtable.</typeparam>
/// <remarks>
/// <b>Use when:</b> Several threads share the table and most operations are lookups, for example to resolve names in parsed text. For single-threaded
/// use, or to enumerate the entries, choose <see cref="Utf16UnorderedMap{TValue}"/>.<br/>
/// <b>Keys:</b> Every key-taking member accepts <c>string</c> and <c>ReadOnlySpan&lt;char&gt;</c>. Compared by content (ordinal), without validation,
/// normalization, or case folding. A span key is copied to a new string only when an entry is added. A <c>string</c> key is stored as is.<br/>
/// <b>Existing keys:</b> <c>TryAdd</c> keeps the stored value and returns <see langword="false"/>; <c>AddOrUpdate</c> replaces it; <c>GetOrAdd</c>
/// returns it.<br/>
/// <b>Limits:</b> There is no indexer and no enumerator. <see cref="ToArray"/> and <see cref="ToKeyValuePairs"/> return snapshots.<br/>
/// <b>Thread safety:</b> All members can be called concurrently. Writes take an internal lock; lookups do not, and see each key either before or
/// after a concurrent write. <see cref="Count"/> is updated separately and may briefly lag behind lookups. Access to the values themselves is not
/// synchronized.<br/>
/// <b>Maximum size:</b> 2^29 + 1 (536,870,913) items. Adding another key throws <see cref="InvalidOperationException"/>.
/// </remarks>
/// <example>
/// <code>
/// var table = new Utf16Hashtable&lt;int&gt;();
/// table.AddOrUpdate("alice", 1);
/// Console.WriteLine(table.TryAdd("alice", 2)); // False: the value is kept.
/// var bob = table.GetOrAdd("bob", static key =&gt; key.Length);
/// Console.WriteLine(bob); // 3
/// ReadOnlySpan&lt;char&gt; input = "id=alice";
/// Console.WriteLine(table.TryGetValue(input.Slice(3), out var id) ? id : -1); // 1 (no key is allocated)
/// </code>
/// </example>
public class Utf16Hashtable<TValue>
{
    private const int MaximumCapacity = 1 << 30;

    private sealed class Item
    {
        internal readonly string Key;
        internal readonly TValue Value;
        internal readonly int Hash;
        internal readonly Item? Next;

        internal Item(string key, TValue value, int hash, Item? next)
        {
            this.Key = key;
            this.Value = value;
            this.Hash = hash;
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
    /// Initializes a new instance of the <see cref="Utf16Hashtable{TValue}"/> class that is empty.
    /// </summary>
    /// <param name="capacity">The number of items the hashtable can hold before it grows for the first time.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacity"/> is negative or greater than 2^29 (536,870,912).</exception>
    public Utf16Hashtable(int capacity = 4)
    {
        this.table = new Item?[HashtableHelper.CalculateCapacity(capacity)];
    }

    /// <summary>
    /// Copies all values to a new array, in no particular order.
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

            var table = this.table;
            var values = new TValue[this.count];
            var n = 0;

            for (var i = 0; i < table.Length; i++)
            {
                for (var item = table[i]; item is not null; item = item.Next)
                {
                    values[n++] = item.Value;
                }
            }

            return values;
        }
    }

    /// <summary>
    /// Copies all key-value pairs to a new array, in no particular order.
    /// </summary>
    /// <returns>A consistent snapshot of the pairs, or an empty array if the hashtable is empty.</returns>
    /// <remarks>
    /// The snapshot is taken under the write lock.
    /// </remarks>
    public KeyValuePair<string, TValue>[] ToKeyValuePairs()
    {
        using (this.lockObject.EnterScope())
        {
            if (this.count == 0)
            {
                return Array.Empty<KeyValuePair<string, TValue>>();
            }

            var table = this.table;
            var pairs = new KeyValuePair<string, TValue>[this.count];
            var n = 0;

            for (var i = 0; i < table.Length; i++)
            {
                for (var item = table[i]; item is not null; item = item.Next)
                {
                    pairs[n++] = new(item.Key, item.Value);
                }
            }

            return pairs;
        }
    }

    /// <summary>
    /// Adds a key-value pair if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the pair was added; <see langword="false"/> if the key already exists.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public bool TryAdd(string key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.AddInternal(key, key, value, false);
    }

    /// <summary>
    /// Adds a key-value pair if the key does not already exist. An existing value is left unchanged.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="value">The value to store.</param>
    /// <returns><see langword="true"/> if the pair was added; <see langword="false"/> if the key already exists.</returns>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public bool TryAdd(ReadOnlySpan<char> key, TValue value)
        => this.AddInternal(key, null, value, false);

    /// <summary>
    /// Adds a key-value pair, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public void AddOrUpdate(string key, TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        this.AddInternal(key, key, value, true);
    }

    /// <summary>
    /// Adds a key-value pair, or replaces the value if the key already exists.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="value">The value to store.</param>
    /// <exception cref="InvalidOperationException">The key is absent and the hashtable already holds the maximum number of items.</exception>
    public void AddOrUpdate(ReadOnlySpan<char> key, TValue value)
        => this.AddInternal(key, null, value, true);

    /// <summary>
    /// Gets the value associated with the specified key, or adds a value created by a factory if the key does not exist.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="valueFactory">The function that creates the value. It receives <paramref name="key"/>.</param>
    /// <returns>The existing value, or the newly added value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> or <paramref name="valueFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="valueFactory"/> modified this hashtable in a way that invalidates the insertion,
    /// or the hashtable already holds the maximum number of items.</exception>
    /// <remarks>
    /// The factory runs under the write lock, at most once per call and only while the key is absent; other writers wait until it returns, so keep it
    /// short. It must not modify this hashtable. A modification that would invalidate the insertion (to the same bucket, a resize, or
    /// <see cref="Clear"/>) throws <see cref="InvalidOperationException"/>. If the factory or the insertion throws, nothing is added; side effects of
    /// the factory are not rolled back, and a created value is not disposed.
    /// </remarks>
    public TValue GetOrAdd(string key, Func<string, TValue> valueFactory)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(valueFactory);

        if (this.TryGetValue(key, out var value, out var hash))
        {
            return value;
        }

        return this.GetOrAddSlow(key, key, hash, valueFactory);
    }

    /// <summary>
    /// Gets the value associated with the specified key, or adds a value created by a factory if the key does not exist.
    /// </summary>
    /// <param name="key">The key. It is copied to a new string only when an entry is added.</param>
    /// <param name="valueFactory">The function that creates the value. It receives the copy of <paramref name="key"/> that the hashtable
    /// stores.</param>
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
    public TValue GetOrAdd(ReadOnlySpan<char> key, Func<string, TValue> valueFactory)
    {
        ArgumentNullException.ThrowIfNull(valueFactory);

        if (this.TryGetValue(key, out var value, out var hash))
        {
            return value;
        }

        return this.GetOrAddSlow(key, null, hash, valueFactory);
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key, without taking a lock.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryGetValue(key, out value, out _);
    }

    /// <summary>
    /// Attempts to get the value associated with the specified key, without taking a lock or allocating a key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the value associated with <paramref name="key"/> if found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(ReadOnlySpan<char> key, [MaybeNullWhen(false)] out TValue value)
        => this.TryGetValue(key, out value, out _);

    /// <summary>
    /// Determines whether the hashtable contains the specified key, without taking a lock.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(string key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Determines whether the hashtable contains the specified key, without taking a lock or allocating a key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(ReadOnlySpan<char> key)
        => this.TryGetValue(key, out _);

    /// <summary>
    /// Attempts to remove the item with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public bool TryRemove(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryRemove(key.AsSpan(), out _);
    }

    /// <summary>
    /// Attempts to remove the item with the specified key, and returns its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the removed value if the key was found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    public bool TryRemove(string key, [MaybeNullWhen(false)] out TValue value)
    {
        ArgumentNullException.ThrowIfNull(key);
        return this.TryRemove(key.AsSpan(), out value);
    }

    /// <summary>
    /// Attempts to remove the item with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    public bool TryRemove(ReadOnlySpan<char> key)
        => this.TryRemove(key, out _);

    /// <summary>
    /// Attempts to remove the item with the specified key, and returns its value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">When this method returns, the removed value if the key was found; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the item was removed; <see langword="false"/> if the key does not exist.</returns>
    public bool TryRemove(ReadOnlySpan<char> key, [MaybeNullWhen(false)] out TValue value)
    {
        var hash = GetHashCode(key);
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var bucketIndex = hash & (table.Length - 1);
            var head = table[bucketIndex];

            for (var item = head; item is not null; item = item.Next)
            {
                if (item.Hash != hash || !key.SequenceEqual(item.Key))
                {
                    continue;
                }

                value = item.Value;

                // Rebuild the chain without the target, cloning only the prefix,
                // so that nodes visible to lock-free readers are never mutated.
                var newHead = item.Next;
                for (var p = head; !ReferenceEquals(p, item); p = p.Next!)
                {
                    newHead = new Item(p!.Key, p.Value, p.Hash, newHead);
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

    private bool AddInternal(ReadOnlySpan<char> key, string? stringKey, TValue value, bool updateValue)
    {
        var hash = GetHashCode(key);
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var bucketIndex = hash & (table.Length - 1);
            var head = table[bucketIndex];

            for (var item = head; item is not null; item = item.Next)
            {
                if (item.Hash != hash || !key.SequenceEqual(item.Key))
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

            if (this.count > (table.Length >> 1))
            {
                this.RebuildTable();

                table = this.table;
                bucketIndex = hash & (table.Length - 1);
                head = table[bucketIndex];
            }

            // Materialize the string only when actually inserting.
            stringKey ??= key.ToString();
            var newItem = new Item(stringKey, value, hash, head);

            Volatile.Write(ref table[bucketIndex], newItem);
            Volatile.Write(ref this.count, this.count + 1);

            return true;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Leash.Exempt("Return the value and computed hash together so GetOrAdd reuses the lock-free lookup hash without a second key scan or allocation.")]
    private bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value, out int hash)
    {
        var table = Volatile.Read(ref this.table);
        hash = GetHashCode(key.AsSpan());
        var item = Volatile.Read(ref table[hash & (table.Length - 1)]);

        while (item is not null)
        {
            // string.Equals short-circuits on reference equality, which the span-based
            // comparison cannot do; callers that hold the stored string instance
            // (or interned literals) skip the character comparison entirely.
            if (item.Hash == hash && string.Equals(key, item.Key))
            {
                value = item.Value;
                return true;
            }

            item = item.Next;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Leash.Exempt("Return the value and computed hash together so GetOrAdd reuses the lock-free lookup hash without a second key scan or allocation.")]
    private bool TryGetValue(ReadOnlySpan<char> key, [MaybeNullWhen(false)] out TValue value, out int hash)
    {
        var table = Volatile.Read(ref this.table);
        hash = GetHashCode(key);
        var item = Volatile.Read(ref table[hash & (table.Length - 1)]);

        while (item is not null)
        {
            if (item.Hash == hash && key.SequenceEqual(item.Key))
            {
                value = item.Value;
                return true;
            }

            item = item.Next;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private TValue GetOrAddSlow(ReadOnlySpan<char> key, string? stringKey, int hash, Func<string, TValue> valueFactory)
    {
        using (this.lockObject.EnterScope())
        {
            var table = this.table;
            var bucketIndex = hash & (table.Length - 1);

            var head = table[bucketIndex];
            for (var item = head; item is not null; item = item.Next)
            {
                if (item.Hash == hash && key.SequenceEqual(item.Key))
                {
                    return item.Value;
                }
            }

            stringKey ??= key.ToString();
            var value = valueFactory(stringKey);

            if (!ReferenceEquals(table, this.table) || !ReferenceEquals(head, table[bucketIndex]))
            {// The lock is reentrant, so a factory calling back into this hashtable is not blocked.
                HashtableHelper.ThrowFactoryModifiedTable();
            }

            if (this.count > (table.Length >> 1))
            {
                this.RebuildTable();

                table = this.table;
                bucketIndex = hash & (table.Length - 1);
            }

            var newItem = new Item(stringKey, value, hash, table[bucketIndex]);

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
            var lastBucketIndex = item.Hash & mask;
            for (var next = item.Next; next is not null; next = next.Next)
            {
                var bucketIndex = next.Hash & mask;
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
                var bucketIndex = item.Hash & mask;
                nextTable[bucketIndex] = new Item(item.Key, item.Value, item.Hash, nextTable[bucketIndex]);
            }
        }

        Volatile.Write(ref this.table, nextTable);
    }

    /// <summary>
    /// Replaces a value without modifying nodes visible to lock-free readers.
    /// </summary>
    private static Item ReplaceValue(Item head, Item target, TValue value)
    {
        // Clone only the prefix that points to the replaced node and reuse the
        // immutable suffix, instead of cloning the entire chain.
        var newHead = new Item(target.Key, value, target.Hash, target.Next);
        var item = head;

        while (!ReferenceEquals(item, target))
        {
            newHead = new Item(item.Key, item.Value, item.Hash, newHead);
            item = item.Next!;
        }

        return newHead;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GetHashCode(ReadOnlySpan<char> key)
        => unchecked((int)XxHash3Slim.Hash64(key));
}
