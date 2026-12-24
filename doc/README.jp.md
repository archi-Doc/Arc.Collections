# Arc.Collections

![Nuget](https://img.shields.io/nuget/v/Arc.Collections) ![Build and Test](https://github.com/archi-Doc/Arc.Collections/workflows/Build%20and%20Test/badge.svg)

[English](../README.md)

- [Overview](#overview)：概要
- [Quick start](#quick-start)：簡単な使い方
- [Choosing a type](#choosing-a-type)：型の選び方
- [Features](#features)：[Lists](#lists) · [Sorted maps and sets](#sorted-maps-and-sets) · [Hash maps and sets](#hash-maps-and-sets) · [UTF-keyed maps and hashtables](#utf-keyed-maps-and-hashtables) · [Linked list, sliding list, and queue](#linked-list-sliding-list-and-queue) · [Pools](#pools) · [Temporary buffers and builders](#temporary-buffers-and-builders) · [Helpers](#helpers)
- [Important notes](#important-notes)：注意事項
- [Other information](#other-information)：その他の情報

## Overview

Arc.Collections は **.NET 11** 向けの C# ライブラリーです。基本クラスライブラリー（BCL）にないコレクションと、メモリ確保を避けるための道具を提供します。

- **ソート済みコレクション**：ノードの再利用、範囲検索、重複キーに対応したツリーと、インデックスでアクセスできるソート済み配列。
- **ハッシュマップ**：安定したノードインデックス、重複キー、値への `ref` アクセス。
- **UTF キーのマップとスレッドセーフなハッシュテーブル**：`ReadOnlySpan<byte>` や `ReadOnlySpan<char>` による、キーを確保しない検索と、ロックフリーの読み取り。
- **特定用途のコレクション**：ノードを再利用できる連結リスト、スライディングウィンドウ、容量固定の並行キュー。
- **プール、バッファ、ヘルパー**：オブジェクトと byte 配列のプール、一時バッファ、文字列とシーケンスのビルダー、ハッシュ、テキスト処理。

| 名前空間 | 内容 |
| --- | --- |
| `Arc.Collections` | コレクション、ハッシュテーブル、プール、バッファ、`XxHash3Slim` |
| `Arc` | 汎用ヘルパー：`BaseHelper`、`Struct128`、`IStringConvertible<T>` など |
| `Arc.Collections.HotMethod` | ソート済みコレクションが使う特殊化された二分探索 |

名前は `System.Collections.Generic` に似ていますが、**そのまま置き換えられるものではありません**。インターフェース、重複の扱い、変更に関するルールが異なります。
使う前に [Important notes](#important-notes) を読んでください。すべての公開型に、ルールを記した XML ドキュメントコメントがあります。主要な型には使用例もあります。

## Quick start

```sh
dotnet add package Arc.Collections
```

```csharp
using System;
using Arc.Collections;

// ソート済みマップ。ノードは隣のノードにつながっています。
var map = new OrderedMap<int, string>();
map.Add(3, "three");
map.Add(1, "one");
map.Add(2, "two");
Console.WriteLine(string.Join(", ", map.Keys)); // 1, 2, 3
Console.WriteLine(map.FindNode(2)!.Next!.Value); // three

// UTF-8 キーのスレッドセーフなハッシュテーブル。
var table = new Utf8Hashtable<int>();
table.TryAdd("alice"u8, 1);
Console.WriteLine(table.TryGetValue("alice"u8, out var id) ? id : -1); // 1

// プールされたメモリを使う文字列ビルダー。
using var builder = new PooledStringBuilder();
builder.Append("Total: ");
builder.Append(1234.5);
Console.WriteLine(builder.ToString()); // Total: 1234.5
```

以降のサンプルは `using System; using System.Collections.Generic; using System.Text; using Arc; using Arc.Collections;` を前提とします。

## Choosing a type

| 必要なもの | 使う型 | 似ている BCL の型 |
| --- | --- | --- |
| 内部の領域に span でアクセスできる可変長配列 | `UnorderedList<T>` | `List<T>` |
| ソート済みの要素、重複あり、インデックスでアクセス | `OrderedList<T>` | |
| ソート済みのキーと値、キーの重複あり、インデックスでアクセス | `OrderedKeyValueList<TKey, TValue>` | `SortedList<TKey, TValue>` |
| ソート済みのマップまたはセット、重複なし | `OrderedMap<TKey, TValue>`、`OrderedSet<T>` | `SortedDictionary<TKey, TValue>`、`SortedSet<T>` |
| ソート済みのマップまたはセット、重複あり | `OrderedMultiMap<TKey, TValue>`、`OrderedMultiSet<T>` | |
| キーが null でも重複でもないハッシュマップ、または値への `ref` アクセス | `UnorderedMapSlim<TKey, TValue>` | `Dictionary<TKey, TValue>` |
| null キー、重複キー、カスタム比較子、ノードインデックスのいずれかが必要なハッシュマップ | `UnorderedMap<TKey, TValue>` | `Dictionary<TKey, TValue>` |
| ハッシュセット（重複も選択可） | `UnorderedSet<T>` | `HashSet<T>` |
| テキストをキーとし、span で検索するハッシュマップ | `Utf8UnorderedMap<TValue>`、`Utf16UnorderedMap<TValue>` | `Dictionary<string, TValue>` |
| テキストをキーとする**スレッドセーフ**なテーブル | `Utf8Hashtable<TValue>`、`Utf16Hashtable<TValue>` | `ConcurrentDictionary<string, TValue>` |
| 整数をキーとする**スレッドセーフ**なテーブル | `Int32Hashtable<TValue>`、`UInt32Hashtable<TValue>`、`Int64Hashtable<TValue>`、`UInt64Hashtable<TValue>` | `ConcurrentDictionary<int, TValue>` |
| 容量固定で**スレッドセーフ**な先入れ先出しキュー | `CircularQueue<T>` | `ConcurrentQueue<T>` |
| 削除したノードを再び追加できる連結リスト | `UnorderedLinkedList<T>` | `LinkedList<T>` |
| 増えていく位置で要素を指定する、固定サイズのウィンドウ | `SlidingList<T>` | |
| 1 つのメソッド内で使う短いリスト（4 要素まではヒープを使わない） | `TemporaryList<T>` | |
| 区別のないオブジェクトの再利用 | `ObjectPool<T>` | |
| キーに属するオブジェクトの再利用 | `KeyedObjectCache<TKey, TObject>` | |
| 複数の所有者を持つ、またはスレッドをまたぐ byte バッファ | `BytePool` | `ArrayPool<byte>` |
| 1 つのメソッド内で使う一時バッファ | `SpanOwner<T>` | `stackalloc` と `ArrayPool<T>` |
| 文字列の組み立て | `PooledStringBuilder` | `StringBuilder` |
| `ReadOnlySequence<T>` の組み立て | `SequenceBuilder<T>` | |
| 高速な非暗号ハッシュ | `XxHash3Slim` | `System.IO.Hashing.XxHash3` |

## Features

### Lists

`UnorderedList<T>` は可変長配列です。`OrderedList<T>` は要素をソートされた状態に保ち、`OrderedKeyValueList<TKey, TValue>` はキーでソートしたペアを 2 つの並列配列に保持します。
ソート済みリストは重複を許可し、重複を挿入順に保ちます。

| メンバー | 説明 |
| --- | --- |
| `AddRange` | シーケンス、配列、span を追加します。`OrderedList<T>` は追加分をソートしてからマージします。`OrderedKeyValueList` にはありません。 |
| `AsSpan()`、`AsReadOnlySpan()` | 要素のリストの内部領域を公開します。 |
| `EnsureCapacity(n)`、`TrimExcess()` | 領域を予約、解放します。`Clear()` は容量を維持します。 |
| `BinarySearch(x)` | 最初に一致した要素のインデックス。なければ負の数で、その補数（`~`）が挿入位置です。ソート済みリストのみ。 |
| `GetLowerBound(x)`、`GetUpperBound(x)` | `x` 以上の最初の要素、または `x` 以下の最後の要素のインデックス。なければ -1。ソート済みリストのみ。 |
| `RangeOf(x)`、`RangeOfKey(key)` | 一致するすべての要素の半開区間 `(Start, End)`。 |
| `Keys[i]`、`Values[i]`、`RemoveAt(i)`、`RemoveRange(i, n)`、`RemoveAll(key)` | `OrderedKeyValueList` へのインデックスによるアクセスと、範囲またはキーの全エントリの削除。 |

```csharp
var list = new OrderedList<int>([3, 1, 2]);
list.Add(2);
Console.WriteLine(string.Join(", ", list)); // 1, 2, 2, 3
var (start, end) = list.RangeOf(2);
Console.WriteLine($"{start}..{end}"); // 1..3

var pairs = new OrderedKeyValueList<int, string>();
pairs.Add(2, "b");
pairs.Add(1, "a");
pairs[2] = "c"; // キー 2 の 2 つ目のエントリを追加します。
Console.WriteLine(pairs.Count); // 3
Console.WriteLine(pairs.Values[0]); // a
```

- `OrderedList<T>` の `Insert` とインデクサーの setter は `InvalidOperationException` をスローします。`OrderedList<T>` は `UnorderedList<T>` を継承しています。基底クラス型の参照や `AsSpan()` を介して書き込むとソート順が壊れるため、書き込まないでください。
- `TemporaryList<T>` は `Add`、`Count`、`ToArray()`、`foreach` に対応した `ref struct` です。5 つ目以降の要素はヒープに置かれます。破棄は不要です。コピーしないでください。

### Sorted maps and sets

`OrderedMap<TKey, TValue>` と `OrderedSet<T>` は、キーが重複しない赤黒木です。`OrderedMultiMap<TKey, TValue>` と `OrderedMultiSet<T>` は重複を許可し、重複を挿入順に保ちます。
順序を変えるには `IComparer<T>` を、降順にするには `reverse: true` を渡します。

| メンバー | 説明 |
| --- | --- |
| `Add(key, value)` | `(Node, NewlyAdded)` を返します。重複しないコレクションは既存のエントリを維持し、重複可のコレクションは必ず追加します。 |
| `First`、`Last`（セットでは `FirstNode`、`LastNode`） | 両端のノード、または null。 |
| `Node.Previous`、`Node.Next` | ソート順で隣のノード。 |
| `FindNode(key)`、`FindFirstNode(key)` | キーのノード、または null。重複可のコレクションでは `FindFirstNode` を使います。 |
| `GetLowerBound(key)`、`GetUpperBound(key)` | キー以降の最初のノード、またはキー以前の最後のノード。なければ null。 |
| `GetRange(lower, upper)` | 両端を含む範囲の、最初と最後のノード。 |
| `RemoveNode(node)` | 検索せずにノードを削除します。 |
| `Add(key, value, reuse)` | 新たに確保せず、削除済みのノードを使ってエントリを追加します。 |
| `SetNodeKey(node, key)`、`SetNodeValue(node, value)` | キー（ノードが移動します）または値（マップのみ）を変更します。 |
| `EnumerateNodes(key)`、`EnumerateValues(key)`、`Remove(key, value)`、`GetCount(x)`、`RemoveAll(x)` | 重複を扱います。最初の 3 つは `OrderedMultiMap` に、`EnumerateNodes`、`GetCount`、`RemoveAll` は `OrderedMultiSet` にあります。 |

`OrderedSet<T>.Add` は `bool` を返し、`AddNode` はノードを返します。`OrderedMultiSet<T>.Add` はノードを返します。

```csharp
var map = new OrderedMap<int, string>();
var (node, added) = map.Add(20, "b"); // added == true
map.Add(10, "a");
map.Add(30, "c");

var (lower, upper) = map.GetRange(15, 30); // 両端を含む範囲。
for (var n = lower; n is not null; n = n == upper ? null : n.Next)
{
    Console.WriteLine($"{n.Key}: {n.Value}"); // 20: b, 30: c
}

map.RemoveNode(node); // ノードは未使用になります。
map.Add(40, "d", node); // ノードを再利用します（確保なし）。

var multi = new OrderedMultiMap<string, int>();
multi.Add("x", 1);
multi.Add("x", 2);
Console.WriteLine(string.Join(", ", multi.EnumerateValues("x"))); // 1, 2
```

### Hash maps and sets

| 型 | キー | 固有のメンバー |
| --- | --- | --- |
| `UnorderedMap<TKey, TValue>` | null 可。`allowDuplicates: true` で重複可。`IEqualityComparer<TKey>` を指定可 | `Add` は `(NodeIndex, NewlyAdded)` を返します。ノードインデックスは `int` で、`SetNodeValue`、`SetNodeKey`、`RemoveNode` に渡すと、キーのハッシュ計算なしで操作できます。ほかに `FindFirstNode`、`FindNode`、`EnumerateNodes`、`EnumerateValues` があります。 |
| `UnorderedMapSlim<TKey, TValue>` | 重複不可、null 不可、既定の比較子 | `TryAdd`、`AddOrUpdate`、値への `ref` を返す `GetValueRefOrAddDefault`。`Add` はありません。 |
| `UnorderedSet<T>` | null 可。`allowDuplicates: true` で重複可。`IEqualityComparer<T>` を指定可 | `Add` は要素が既にあれば `false` を返します。 |

```csharp
var counts = new UnorderedMapSlim<string, int>();
foreach (var word in new[] { "a", "b", "a" })
{
    counts.GetValueRefOrAddDefault(word, out _)++; // 1 単語につき 1 回の検索。
}

Console.WriteLine(counts["a"]); // 2

var map = new UnorderedMap<string, int>(StringComparer.OrdinalIgnoreCase);
var (index, _) = map.Add("Key", 1);
map.SetNodeValue(index, 2); // キーのハッシュを計算せずに直接アクセスします。
Console.WriteLine(map["KEY"]); // 2
```

### UTF-keyed maps and hashtables

| 型 | キー | スレッドセーフ | 固有のメンバー |
| --- | --- | --- | --- |
| `Utf8UnorderedMap<TValue>`、`Utf16UnorderedMap<TValue>` | UTF-8：`byte[]` または `ReadOnlySpan<byte>`。UTF-16：`string` または `ReadOnlySpan<char>` | いいえ | インデクサー、列挙子、`GetValueRefOrAddDefault`、`Remove` |
| `Utf8Hashtable<TValue>`、`Utf16Hashtable<TValue>` | 同上 | はい | `GetOrAdd`、`TryRemove`、`ToArray`、`ToKeyValuePairs` |
| `Int32Hashtable<TValue>`、`UInt32Hashtable<TValue>`、`Int64Hashtable<TValue>`、`UInt64Hashtable<TValue>` | `int`、`uint`、`long`、`ulong` | はい | `GetOrAdd`、`TryRemove`、`ToArray` |

すべての型に `TryAdd`、`AddOrUpdate`、`TryGetValue`、`ContainsKey`、`Clear`、`Count` があります。ハッシュテーブルにはインデクサーも列挙子もありません。

```csharp
var table = new Utf16Hashtable<int>();
table.AddOrUpdate("alice", 1);
Console.WriteLine(table.TryAdd("alice", 2)); // False：値は変わりません。
var bob = table.GetOrAdd("bob", static key => key.Length); // 3

ReadOnlySpan<char> input = "id=alice";
Console.WriteLine(table.TryGetValue(input.Slice(3), out var id) ? id : -1); // 1（キーを確保しません）
```

- span のキーは、エントリを追加するときだけコピーされます。`byte[]` や `string` のキーは参照のまま格納されます。**格納済みの `byte[]` キーは決して変更しないでください**。列挙や `ToKeyValuePairs` が返す配列も同様です。
- キーは内容の完全一致で比較します。正規化や、大文字と小文字の同一視は行いません。
- ハッシュテーブルでは、書き込みはロックを取得し、検索は取得しません。検索は各キーについて、並行する書き込みの前か後の状態を参照します。
- `GetOrAdd` のファクトリーはロックを保持したまま実行されます。短時間で終わらせ、その中で同じテーブルを変更しないでください。

### Linked list, sliding list, and queue

- `UnorderedLinkedList<T>` には `AddFirst`、`AddLast`、`AddBefore`、`AddAfter`、`Remove`、`MoveToFirst`、`MoveToLast` があります。いずれもノードを渡すことができ、削除したノードは再び追加できます。
- `CircularQueue<T>` には、任意の数の生産者と消費者が使える `TryEnqueue` と `TryDequeue` があります。容量は 2 の累乗に切り上げられます。ブロックすることはありません。`TryDequeue` はキューが空のとき、`TryEnqueue` は満杯のとき、または別のスレッドがデキューを終えるまでの短い間、`false` を返します。
- `SlidingList<T>` は参照型用のリングバッファです。`Add` は**位置**を返します。位置は要素ごとに増え、`int.MaxValue` の次に 0 に戻る番号です。インデクサーを含むすべてのメンバーは、0 から始まるインデックスではなく位置を受け取ります。

```csharp
var window = new SlidingList<string>(3);
var a = window.Add("a"); // 0
var b = window.Add("b"); // 1
window.Add("c"); // 2
Console.WriteLine(window.Add("d")); // -1：リストは満杯です。

window.TryRemoveAt(b); // スロットを占有したままの穴が残ります。
Console.WriteLine(window.CanAdd); // False
window.TryRemoveAt(a); // 先頭を削除すると、ウィンドウが穴の先までスライドします。
Console.WriteLine(window.StartPosition); // 2
Console.WriteLine(window.Add("d")); // 3
Console.WriteLine(window[3]); // d
```

- `SlidingList<T>.UsedSlotCount` は穴を含みます。`Count` は穴を含まず、インターフェースからのみ使えます：`((ICollection<T>)list).Count`。
- `SlidingList<T>.Insert` はスロットを上書きし、要素をずらしません。`GetFirstOrDefault()` はウィンドウを動かすことがあるため、書き込みとして扱ってください。`ElementAt` などのインデックスに基づく LINQ 演算子は、この型には適しません。

### Pools

`ObjectPool<T>` は、ファクトリーで生成したオブジェクトを再利用します。オブジェクトの状態はリセットしません。

```csharp
var pool = new ObjectPool<StringBuilder>(static () => new StringBuilder());
var sb = pool.Rent();
sb.Append("text");
Console.WriteLine(sb.ToString()); // text
sb.Clear(); // 返却する前に状態をリセットします。
pool.Return(sb);
```

`KeyedObjectCache<TKey, TObject>` はキーごとに最大 1 つのオブジェクトを保持し、満杯になると最も古いオブジェクトを追い出します。`TakeOrDefault` はオブジェクトをキャッシュから取り出し、リースはそれを戻します。

```csharp
using var cache = new KeyedObjectCache<string, StringBuilder>(100);
using (var lease = cache.CreateLease("key", cache.TakeOrDefault("key") ?? new StringBuilder()))
{
    lease.Object!.Append("text"); // この呼び出し元だけがオブジェクトを使えます。
} // オブジェクトをキャッシュに戻します。

Console.WriteLine(cache.Count); // 1
```

`BytePool` は、参照カウント付きのハンドルを介して byte 配列を貸し出します。そのため、複数の所有者が 1 つの配列を共有できます。`BytePool.Default` は 16 MiB までの配列をプールし、最大で約 200 MiB を保持します。`CreateExponential` と `CreateFlat` は、別の上限を持つプールを作成します。

```csharp
var rented = BytePool.Default.Rent(100); // 所有参照は 1 つ。
Console.WriteLine(rented.Array.Length); // 128：次の 2 の累乗。
var view = rented.AsMemory(0, 100); // RentedMemory のビュー。所有者ではありません。
view.Span.Clear(); // 借りた配列はクリアされていません。

var shared = view.IncrementAndShare(); // 2 つ目の所有参照。
rented.Return();
shared.Return(); // 最後の返却：これ以降、すべてのハンドルとビューは無効です。
```

- ビューの作成、コピー、スライスでは所有者は増えません。`IncrementAndShare` と `TryIncrement` は所有者を増やします。
- `RentedMemory` は書き込み可能で、`RentedReadOnlyMemory` は読み取り専用です。`CreateFrom(byte[])` はプールに属さない配列を包み、`CreateFrom(ReadOnlyMemory<byte>)` は返却の不要なビューを作成します。

### Temporary buffers and builders

これらの型は `ref struct` です。`using` で宣言し、コピーしないでください。

```csharp
var length = 4096;
using var owner = new SpanOwner<byte>(stackalloc byte[BaseHelper.StackallocThreshold], length); // 4096 > 1024 なので借ります。
Console.WriteLine(owner.Span.Length); // 4096：要求した長さちょうど。内容は不定です。

using var text = new PooledStringBuilder();
text.Append(255, "X4", null); // 任意の ISpanFormattable の値。書式も指定できます。
text.AppendLine(); // 常に "\n"。
Console.WriteLine(text.ToString().Length); // 5

using var sequence = new SequenceBuilder<int>();
sequence.Add(1);
sequence.AddRange([2, 3]);
var result = sequence.ToReadOnlySequence(); // 組み立てを終えます。ビルダーを破棄するまで有効です。
Console.WriteLine(result.Length); // 3
```

- `PooledStringBuilder.Append(value)` はインバリアントカルチャを使います。`Append(value, format, provider)` の provider に null を渡すと、数値と日付には現在のカルチャが使われます。
- `PooledStringBuilder` は `Clear()` の後に再び使えます。`SequenceBuilder<T>` は再利用できません。`ToReadOnlySequence()` の後に追加すると `InvalidOperationException` をスローします。

### Helpers

| 型 | 用途 |
| --- | --- |
| `XxHash3Slim` | byte 用の `Hash64`（`System.IO.Hashing.XxHash3.HashToUInt64` と同じ値）と、文字の UTF-16 バイト列用の `Hash64`。`Combine` は 2 つのハッシュを混ぜます。セキュリティ用途には使えません。 |
| `TagObject` | `FromTag(0..255)` はキャッシュされたオブジェクトを返します。小さな数値をボックス化せずに `object` フィールドへ格納できます。 |
| `CollectionHelper` | ハッシュテーブルを実装するための、2 の累乗と素数の容量計算。 |
| `Arc.BaseHelper` | `SplitLines`、`ConvertLfToCrLf`、`CountOccurrences`、`TryAppend`、`CountDecimalChars`、`TrimAtFirstNull`、`GetCompleteUtf8Length`、`CircularCompareTo`、`TryLoadResource` など。 |
| `Arc.Struct128`、`Arc.Struct256` | 識別子やハッシュ用の、128 ビットと 256 ビットの不変の値。`UInt128`、`long`、`int` のフィールドとして読み取れます。 |
| `Arc.IStringConvertible<T>`、`Arc.IUtf8Convertible<T>` | span を介した解析と書式設定のインターフェース。読み取った文字数またはバイト数を返します。`BaseHelper.ConvertToString`、`ConvertToUtf8`、`TryParseFromEnvironmentVariable` は `IStringConvertible<T>` を受け取ります。 |
| `Arc.VersionHelper` | エントリアセンブリ、または読み込み済みの別のアセンブリ（`SetAssembly`）のバージョン。 |
| `Arc.AppCloseHandler` | `Register` は、プロセスの終了時または Windows コンソールが閉じられたときに、ハンドラーを 1 つ実行します。Ctrl+C では実行しません。最初に登録したハンドラーだけが使われます。 |
| `HotMethodResolver` | `Get<T>(comparer)` は、8 ～ 128 ビットの整数、`float`、`double`、`DateTime` のソート済み span 用に特殊化された `LowerBound` と `UpperBoundExclusive` を返します。その他の型や比較子では null を返します。ソート済みコレクションはこれを自動的に使います。 |

- `BaseHelper.TryLoadResource(null, name)` は、呼び出し元のアセンブリではなく Arc.Collections を検索します。
- `BaseHelper.CircularCompareTo` は、最大値の次に 0 へ戻る番号を順序付けます。整数の範囲の半分に収まる値同士にだけ使ってください。

## Important notes

### Existing keys

キーが既に存在するという理由で例外をスローするメソッドはありません。

| 型 | 追加するメソッド | 既存のキーの場合 | インデクサーの setter |
| --- | --- | --- | --- |
| `OrderedMap`、`UnorderedMap` | `Add` | 値を維持します（`NewlyAdded` は `false`） | 値を置き換えます |
| `allowDuplicates: true` の `UnorderedMap` | `Add` | エントリを追加します | 1 つのエントリの値を置き換えます |
| `OrderedMultiMap`、`OrderedKeyValueList` | `Add` | エントリを追加します | **エントリを追加します**。置き換えません |
| `UnorderedMapSlim`、UTF キーのマップ | `TryAdd`、`AddOrUpdate` | `TryAdd` は値を維持し、`AddOrUpdate` は置き換えます | 値を置き換えます |
| ハッシュテーブル | `TryAdd`、`AddOrUpdate`、`GetOrAdd` | `TryAdd` と `GetOrAdd` は値を維持し、`AddOrUpdate` は置き換えます | なし |

インデクサーの getter は、キーがないと `KeyNotFoundException` をスローします。`TryGetValue` を使ってください。
キーに重複がある場合、`TryGetValue`、`Remove(key)`、getter は、ソート済みコレクションでは最も古いエントリを使います。`UnorderedMap` ではどのエントリを使うか未規定です。

### Interfaces and nulls

- `OrderedKeyValueList` は `IDictionary<TKey, TValue>` を、`UnorderedList`、`OrderedList`、`SlidingList` は `IList<T>` を、`UnorderedLinkedList` は `ICollection<T>` を実装します。その他のマップとセットは `IEnumerable<T>` だけを実装します。
- null のキーと要素を使えます。ただし、`OrderedKeyValueList`、`UnorderedMapSlim`、UTF キーの型、`SlidingList` は `ArgumentNullException` をスローします。
- 既定の比較子では、null は先頭に、逆順のツリーでは末尾に並びます。null を格納する場合、カスタムの `IComparer<T>` は null を扱える必要があります。

### Order and comparers

- ソート済みコレクションは、比較子が 0 を返すキーを等しいとみなします。`Equals` は使いません。
- 逆順のツリーでは、「最初」「次」「lower」「upper」は降順に従います。`GetRange` の `lower` 引数は大きい方のキーです。
- 格納済みのキーを、順序やハッシュコードが変わるような形で変更しないでください。
- ハッシュ系コレクションの順序は未規定です。

### Nodes, indexes, and references

- ツリーのノードは、削除されるまで有効です。ノードを受け取る操作には、同じツリーのノードだけを渡してください。**所属はチェックされず**、別のツリーのノードを渡すと両方のツリーが壊れます。`UnorderedLinkedList` は所属をチェックします。
- `RemoveNode` は削除済みのノードを無視します。削除済みのノードは `reuse` として `Add` に渡せます。使用中のノードは再利用されません。
- `UnorderedMap` のノードインデックスは、マップが拡張されても、そのエントリが削除されるまで有効です。後から追加したエントリが同じインデックスになることがあります。
- `AsSpan()` の span と `GetValueRefOrAddDefault` の `ref` は、追加、削除、`Clear`、容量の変更の後は無効です。

### Enumeration

- コレクションを変更すると、その列挙子は次に進むときに `InvalidOperationException` をスローします。
- `UnorderedMapSlim`、UTF キーのマップ、`TemporaryList` は変更を**検出しません**。列挙中に変更しないでください。
- 列挙中に値を変更するには、ノードや `UnorderedMap` の `UnsafeChangeValue` のように、変更とみなされないメソッドを使ってください。
- 具象型に対する `foreach` はメモリを確保しません（`OrderedKeyValueList` の `Keys` と `Values` を除く）。インターフェースを介して列挙すると、列挙子が確保されます。

### Ownership of pooled objects

- 借りたオブジェクト、ハンドル、リースは、それぞれちょうど 1 回返却し、その後は使わないでください。`ObjectPool` と `Lease` は 2 回目の返却を検出しません。`BytePool` のハンドルは `InvalidOperationException` をスローします。
- 借りたメモリは**クリアされていません**。また、`BytePool` の配列は要求より長いことがあります。
- `BytePool` の配列は、最後の返却の後に別の借り手へ渡ることがあります。それまでに取得したハンドルやビューは使わないでください。
- `ObjectPool` と `KeyedObjectCache` は、保持しない `IDisposable` オブジェクトを破棄します。`ObjectPool.Dispose()` の後、`Rent` と `Return` は `ObjectDisposedException` をスローします。

### Thread safety

| 型 | 並行して使えるもの |
| --- | --- |
| ハッシュテーブル、`CircularQueue`、`KeyedObjectCache` | すべてのメンバー |
| `ObjectPool` | `Rent` と `Return`。`Dispose` と同時に使ってはいけません |
| `BytePool` | 貸し出し、返却、参照カウント。`SetPoolLimit` と byte へのアクセスは対象外です |
| 静的ヘルパー | すべて（`VersionHelper.SetAssembly` を除く。起動時に呼び出してください） |
| その他のコレクション | 書き込むスレッドがない間の読み取りのみ。それ以外はロックが必要です |
| `ref struct` の型 | 1 つのスレッドのみ |

### Complexity

| 型 | 検索 | 追加 | 削除 |
| --- | --- | --- | --- |
| `UnorderedList` | インデックスなら O(1)、値なら O(n) | 償却 O(1) | O(n) |
| `OrderedList`、`OrderedKeyValueList` | O(log n) | O(n)。`OrderedList.AddRange` は m 個の要素を、O(m log m + m log n) 回の比較と O(n + m) 回の移動でマージします | O(n) |
| ツリー | O(log n) | O(log n) | O(log n) |
| ハッシュマップ、ハッシュセット、ハッシュテーブル | 平均 O(1) | 償却 O(1) | 平均 O(1) |
| `UnorderedLinkedList` | 値なら O(n) | O(1) | ノードなら O(1) |
| `SlidingList` | 位置なら O(1) | O(1) | 位置なら O(1) |

数値キーのハッシュテーブルは、キーの下位ビットでバケットを選びます。そのため、大きな 2 の累乗の倍数のようなキーは同じバケットに集まり、検索が遅くなります。

## Other information

### Build and test

.NET 11 SDK をインストールし、リポジトリのルートで次のコマンドを実行します。

```sh
dotnet restore Arc.Collections.slnx
dotnet build Arc.Collections.slnx -c Release --no-restore
dotnet test --project xUnitTest/xUnitTest.csproj -c Release --no-build
```

- テストは Microsoft.Testing.Platform 上の xUnit v3 を使います。約 2 GB を確保するテストが 1 つあり、既定ではスキップされます。含めるには `--explicit on` を付けます。
- SIMD 命令を使わないコードをテストするには、環境変数 `DOTNET_EnableHWIntrinsic=0` を設定します。
- CI と同じようにカバレッジを `TestResults/coverage.cobertura.xml` に収集するには、次を実行します。

```sh
dotnet test --project xUnitTest/xUnitTest.csproj -c Release --no-build --coverage --coverage-settings xUnitTest/coverage.config --coverage-output-format cobertura --coverage-output coverage.cobertura.xml --results-directory TestResults
```

### Performance

`Benchmark` プロジェクトには BenchmarkDotNet のワークロードがあります。`--list flat` で一覧を表示し、`--filter` で選択します。

```sh
dotnet run --project Benchmark/Benchmark.csproj -c Release -- --filter "*OrderedPublicTest*"
```

次の結果は、100 要素の `OrderedSet<T>` と `SortedSet<T>` を比較したものです。過去の計測結果であり、ランタイムとハードウェアは記録されていません。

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

フツーにジェネリックコレクションがあるのに・・・

車輪の再発明と言うほかありませんが、[CrossLink](https://github.com/archi-Doc/CrossLink) に必要だったため作ってしまいました。実装作業は結構楽しかった。

### Links and license

- 本家：GitHub [archi-Doc/Arc.Collections](https://github.com/archi-Doc/Arc.Collections)
- NuGet：[Arc.Collections](https://www.nuget.org/packages/Arc.Collections)
- ライセンス：[MIT License](../LICENSE)
