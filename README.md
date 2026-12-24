# Arc.Collections

![Nuget](https://img.shields.io/nuget/v/Arc.Collections) ![Build and Test](https://github.com/archi-Doc/Arc.Collections/workflows/Build%20and%20Test/badge.svg)

日本語ドキュメントは[こちら](https://github.com/archi-Doc/Arc.Collections/blob/main/doc/README.jp.md)

- [Overview](#overview)
- [Quick start](#quick-start)
- [Choosing a type](#choosing-a-type)
- [Features](#features): [Lists](#lists) · [Sorted maps and sets](#sorted-maps-and-sets) · [Hash maps and sets](#hash-maps-and-sets) · [UTF-keyed maps and hashtables](#utf-keyed-maps-and-hashtables) · [Linked list, sliding list, and queue](#linked-list-sliding-list-and-queue) · [Pools](#pools) · [Temporary buffers and builders](#temporary-buffers-and-builders) · [Helpers](#helpers)
- [Important notes](#important-notes)
- [Other information](#other-information)

## Overview

Arc.Collections is a C# library for **.NET 11**. It provides collections that the base class library (BCL) does not have, and tools for avoiding memory allocation.

- **Sorted collections**: trees with reusable nodes, range queries, and duplicate keys, and sorted arrays with access by index.
- **Hash maps**: stable node indexes, duplicate keys, and `ref` access to values.
- **UTF-keyed maps and thread-safe hashtables**: lookups by `ReadOnlySpan<byte>` or `ReadOnlySpan<char>` that allocate no key, and lock-free reads.
- **Special-purpose collections**: a linked list with reusable nodes, a sliding window, and a bounded concurrent queue.
- **Pools, buffers, and helpers**: object and byte pools, temporary buffers, string and sequence builders, hashing, and text helpers.

| Namespace | Contents |
| --- | --- |
| `Arc.Collections` | Collections, hashtables, pools, buffers, and `XxHash3Slim` |
| `Arc` | General helpers: `BaseHelper`, `Struct128`, `IStringConvertible<T>`, and others |
| `Arc.Collections.HotMethod` | Specialized binary searches used by the sorted collections |

The names resemble `System.Collections.Generic`, but the types are **not drop-in replacements**: interfaces, duplicate handling, and mutation rules differ.
Read [Important notes](#important-notes) before using them. Every public type also has XML documentation comments with its rules, and the main types have examples.

## Quick start

```sh
dotnet add package Arc.Collections
```

```csharp
using System;
using Arc.Collections;

// A sorted map. Its nodes link to their neighbors.
var map = new OrderedMap<int, string>();
map.Add(3, "three");
map.Add(1, "one");
map.Add(2, "two");
Console.WriteLine(string.Join(", ", map.Keys)); // 1, 2, 3
Console.WriteLine(map.FindNode(2)!.Next!.Value); // three

// A thread-safe hashtable with UTF-8 keys.
var table = new Utf8Hashtable<int>();
table.TryAdd("alice"u8, 1);
Console.WriteLine(table.TryGetValue("alice"u8, out var id) ? id : -1); // 1

// A string builder that uses pooled memory.
using var builder = new PooledStringBuilder();
builder.Append("Total: ");
builder.Append(1234.5);
Console.WriteLine(builder.ToString()); // Total: 1234.5
```

The other samples in this document assume `using System; using System.Collections.Generic; using System.Text; using Arc; using Arc.Collections;`.

## Choosing a type

| You need | Use | Similar BCL type |
| --- | --- | --- |
| Resizable array with span access to its storage | `UnorderedList<T>` | `List<T>` |
| Sorted elements, duplicates, access by index | `OrderedList<T>` | |
| Sorted key/value pairs, duplicate keys, access by index | `OrderedKeyValueList<TKey, TValue>` | `SortedList<TKey, TValue>` |
| Sorted map or set, unique keys | `OrderedMap<TKey, TValue>`, `OrderedSet<T>` | `SortedDictionary<TKey, TValue>`, `SortedSet<T>` |
| Sorted map or set, duplicate keys | `OrderedMultiMap<TKey, TValue>`, `OrderedMultiSet<T>` | |
| Hash map with unique non-null keys, or `ref` access to values | `UnorderedMapSlim<TKey, TValue>` | `Dictionary<TKey, TValue>` |
| Hash map with null keys, duplicate keys, a custom comparer, or node indexes | `UnorderedMap<TKey, TValue>` | `Dictionary<TKey, TValue>` |
| Hash set, optionally with duplicates | `UnorderedSet<T>` | `HashSet<T>` |
| Hash map with text keys, looked up by span | `Utf8UnorderedMap<TValue>`, `Utf16UnorderedMap<TValue>` | `Dictionary<string, TValue>` |
| **Thread-safe** table with text keys | `Utf8Hashtable<TValue>`, `Utf16Hashtable<TValue>` | `ConcurrentDictionary<string, TValue>` |
| **Thread-safe** table with integer keys | `Int32Hashtable<TValue>`, `UInt32Hashtable<TValue>`, `Int64Hashtable<TValue>`, `UInt64Hashtable<TValue>` | `ConcurrentDictionary<int, TValue>` |
| **Thread-safe** first-in, first-out queue with a fixed capacity | `CircularQueue<T>` | `ConcurrentQueue<T>` |
| Linked list whose nodes can be removed and added again | `UnorderedLinkedList<T>` | `LinkedList<T>` |
| Fixed-size window of objects addressed by an increasing position | `SlidingList<T>` | |
| Short list within one method, without allocation for up to four elements | `TemporaryList<T>` | |
| Reuse of interchangeable objects | `ObjectPool<T>` | |
| Reuse of objects that belong to a key | `KeyedObjectCache<TKey, TObject>` | |
| Byte buffer with several owners, or one that crosses threads | `BytePool` | `ArrayPool<byte>` |
| Temporary buffer within one method | `SpanOwner<T>` | `stackalloc` with `ArrayPool<T>` |
| Building a string | `PooledStringBuilder` | `StringBuilder` |
| Building a `ReadOnlySequence<T>` | `SequenceBuilder<T>` | |
| Fast non-cryptographic hash | `XxHash3Slim` | `System.IO.Hashing.XxHash3` |

## Features

### Lists

`UnorderedList<T>` is a resizable array. `OrderedList<T>` keeps its elements sorted, and `OrderedKeyValueList<TKey, TValue>` keeps pairs sorted by key in two parallel arrays.
The sorted lists allow duplicates and keep them in insertion order.

| Member | Description |
| --- | --- |
| `AddRange` | Adds a sequence, array, or span. `OrderedList<T>` sorts and merges the added elements. Not available on `OrderedKeyValueList`. |
| `AsSpan()`, `AsReadOnlySpan()` | Expose the storage of the lists of elements. |
| `EnsureCapacity(n)`, `TrimExcess()` | Reserve and release space. `Clear()` keeps the capacity. |
| `BinarySearch(x)` | Index of the first match, or a negative number whose complement (`~`) is the insertion index. Sorted lists only. |
| `GetLowerBound(x)`, `GetUpperBound(x)` | Index of the first element ≥ `x`, or of the last element ≤ `x`; -1 if there is none. Sorted lists only. |
| `RangeOf(x)`, `RangeOfKey(key)` | Half-open range `(Start, End)` of all matches. |
| `Keys[i]`, `Values[i]`, `RemoveAt(i)`, `RemoveRange(i, n)`, `RemoveAll(key)` | Access `OrderedKeyValueList` by index, and remove a range or all entries of a key. |

```csharp
var list = new OrderedList<int>([3, 1, 2]);
list.Add(2);
Console.WriteLine(string.Join(", ", list)); // 1, 2, 2, 3
var (start, end) = list.RangeOf(2);
Console.WriteLine($"{start}..{end}"); // 1..3

var pairs = new OrderedKeyValueList<int, string>();
pairs.Add(2, "b");
pairs.Add(1, "a");
pairs[2] = "c"; // Adds a second entry with key 2.
Console.WriteLine(pairs.Count); // 3
Console.WriteLine(pairs.Values[0]); // a
```

- `Insert` and the indexer setter of `OrderedList<T>` throw `InvalidOperationException`. It derives from `UnorderedList<T>`, so do not write through a base-class reference or `AsSpan()`: that breaks the sort order.
- `TemporaryList<T>` is a `ref struct` with `Add`, `Count`, `ToArray()`, and `foreach`. Elements after the fourth go to the heap. It needs no disposal; do not copy it.

### Sorted maps and sets

`OrderedMap<TKey, TValue>` and `OrderedSet<T>` are red-black trees with unique keys. `OrderedMultiMap<TKey, TValue>` and `OrderedMultiSet<T>` allow duplicates and keep them in insertion order.
Pass an `IComparer<T>` for a custom order, and `reverse: true` for descending order.

| Member | Description |
| --- | --- |
| `Add(key, value)` | Returns `(Node, NewlyAdded)`. The unique collections keep an existing entry; the multi collections always add. |
| `First`, `Last` (`FirstNode`, `LastNode` on sets) | The ends of the collection, or null. |
| `Node.Previous`, `Node.Next` | Neighbors in sort order. |
| `FindNode(key)`, `FindFirstNode(key)` | Node of a key, or null. The multi collections use `FindFirstNode`. |
| `GetLowerBound(key)`, `GetUpperBound(key)` | First node at or after the key, or last node at or before it; null if there is none. |
| `GetRange(lower, upper)` | First and last nodes of an inclusive range. |
| `RemoveNode(node)` | Removes a node without a search. |
| `Add(key, value, reuse)` | Adds an entry with a removed node instead of allocating one. |
| `SetNodeKey(node, key)`, `SetNodeValue(node, value)` | Change a key (the node moves) or a value (maps only). |
| `EnumerateNodes(key)`, `EnumerateValues(key)`, `Remove(key, value)`, `GetCount(x)`, `RemoveAll(x)` | Work with duplicates. The first three belong to `OrderedMultiMap`; `EnumerateNodes`, `GetCount`, and `RemoveAll` to `OrderedMultiSet`. |

`OrderedSet<T>.Add` returns a `bool`; `AddNode` returns the node. `OrderedMultiSet<T>.Add` returns the node.

```csharp
var map = new OrderedMap<int, string>();
var (node, added) = map.Add(20, "b"); // added == true
map.Add(10, "a");
map.Add(30, "c");

var (lower, upper) = map.GetRange(15, 30); // An inclusive range.
for (var n = lower; n is not null; n = n == upper ? null : n.Next)
{
    Console.WriteLine($"{n.Key}: {n.Value}"); // 20: b, 30: c
}

map.RemoveNode(node); // The node is now unused.
map.Add(40, "d", node); // Reuses the node: no allocation.

var multi = new OrderedMultiMap<string, int>();
multi.Add("x", 1);
multi.Add("x", 2);
Console.WriteLine(string.Join(", ", multi.EnumerateValues("x"))); // 1, 2
```

### Hash maps and sets

| Type | Keys | Specific members |
| --- | --- | --- |
| `UnorderedMap<TKey, TValue>` | Null allowed; duplicates with `allowDuplicates: true`; optional `IEqualityComparer<TKey>` | `Add` returns `(NodeIndex, NewlyAdded)`. A node index is an `int` for `SetNodeValue`, `SetNodeKey`, and `RemoveNode`, without hashing the key. Also `FindFirstNode`, `FindNode`, `EnumerateNodes`, and `EnumerateValues`. |
| `UnorderedMapSlim<TKey, TValue>` | Unique, not null, default comparer | `TryAdd`, `AddOrUpdate`, and `GetValueRefOrAddDefault`, which returns a `ref` to the value. There is no `Add`. |
| `UnorderedSet<T>` | Null allowed; duplicates with `allowDuplicates: true`; optional `IEqualityComparer<T>` | `Add` returns `false` if the element exists. |

```csharp
var counts = new UnorderedMapSlim<string, int>();
foreach (var word in new[] { "a", "b", "a" })
{
    counts.GetValueRefOrAddDefault(word, out _)++; // One lookup per word.
}

Console.WriteLine(counts["a"]); // 2

var map = new UnorderedMap<string, int>(StringComparer.OrdinalIgnoreCase);
var (index, _) = map.Add("Key", 1);
map.SetNodeValue(index, 2); // Direct access, without hashing the key.
Console.WriteLine(map["KEY"]); // 2
```

### UTF-keyed maps and hashtables

| Type | Keys | Thread-safe | Specific members |
| --- | --- | --- | --- |
| `Utf8UnorderedMap<TValue>`, `Utf16UnorderedMap<TValue>` | UTF-8: `byte[]` or `ReadOnlySpan<byte>`; UTF-16: `string` or `ReadOnlySpan<char>` | No | Indexer, enumerator, `GetValueRefOrAddDefault`, `Remove` |
| `Utf8Hashtable<TValue>`, `Utf16Hashtable<TValue>` | Same as above | Yes | `GetOrAdd`, `TryRemove`, `ToArray`, `ToKeyValuePairs` |
| `Int32Hashtable<TValue>`, `UInt32Hashtable<TValue>`, `Int64Hashtable<TValue>`, `UInt64Hashtable<TValue>` | `int`, `uint`, `long`, `ulong` | Yes | `GetOrAdd`, `TryRemove`, `ToArray` |

All of them have `TryAdd`, `AddOrUpdate`, `TryGetValue`, `ContainsKey`, `Clear`, and `Count`. The hashtables have no indexer and no enumerator.

```csharp
var table = new Utf16Hashtable<int>();
table.AddOrUpdate("alice", 1);
Console.WriteLine(table.TryAdd("alice", 2)); // False: the value is kept.
var bob = table.GetOrAdd("bob", static key => key.Length); // 3

ReadOnlySpan<char> input = "id=alice";
Console.WriteLine(table.TryGetValue(input.Slice(3), out var id) ? id : -1); // 1 (no key is allocated)
```

- A span key is copied only when an entry is added. A `byte[]` or `string` key is stored by reference: **never modify a stored `byte[]` key**, including the arrays returned by enumeration and `ToKeyValuePairs`.
- Keys are compared by their exact contents, without normalization or case folding.
- In the hashtables, writes take a lock and lookups do not. A lookup sees each key as it was before or after a concurrent write.
- The `GetOrAdd` factory runs while the lock is held. Keep it short, and do not modify the same table in it.

### Linked list, sliding list, and queue

- `UnorderedLinkedList<T>` has `AddFirst`, `AddLast`, `AddBefore`, `AddAfter`, `Remove`, `MoveToFirst`, and `MoveToLast`. All of them take a node, and a removed node can be added again.
- `CircularQueue<T>` has `TryEnqueue` and `TryDequeue` for any number of producers and consumers. The capacity is rounded up to a power of two. It never blocks: `TryDequeue` returns `false` when the queue is empty, and `TryEnqueue` when it is full or, briefly, while another thread is finishing a dequeue.
- `SlidingList<T>` is a ring buffer for reference types. `Add` returns a **position**, a number that increases with each element and wraps to 0 after `int.MaxValue`. All members, including the indexer, take a position instead of a zero-based index.

```csharp
var window = new SlidingList<string>(3);
var a = window.Add("a"); // 0
var b = window.Add("b"); // 1
window.Add("c"); // 2
Console.WriteLine(window.Add("d")); // -1: the list is full.

window.TryRemoveAt(b); // Leaves a hole that still uses a slot.
Console.WriteLine(window.CanAdd); // False
window.TryRemoveAt(a); // Removing the head slides the window past the hole.
Console.WriteLine(window.StartPosition); // 2
Console.WriteLine(window.Add("d")); // 3
Console.WriteLine(window[3]); // d
```

- `SlidingList<T>.UsedSlotCount` includes holes. `Count` excludes them and is available only through an interface: `((ICollection<T>)list).Count`.
- `SlidingList<T>.Insert` overwrites a slot and shifts nothing. `GetFirstOrDefault()` can move the window, so it counts as a write. Index-based LINQ operators such as `ElementAt` are not suitable for this type.

### Pools

`ObjectPool<T>` reuses objects created by a factory. It does not reset them.

```csharp
var pool = new ObjectPool<StringBuilder>(static () => new StringBuilder());
var sb = pool.Rent();
sb.Append("text");
Console.WriteLine(sb.ToString()); // text
sb.Clear(); // Reset the state before returning the object.
pool.Return(sb);
```

`KeyedObjectCache<TKey, TObject>` holds up to one object per key and evicts the oldest object when it is full. `TakeOrDefault` removes the object from the cache, and a lease puts it back.

```csharp
using var cache = new KeyedObjectCache<string, StringBuilder>(100);
using (var lease = cache.CreateLease("key", cache.TakeOrDefault("key") ?? new StringBuilder()))
{
    lease.Object!.Append("text"); // This caller has exclusive use of the object.
} // Returns the object to the cache.

Console.WriteLine(cache.Count); // 1
```

`BytePool` rents byte arrays through reference-counted handles, so that several owners can share an array. `BytePool.Default` pools arrays of up to 16 MiB and keeps about 200 MiB at most; `CreateExponential` and `CreateFlat` create pools with other limits.

```csharp
var rented = BytePool.Default.Rent(100); // One owned reference.
Console.WriteLine(rented.Array.Length); // 128: the next power of two.
var view = rented.AsMemory(0, 100); // A RentedMemory view, not an owner.
view.Span.Clear(); // Rented arrays are not cleared.

var shared = view.IncrementAndShare(); // A second owned reference.
rented.Return();
shared.Return(); // The last return: every handle and view is now invalid.
```

- Creating, copying, or slicing a view does not add an owner; `IncrementAndShare` and `TryIncrement` do.
- `RentedMemory` is writable and `RentedReadOnlyMemory` is read-only. `CreateFrom(byte[])` wraps an array that does not belong to a pool, and `CreateFrom(ReadOnlyMemory<byte>)` creates a view that needs no return.

### Temporary buffers and builders

These types are `ref struct`s. Declare them with `using`, and do not copy them.

```csharp
var length = 4096;
using var owner = new SpanOwner<byte>(stackalloc byte[BaseHelper.StackallocThreshold], length); // Rents, because 4096 > 1024.
Console.WriteLine(owner.Span.Length); // 4096: exactly the requested length. The contents are undefined.

using var text = new PooledStringBuilder();
text.Append(255, "X4", null); // Any ISpanFormattable value, with an optional format.
text.AppendLine(); // Always "\n".
Console.WriteLine(text.ToString().Length); // 5

using var sequence = new SequenceBuilder<int>();
sequence.Add(1);
sequence.AddRange([2, 3]);
var result = sequence.ToReadOnlySequence(); // Finishes building. Valid until the builder is disposed.
Console.WriteLine(result.Length); // 3
```

- `PooledStringBuilder.Append(value)` uses the invariant culture. With `Append(value, format, provider)`, a null provider selects the current culture for numbers and dates.
- `PooledStringBuilder` can be used again after `Clear()`. `SequenceBuilder<T>` cannot be reused, and adding after `ToReadOnlySequence()` throws `InvalidOperationException`.

### Helpers

| Type | Purpose |
| --- | --- |
| `XxHash3Slim` | `Hash64` for bytes, equal to `System.IO.Hashing.XxHash3.HashToUInt64`, and for the UTF-16 bytes of characters. `Combine` mixes two hashes. Not for security. |
| `TagObject` | `FromTag(0..255)` returns a cached object, for storing a small number in an `object` field without boxing. |
| `CollectionHelper` | Power-of-two and prime capacities for implementing hash tables. |
| `Arc.BaseHelper` | `SplitLines`, `ConvertLfToCrLf`, `CountOccurrences`, `TryAppend`, `CountDecimalChars`, `TrimAtFirstNull`, `GetCompleteUtf8Length`, `CircularCompareTo`, `TryLoadResource`, and others. |
| `Arc.Struct128`, `Arc.Struct256` | Immutable 128-bit and 256-bit values for identifiers and hashes, readable as `UInt128`, `long`, or `int` fields. |
| `Arc.IStringConvertible<T>`, `Arc.IUtf8Convertible<T>` | Interfaces for parsing and formatting through spans that report the number of characters or bytes read. `BaseHelper.ConvertToString`, `ConvertToUtf8`, and `TryParseFromEnvironmentVariable` accept `IStringConvertible<T>`. |
| `Arc.VersionHelper` | Version of the entry assembly, or of another loaded assembly (`SetAssembly`). |
| `Arc.AppCloseHandler` | `Register` runs one handler at process exit or when a Windows console is closed, but not on Ctrl+C. Only the first registered handler is used. |
| `HotMethodResolver` | `Get<T>(comparer)` returns a specialized `LowerBound` and `UpperBoundExclusive` search for sorted spans of 8- to 128-bit integers, `float`, `double`, or `DateTime`; null for other types or comparers. The sorted collections use it automatically. |

- `BaseHelper.TryLoadResource(null, name)` searches Arc.Collections, not the calling assembly.
- `BaseHelper.CircularCompareTo` orders numbers that wrap around. Use it only for values within half of the integer range.

## Important notes

### Existing keys

No method throws because a key already exists.

| Type | Method for adding | Existing key | Indexer setter |
| --- | --- | --- | --- |
| `OrderedMap`, `UnorderedMap` | `Add` | Keeps the value; `NewlyAdded` is `false` | Replaces the value |
| `UnorderedMap` with `allowDuplicates: true` | `Add` | Adds an entry | Replaces the value of one entry |
| `OrderedMultiMap`, `OrderedKeyValueList` | `Add` | Adds an entry | **Adds an entry**; never replaces |
| `UnorderedMapSlim`, UTF-keyed maps | `TryAdd`, `AddOrUpdate` | `TryAdd` keeps the value; `AddOrUpdate` replaces it | Replaces the value |
| Hashtables | `TryAdd`, `AddOrUpdate`, `GetOrAdd` | `TryAdd` and `GetOrAdd` keep the value; `AddOrUpdate` replaces it | None |

An indexer getter throws `KeyNotFoundException` for a missing key; use `TryGetValue`.
For a key with duplicates, `TryGetValue`, `Remove(key)`, and the getter use the oldest entry in the sorted collections, and an unspecified one in `UnorderedMap`.

### Interfaces and nulls

- `OrderedKeyValueList` implements `IDictionary<TKey, TValue>`; `UnorderedList`, `OrderedList`, and `SlidingList` implement `IList<T>`; `UnorderedLinkedList` implements `ICollection<T>`. The other maps and sets implement only `IEnumerable<T>`.
- Null keys and elements are allowed, except in `OrderedKeyValueList`, `UnorderedMapSlim`, the UTF-keyed types, and `SlidingList`, which throw `ArgumentNullException`.
- With the default comparer, null sorts first, or last in a reversed tree. A custom `IComparer<T>` must handle null if you store it.

### Order and comparers

- Sorted collections treat keys as equal when the comparer returns 0; `Equals` is not used.
- In a reversed tree, "first", "next", "lower", and "upper" follow the descending order: the `lower` argument of `GetRange` is the larger key.
- Do not change a stored key in a way that changes its order or hash code.
- The order of the hash collections is unspecified.

### Nodes, indexes, and references

- A tree node is valid until it is removed. Pass only nodes of the same tree to node operations: **ownership is not checked**, and a node of another tree corrupts both. `UnorderedLinkedList` does check ownership.
- `RemoveNode` ignores a node that was already removed. A removed node can be passed to `Add` as `reuse`. A node that is still in use is not reused.
- An `UnorderedMap` node index is valid until its entry is removed, even if the map grows. A later entry can get the same index.
- A span from `AsSpan()` and a `ref` from `GetValueRefOrAddDefault` are invalid after any addition, removal, `Clear`, or change of capacity.

### Enumeration

- Modifying a collection makes its enumerators throw `InvalidOperationException` when they advance.
- `UnorderedMapSlim`, the UTF-keyed maps, and `TemporaryList` **do not detect** modification. Do not modify them while enumerating.
- To change a value while enumerating, use the methods that are not treated as a modification, such as `UnsafeChangeValue` of a node or `UnorderedMap`.
- `foreach` over the concrete type does not allocate, except for `Keys` and `Values` of `OrderedKeyValueList`. Enumerating through an interface allocates an enumerator.

### Ownership of pooled objects

- Return each rented object, handle, or lease exactly once, and do not use it afterward. `ObjectPool` and `Lease` do not detect a second return; `BytePool` handles throw `InvalidOperationException`.
- Rented memory is **not cleared**, and an array from `BytePool` can be longer than requested.
- A `BytePool` array can go to another renter after the last return. Do not use handles or views that you obtained before it.
- `ObjectPool` and `KeyedObjectCache` dispose `IDisposable` objects that they do not keep. After `ObjectPool.Dispose()`, `Rent` and `Return` throw `ObjectDisposedException`.

### Thread safety

| Type | Concurrent use |
| --- | --- |
| Hashtables, `CircularQueue`, `KeyedObjectCache` | All members |
| `ObjectPool` | `Rent` and `Return`; `Dispose` must not overlap them |
| `BytePool` | Renting, returning, and reference counting; not `SetPoolLimit` or access to the bytes |
| Static helpers | Yes, except `VersionHelper.SetAssembly`; call it at startup |
| All other collections | Reads only while no thread writes; otherwise use a lock |
| `ref struct` types | One thread only |

### Complexity

| Type | Lookup | Addition | Removal |
| --- | --- | --- | --- |
| `UnorderedList` | O(1) by index, O(n) by value | O(1) amortized | O(n) |
| `OrderedList`, `OrderedKeyValueList` | O(log n) | O(n); `OrderedList.AddRange` merges a batch of m in O(m log m + m log n) comparisons and O(n + m) moves | O(n) |
| Trees | O(log n) | O(log n) | O(log n) |
| Hash maps, sets, and hashtables | O(1) average | O(1) amortized | O(1) average |
| `UnorderedLinkedList` | O(n) by value | O(1) | O(1) by node |
| `SlidingList` | O(1) by position | O(1) | O(1) by position |

The numeric hashtables select a bucket by the low bits of the key, so keys such as multiples of a large power of two share buckets and are slower to find.

## Other information

### Build and test

Install the .NET 11 SDK, and run these commands from the repository root:

```sh
dotnet restore Arc.Collections.slnx
dotnet build Arc.Collections.slnx -c Release --no-restore
dotnet test --project xUnitTest/xUnitTest.csproj -c Release --no-build
```

- The tests use xUnit v3 on Microsoft.Testing.Platform. One test allocates about 2 GB and is skipped; add `--explicit on` to include it.
- Set the environment variable `DOTNET_EnableHWIntrinsic=0` to test the code paths without SIMD instructions.
- To collect coverage into `TestResults/coverage.cobertura.xml`, as in CI:

```sh
dotnet test --project xUnitTest/xUnitTest.csproj -c Release --no-build --coverage --coverage-settings xUnitTest/coverage.config --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --results-directory TestResults
```

### Performance

The `Benchmark` project contains BenchmarkDotNet workloads. List them with `--list flat`, and select them with `--filter`:

```sh
dotnet run --project Benchmark/Benchmark.csproj -c Release -- --filter "*OrderedPublicTest*"
```

These results compare `OrderedSet<T>` with `SortedSet<T>` for 100 elements. They are historical: the runtime and hardware were not recorded.

| Method | Mean | Allocated |
| --- | ---: | ---: |
| NewAndAdd_SortedSet | 4,160.11 ns | 4288 B |
| NewAndAdd_OrderedSet | 3,384.44 ns | 6024 B |
| NewAndAdd2_SortedSet | 8,709.41 ns | 7776 B |
| NewAndAdd2_OrderedSet | 8,042.45 ns | 8664 B |
| AddRemove_SortedSet | 422.21 ns | 160 B |
| AddRemove_OrderedSet | 172.03 ns | 224 B |
| AddRemoveNode_OrderedSet | 128.04 ns | 224 B |
| AddRemoveReuse_OrderedSet | 118.24 ns | - |
| AddRemoveReplace_OrderedSet | 11.76 ns | - |
| Enumerate_SortedSet | 1,664.30 ns | 168 B |
| Enumerate_OrderedSet | 1,218.03 ns | 48 B |

### Background

I know it's reinventing the wheel, but these classes are necessary for implementing [CrossLink](https://github.com/archi-Doc/CrossLink). And reinventing the wheel is kind of fun for me :)

### Links and license

- NuGet: [Arc.Collections](https://www.nuget.org/packages/Arc.Collections)
- License: [MIT License](https://github.com/archi-Doc/Arc.Collections/blob/main/LICENSE)
