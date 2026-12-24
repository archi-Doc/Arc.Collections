// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Arc.Collections.HotMethod;

#pragma warning disable SA1124 // Do not use regions
#pragma warning disable SA1202 // Elements should be ordered by access
#pragma warning disable SA1204 // Static elements should appear before instance elements
#pragma warning disable SA1405 // Debug.Assert should provide message text
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented

namespace Arc.Collections;

/// <summary>
/// A sorted map that allows duplicate keys, implemented as a red-black tree with a linked list per duplicate key. Its nodes can be held, navigated,
/// and reused.
/// </summary>
/// <typeparam name="TKey">The type of keys in the map.</typeparam>
/// <typeparam name="TValue">The type of values in the map.</typeparam>
/// <remarks>
/// <b>Use when:</b> You need several entries per key in sort order, with O(log n) insertion and removal. Use <see cref="OrderedMap{TKey, TValue}"/>
/// for unique keys, <see cref="OrderedMultiSet{T}"/> when there is no value, and <see cref="OrderedKeyValueList{TKey, TValue}"/> for access by
/// index.<br/>
/// <b>Duplicate keys:</b> <see cref="Add(TKey, TValue)"/> and the indexer setter always add an entry, after the existing entries with that key;
/// neither replaces a value. Members that act on one entry (<see cref="TryGetValue(TKey, out TValue)"/>, <see cref="FindFirstNode(TKey)"/>,
/// <see cref="Remove(TKey)"/>, the indexer getter) use the oldest entry with the key. Use <see cref="EnumerateValues(TKey)"/> or
/// <see cref="EnumerateNodes(TKey)"/> to visit all of them.<br/>
/// <b>Order:</b> "Map order" is the key order (ascending by <see cref="Comparer"/>, or descending when created with <c>reverse: true</c>), with
/// entries of equal keys in insertion order, even in a reversed map. Keys are equal when the comparer returns 0; <c>Equals</c> is not used.<br/>
/// <b>Null keys:</b> Supported. The default comparer orders null first (last when the map is reversed); a custom comparer receives null keys and
/// decides their order.<br/>
/// <b>Interface and base-class keys:</b> With the default comparer, a non-null key whose runtime type implements <see cref="IComparable{T}"/> of
/// <typeparamref name="TKey"/> is compared through that interface.<br/>
/// <b>Nodes:</b> A <see cref="Node"/> stays valid until it is removed; it then becomes unused and can be passed to
/// <see cref="Add(TKey, TValue, Node)"/> to avoid an allocation. Pass only nodes of this map to node operations: ownership is not checked, and an
/// active node of another map corrupts both maps.<br/>
/// <b>Enumeration:</b> In map order, without allocation when <c>foreach</c> is used on the concrete type. Advancing an enumerator after the map is
/// modified throws <see cref="InvalidOperationException"/>; <see cref="SetNodeValue(Node, TValue)"/> and <see cref="Node.UnsafeChangeValue(TValue)"/>
/// do not count as modifications.<br/>
/// <b>Complexity:</b> Key operations are O(log n). Operations that also match a value (<see cref="FindNode(TKey, TValue)"/>,
/// <see cref="Remove(TKey, TValue)"/>) scan the entries of that key.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var map = new OrderedMultiMap&lt;int, string&gt;();
/// map.Add(1, "a");
/// map.Add(1, "b"); // A second entry with the same key.
/// map.Add(0, "c");
///
/// foreach (var (key, value) in map)
/// {
///     Console.WriteLine($"{key}: {value}"); // 0: c, 1: a, 1: b
/// }
///
/// foreach (var value in map.EnumerateValues(1))
/// {
///     Console.WriteLine(value); // a, b
/// }
///
/// map.Remove(1, "b"); // Removes one entry; map.Remove(1) would remove the oldest entry, "a".
/// </code>
/// </example>
public class OrderedMultiMap<TKey, TValue> : IEnumerable<KeyValuePair<TKey, TValue>>
{
    #region Node

    /// <summary>
    /// An entry of an <see cref="OrderedMultiMap{TKey, TValue}"/>, linked to its neighbors in map order. The map creates nodes; they cannot be
    /// constructed directly.
    /// </summary>
    /// <remarks>
    /// Read the key and value from <see cref="Key"/> and <see cref="Value"/>. To change them, use <see cref="SetNodeKey(Node, TKey)"/> and
    /// <see cref="SetNodeValue(Node, TValue)"/> on the map. Removing the entry makes the node unused; it can then be passed to
    /// <see cref="Add(TKey, TValue, Node)"/> for reuse.
    /// </remarks>
    public class Node
    {
        internal Node(TKey key, TValue value, NodeColor color)
        {
            this.Key = key;
            this.Value = value;
            this.Color = color;
        }

        /// <summary>
        /// Gets the key stored in the node, or the default value if the node is unused.
        /// </summary>
        public TKey Key { get; internal set; }

        /// <summary>
        /// Gets the value stored in the node, or the default value if the node is unused.
        /// </summary>
        public TValue Value { get; internal set; }

        internal Node? Parent { get; set; }

        internal Node? Left { get; set; }

        internal Node? Right { get; set; }

        internal Node? ListPrevious { get; set; }

        internal Node? ListNext { get; set; }

        internal NodeColor Color { get; set; }

        /// <summary>
        /// Gets the previous node in map order, or <see langword="null"/> for the first node or an unused node.
        /// </summary>
        public Node? Previous
        {
            get
            {
                if (this.IsLinkedListNode)
                {
                    return this.ListPrevious;
                }

                if (this.Left is not null)
                {
                    var node = this.Left;
                    while (node.Right is not null)
                    {
                        node = node.Right;
                    }

                    return node.IsSingleNode ? node : node.ListPrevious;
                }

                var current = this;
                var parent = this.Parent;
                while (parent is not null && ReferenceEquals(current, parent.Left))
                {
                    current = parent;
                    parent = parent.Parent;
                }

                return parent is null || parent.IsSingleNode
                    ? parent
                    : parent.ListPrevious;
            }
        }

        /// <summary>
        /// Gets the next node in map order, or <see langword="null"/> for the last node or an unused node.
        /// </summary>
        public Node? Next => GetNextNode(this);

        /// <summary>
        /// Changes the value in place, without checking whether the node is in use and without invalidating enumerators.
        /// </summary>
        /// <param name="value">The new value.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnsafeChangeValue(TValue value)
            => this.Value = value;

        internal static bool IsNonNullRed(Node? node)
            => node is not null && node.IsRed;

        internal static bool IsNullOrBlack(Node? node)
            => node is null || node.IsBlack;

        internal bool IsBlack => this.Color == NodeColor.Black;

        internal bool IsRed => this.Color == NodeColor.Red;

        internal bool IsUnused => this.Color == NodeColor.Unused;

        internal bool IsLinkedListNode => this.Color == NodeColor.LinkedList;

        internal bool IsSingleNode => this.ListPrevious is null;

        /// <summary>
        /// Returns a debugging string.
        /// </summary>
        /// <returns>The node color followed by its value.</returns>
        public override string ToString()
            => this.Color.ToString() + ": " + this.Value?.ToString();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ColorBlack()
            => this.Color = NodeColor.Black;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void ColorRed()
            => this.Color = NodeColor.Red;

        internal void Clear()
        {
            this.Key = default!;
            this.Value = default!;
            this.Parent = null;
            this.Left = null;
            this.Right = null;
            this.ListPrevious = null;
            this.ListNext = null;
            this.Color = NodeColor.Unused;
        }

        internal void Reset(TKey key, TValue value, NodeColor color)
        {
            this.Key = key;
            this.Value = value;
            this.Parent = null;
            this.Left = null;
            this.Right = null;
            this.ListPrevious = null;
            this.ListNext = null;
            this.Color = color;
        }
    }

    #endregion

    private readonly IComparer<TKey> comparer;
    private readonly IHotTreeMethod<TKey, TValue>? hotTreeMethod;
    private Node? root;
    private int version;
    private int count;

    /// <summary>
    /// Gets the number of entries in the map, including those with duplicate keys.
    /// </summary>
    public int Count => this.count;

    /// <summary>
    /// Gets a value indicating whether the keys are sorted in descending order.
    /// </summary>
    public bool IsReversed { get; }

    /// <summary>
    /// Gets the comparer used to order the keys.
    /// </summary>
    /// <remarks>
    /// With the default comparer, a key whose runtime type implements <c>IComparable&lt;TKey&gt;</c> is compared through
    /// that interface even when <typeparamref name="TKey"/> itself does not implement it (for example, <see cref="object"/>
    /// or an interface); calling this comparer directly on such keys may order them differently or throw.
    /// </remarks>
    public IComparer<TKey> Comparer => this.comparer;

    /// <summary>
    /// Gets the specialized search the map uses for <typeparamref name="TKey"/>, or <see langword="null"/> when none is available. This is
    /// informational; the map uses it automatically. One is resolved only when <see cref="Comparer"/> is <see cref="Comparer{T}.Default"/> and the
    /// key type is supported by <see cref="HotMethodResolver"/>.
    /// </summary>
    public IHotTreeMethod<TKey, TValue>? HotTreeMethod => this.hotTreeMethod;

    /// <summary>
    /// Gets the keys in map order, one per entry (duplicates are repeated), as a struct for <c>foreach</c>. It is a live view, not a snapshot or an
    /// <see cref="ICollection{T}"/>.
    /// </summary>
    public KeyEnumerable Keys
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(this);
    }

    /// <summary>
    /// Gets the values in map order, as a struct for <c>foreach</c>. It is a live view, not a snapshot or an <see cref="ICollection{T}"/>.
    /// </summary>
    public ValueEnumerable Values
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => new(this);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderedMultiMap{TKey, TValue}"/> class that is empty and uses the default comparer.
    /// </summary>
    /// <param name="reverse"><see langword="true"/> to sort the keys in descending order.</param>
    public OrderedMultiMap(bool reverse = false)
        : this(Comparer<TKey>.Default, reverse)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderedMultiMap{TKey, TValue}"/> class that is empty and uses the specified comparer.
    /// </summary>
    /// <param name="comparer">The comparer to use for the keys, or <see langword="null"/> for <see cref="Comparer{T}.Default"/>.</param>
    /// <param name="reverse"><see langword="true"/> to sort the keys in descending order, that is, in the reverse of the comparer's order.</param>
    public OrderedMultiMap(IComparer<TKey>? comparer, bool reverse = false)
    {
        this.IsReversed = reverse;
        this.comparer = comparer ?? Comparer<TKey>.Default;
        this.hotTreeMethod = HotMethodResolver.Get<TKey, TValue>(this.comparer);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderedMultiMap{TKey, TValue}"/> class with the entries of a dictionary, using the default
    /// comparer. To copy any other sequence, add its entries one by one.
    /// </summary>
    /// <param name="dictionary">The dictionary whose entries are copied.</param>
    /// <param name="reverse"><see langword="true"/> to sort the keys in descending order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dictionary"/> is <see langword="null"/>.</exception>
    public OrderedMultiMap(IDictionary<TKey, TValue> dictionary, bool reverse = false)
        : this(dictionary, Comparer<TKey>.Default, reverse)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderedMultiMap{TKey, TValue}"/> class with the entries of a dictionary, using the specified
    /// comparer. To copy any other sequence, add its entries one by one.
    /// </summary>
    /// <param name="dictionary">The dictionary whose entries are copied.</param>
    /// <param name="comparer">The comparer to use for the keys, or <see langword="null"/> for <see cref="Comparer{T}.Default"/>.</param>
    /// <param name="reverse"><see langword="true"/> to sort the keys in descending order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dictionary"/> is <see langword="null"/>.</exception>
    public OrderedMultiMap(IDictionary<TKey, TValue> dictionary, IComparer<TKey>? comparer, bool reverse = false)
        : this(comparer, reverse)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        foreach (var item in dictionary)
        {
            this.Add(item.Key, item.Value);
        }
    }

    /// <summary>
    /// Gets the first node in map order, or <see langword="null"/> if the map is empty.
    /// </summary>
    public Node? First
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => GetFirst(this.root);
    }

    /// <summary>
    /// Gets the last node in map order, or <see langword="null"/> if the map is empty.
    /// </summary>
    public Node? Last
    {
        get
        {
            var node = GetLastTreeNode(this.root);
            return node is null || node.IsSingleNode
                ? node
                : node.ListPrevious;
        }
    }

    /// <summary>
    /// Gets the value of the oldest entry with the specified key. The setter always adds an entry, like <see cref="Add(TKey, TValue)"/>; it never
    /// replaces a value. To replace one, use <see cref="SetNodeValue(Node, TValue)"/>.
    /// </summary>
    /// <param name="key">The key of the value.</param>
    /// <returns>The value of the oldest entry with <paramref name="key"/>.</returns>
    /// <exception cref="KeyNotFoundException">The key does not exist (getter only). Use <see cref="TryGetValue(TKey, out TValue)"/> to test instead
    /// of throwing.</exception>
    public TValue this[TKey key]
    {
        get
        {
            var node = this.FindFirstNode(key);
            if (node is not null)
            {
                return node.Value;
            }

            return CollectionHelper.ThrowKeyNotFound<TValue>();
        }

        set
        {
            this.Add(key, value);
        }
    }

    /// <summary>
    /// Determines whether the collection contains the specified key.
    /// </summary>
    /// <param name="key">The key to locate.</param>
    /// <returns><see langword="true"/> if the key is found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ContainsKey(TKey? key)
        => this.FindFirstNode(key) is not null;

    /// <summary>
    /// Determines whether the collection contains the specified value, using <see cref="EqualityComparer{T}.Default"/>.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns><see langword="true"/> if the value is found; otherwise, <see langword="false"/>.</returns>
    public bool ContainsValue(TValue value)
    {
        var comparer = EqualityComparer<TValue>.Default;
        var node = this.First;
        while (node is not null)
        {
            if (comparer.Equals(node.Value, value))
            {
                return true;
            }

            node = node.Next;
        }

        return false;
    }

    /// <summary>
    /// Attempts to get the value of the oldest entry with the specified key.
    /// </summary>
    /// <param name="key">The key to locate.</param>
    /// <param name="value">When this method returns, the value of the oldest entry with <paramref name="key"/>; otherwise, the default value.</param>
    /// <returns><see langword="true"/> if the key was found; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool TryGetValue(TKey? key, [MaybeNullWhen(false)] out TValue value)
    {
        var node = this.FindFirstNode(key);
        if (node is not null)
        {
            value = node.Value;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>
    /// Removes all elements. Their nodes become unused and can be reused with <see cref="Add(TKey, TValue, Node)"/>.
    /// </summary>
    public void Clear()
    {
        if (this.root is null)
        {
            return;
        }

        ClearTree(this.root);
        this.root = null;
        this.count = 0;
        this.version++;
    }

    /// <summary>
    /// Copies the key-value pairs to an array, in map order.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="index">The zero-based destination index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative or greater than the array length.</exception>
    /// <exception cref="ArgumentException">The array is too small to hold the elements starting at <paramref name="index"/>.</exception>
    public void CopyTo(KeyValuePair<TKey, TValue>[] array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        if ((uint)index > (uint)array.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (array.Length - index < this.count)
        {
            throw new ArgumentException(
                "The destination array is too small.",
                nameof(array));
        }

        var node = this.First;
        while (node is not null)
        {
            array[index++] = new(node.Key, node.Value);
            node = node.Next;
        }
    }

    /// <summary>
    /// Removes one entry: the oldest one with the specified key. To remove every entry with the key, call this method until it returns
    /// <see langword="false"/>.
    /// </summary>
    /// <param name="key">The key to remove.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(TKey? key)
    {
        var node = this.FindFirstNode(key);
        if (node is null)
        {
            return false;
        }

        this.RemoveNode(node);
        return true;
    }

    /// <summary>
    /// Removes one entry: the oldest one with the specified key and value.
    /// </summary>
    /// <param name="key">The key to remove.</param>
    /// <param name="value">The value to match, using <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <returns><see langword="true"/> if an entry was removed; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Remove(TKey? key, TValue value)
    {
        var node = this.FindNode(key, value);
        if (node is null)
        {
            return false;
        }

        this.RemoveNode(node);
        return true;
    }

    /// <summary>
    /// Adds an entry. If the key already exists, the new entry is placed after the existing entries with that key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <returns><c>Node</c>: the new node. <c>NewlyAdded</c>: always <see langword="true"/>.</returns>
    public (Node Node, bool NewlyAdded) Add(TKey key, TValue value)
        => this.Probe(key, value, null);

    /// <summary>
    /// Adds an entry, storing it in an unused node instead of allocating one. If the key already exists, the new entry is placed after the existing
    /// entries with that key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    /// <param name="reuse">A removed node. If it is still in use, it is left untouched and a new node is allocated.</param>
    /// <returns><c>Node</c>: the node that holds the new entry. <c>NewlyAdded</c>: always <see langword="true"/>.</returns>
    public (Node Node, bool NewlyAdded) Add(TKey key, TValue value, Node reuse)
        => this.Probe(key, value, reuse);

    /// <summary>
    /// Changes the key of an active node, keeping the same node object and value. The node is moved after the existing entries with the new key.
    /// </summary>
    /// <param name="node">An active node of this map.</param>
    /// <param name="key">The new key.</param>
    /// <returns><see langword="true"/> if the key was changed; <see langword="false"/> if the node is unused or <paramref name="key"/> compares equal
    /// to its current key (the stored key is kept).</returns>
    /// <remarks>
    /// If the comparer throws, the map is unchanged.
    /// </remarks>
    public bool SetNodeKey(Node node, TKey key)
    {
        if (node.IsUnused)
        {
            return false;
        }

        var cmp = this.CompareInTreeOrder(node.Key, key);
        if (cmp == 0)
        {
            return false;
        }

        // Only a single tree node may be changed in place.
        // Nodes in a duplicate group must all retain the same key.
        if (node.IsSingleNode)
        {
            if (cmp < 0)
            {
                var next = node.Next;
                if (next is null ||
                    this.CompareInTreeOrder(next.Key, key) > 0)
                {
                    node.Key = key;
                    this.version++;
                    return true;
                }
            }
            else
            {
                var previous = node.Previous;
                if (previous is null ||
                    this.CompareInTreeOrder(previous.Key, key) < 0)
                {
                    node.Key = key;
                    this.version++;
                    return true;
                }
            }
        }

        // Resolve the destination before changing the map; no comparer is called after removal.
        var (position, parent) = this.SearchFirstNode(this.root, key);
        var value = node.Value;
        if (!node.IsSingleNode)
        {
            // Removing a node from a duplicate group keeps the tree shape (the next duplicate takes the
            // place of a removed tree node), so the new position is searched before anything changes
            // and a throwing comparer leaves the map untouched.
            var successor = node.ListNext;
            this.RemoveNode(node);
            if (ReferenceEquals(parent, node))
            {
                parent = successor;
            }

            this.Link(position, parent, key, value, node);
            return true;
        }

        var nextTreeNode = position < 0 ? parent : parent is null ? null : GetNextTreeNode(parent);
        this.RemoveNode(node);
        if (position == 0)
        {
            // An existing duplicate group survives removal of this unique key.
            this.Link(0, parent, key, value, node);
        }
        else if (nextTreeNode is not null && nextTreeNode.Left is null)
        {
            this.Link(-1, nextTreeNode, key, value, node);
        }
        else
        {
            // Deletion may rotate the tree, so recover the insertion gap from its successor.
            this.Link(1, GetLastTreeNode(nextTreeNode is null ? this.root : nextTreeNode.Left), key, value, node);
        }

        return true;
    }

    /// <summary>
    /// Changes the value of an active node without invalidating enumerators. An unused node is ignored.
    /// </summary>
    /// <param name="node">An active node of this map.</param>
    /// <param name="value">The new value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetNodeValue(Node node, TValue value)
    {
        if (!node.IsUnused)
        {
            node.Value = value;
        }
    }

    /// <summary>
    /// Removes the specified node without searching for its key. An unused node is ignored.
    /// </summary>
    /// <param name="node">A node of this map. Ownership is not checked.</param>
    /// <remarks>
    /// The removed node becomes unused and can be reused with <see cref="Add(TKey, TValue, Node)"/>.
    /// </remarks>
    public void RemoveNode(Node node)
    {
        if (node.IsUnused)
        {
            return;
        }

        this.version++;
        this.count--;

        if (node.IsLinkedListNode)
        {
            node.ListPrevious!.ListNext = node.ListNext;
            node.ListNext!.ListPrevious = node.ListPrevious;
            var head = node.ListNext!;
            if (ReferenceEquals(head, head.ListNext))
            {
                Debug.Assert(!head.IsLinkedListNode);
                head.ListPrevious = null;
                head.ListNext = null;
            }

            node.Clear();
            return;
        }

        if (!node.IsSingleNode)
        {
            // Promote the next duplicate to the tree node.
            node.ListPrevious!.ListNext = node.ListNext;
            node.ListNext!.ListPrevious = node.ListPrevious;
            var newHead = node.ListNext!;
            newHead.Color = node.Color;
            this.TransplantNode(newHead, node);
            newHead.Left = node.Left;
            if (newHead.Left is not null)
            {
                newHead.Left.Parent = newHead;
            }

            newHead.Right = node.Right;
            if (newHead.Right is not null)
            {
                newHead.Right.Parent = newHead;
            }

            if (ReferenceEquals(newHead.ListNext, newHead))
            {
                newHead.ListPrevious = null;
                newHead.ListNext = null;
            }

            node.Clear();
            return;
        }

        this.RemoveTreeNode(node);
    }

    [Leash.Exempt("Keep node replacement, rotations, and recoloring together in the deletion hot path to avoid additional helper calls and state passing.")]
    private void RemoveTreeNode(Node node)
    {
        var originalColor = node.Color;
        Node? replacement;
        Node? fixParent = node.Parent;
        var direction = 0;
        if (node.Parent is not null)
        {
            direction = ReferenceEquals(node, node.Parent.Left) ? -1 : 1;
        }

        if (node.Left is null)
        {
            replacement = node.Right;
            this.TransplantNode(node.Right, node);
        }
        else if (node.Right is null)
        {
            replacement = node.Left;
            this.TransplantNode(node.Left, node);
        }
        else
        {
            var successor = node.Right;
            while (successor.Left is not null)
            {
                successor = successor.Left;
            }

            originalColor = successor.Color;
            replacement = successor.Right;
            if (ReferenceEquals(successor.Parent, node))
            {
                fixParent = successor;
                direction = 1;
            }
            else
            {
                fixParent = successor.Parent;
                direction = -1;
                this.TransplantNode(successor.Right, successor);
                successor.Right = node.Right;
                successor.Right.Parent = successor;
            }

            this.TransplantNode(successor, node);
            successor.Left = node.Left;
            successor.Left.Parent = successor;
            successor.Color = node.Color;
        }

        // The root stays black without a final recolor: a red node is never the root, the node that
        // takes the removed node's place is either recolored black or inherits its color, the fixup loop
        // below blackens the root when it reaches it, and any node the loop rotates into the root's place is black.
        if (originalColor == NodeColor.Red)
        {
            node.Clear();
            return;
        }

        // A non-null replacement of a removed black node is red in a valid red-black tree;
        // recoloring it black restores the black height.
        if (replacement is not null)
        {
            replacement.ColorBlack();
            node.Clear();
            return;
        }

        if (fixParent is null)
        {
            // The removed node was the only node, so the tree is now empty.
            node.Clear();
            return;
        }

        var parent = fixParent;
        while (true)
        {
            // The sibling is never null: its subtree's black height exceeds the deficit side's by one,
            // so it is at least one. After the red-sibling rotation, the new sibling is a former child
            // of the red sibling and has the same black height.
            Node sibling;
            if (direction < 0)
            {
                sibling = parent.Right!;
                if (sibling.IsRed)
                {
                    sibling.ColorBlack();
                    parent.ColorRed();
                    this.RotateLeft(parent);
                    sibling = parent.Right!;
                }

                if (Node.IsNullOrBlack(sibling.Left) &&
                    Node.IsNullOrBlack(sibling.Right))
                {
                    // Propagate the black-height deficit.
                    sibling.ColorRed();
                }
                else
                {
                    // Inner rotation only when the far child is black (CLRS);
                    // when both children are red, go directly to the far-child case.
                    if (Node.IsNullOrBlack(sibling.Right))
                    {
                        sibling.Left!.ColorBlack();
                        sibling.ColorRed();
                        this.RotateRight(sibling);
                        sibling = parent.Right!;
                    }

                    sibling.Color = parent.Color;
                    parent.ColorBlack();
                    sibling.Right!.ColorBlack();
                    this.RotateLeft(parent);
                    break;
                }
            }
            else
            {
                sibling = parent.Left!;
                if (sibling.IsRed)
                {
                    sibling.ColorBlack();
                    parent.ColorRed();
                    this.RotateRight(parent);
                    sibling = parent.Left!;
                }

                if (Node.IsNullOrBlack(sibling.Left) &&
                    Node.IsNullOrBlack(sibling.Right))
                {
                    // Propagate the black-height deficit.
                    sibling.ColorRed();
                }
                else
                {
                    // Inner rotation only when the far child is black (CLRS);
                    // when both children are red, go directly to the far-child case.
                    if (Node.IsNullOrBlack(sibling.Left))
                    {
                        sibling.Right!.ColorBlack();
                        sibling.ColorRed();
                        this.RotateLeft(sibling);
                        sibling = parent.Left!;
                    }

                    sibling.Color = parent.Color;
                    parent.ColorBlack();
                    sibling.Left!.ColorBlack();
                    this.RotateRight(parent);
                    break;
                }
            }

            if (parent.IsRed || parent.Parent is null)
            {
                parent.ColorBlack();
                break;
            }

            var nextParent = parent.Parent;
            direction = ReferenceEquals(parent, nextParent.Left)
                ? -1
                : 1;
            parent = nextParent;
        }

        node.Clear();
    }

    #region Search

    [Leash.Exempt("Keep null, primitive, value-type, and comparable search fast paths together for both sort directions to preserve JIT optimization opportunities.")]
    private (int Comparison, Node? Node) SearchFirstNode(Node? target, TKey? key)
    {
        var node = target;
        Node? parent = null;
        var cmp = 0;
        var comparer = this.comparer;
        var hotMethod = this.hotTreeMethod;

        if (!this.IsReversed)
        {
            // Comparer<TKey>.Default orders null before every other key; a custom comparer
            // defines its own null order, so null keys go through it (last loop below).
            // This also runs before HotMethod, which is only defined for non-null value keys.
            if (key is null)
            {
                if (ReferenceEquals(comparer, Comparer<TKey>.Default))
                {
                    while (node is not null)
                    {
                        if (node.Key is null)
                        {
                            return (0, node);
                        }

                        parent = node;
                        cmp = -1;
                        node = node.Left;
                    }

                    return (cmp, parent);
                }
            }
            else if (hotMethod is not null)
            {
                return hotMethod.SearchNode(node, key);
            }

            if (typeof(TKey).IsValueType &&
                ReferenceEquals(comparer, Comparer<TKey>.Default))
            {
                // Comparer<TKey>.Default.Compare is devirtualized and inlined by the JIT
                // for value-type instantiations.
                while (node is not null)
                {
                    cmp = Comparer<TKey>.Default.Compare(key, node.Key);
                    parent = node;
                    if (cmp < 0)
                    {
                        node = node.Left;
                    }
                    else if (cmp > 0)
                    {
                        node = node.Right;
                    }
                    else
                    {
                        return (0, node);
                    }
                }

                return (cmp, parent);
            }

            if (!typeof(TKey).IsValueType &&
                ReferenceEquals(comparer, Comparer<TKey>.Default) &&
                key is IComparable<TKey> comparable)
            {
                while (node is not null)
                {
                    // Comparer<TKey>.Default never passes null to CompareTo; a null key sorts first.
                    cmp = node.Key is null ? 1 : comparable.CompareTo(node.Key);
                    parent = node;
                    if (cmp < 0)
                    {
                        node = node.Left;
                    }
                    else if (cmp > 0)
                    {
                        node = node.Right;
                    }
                    else
                    {
                        return (0, node);
                    }
                }

                return (cmp, parent);
            }

            while (node is not null)
            {
                cmp = comparer.Compare(key, node.Key);
                parent = node;
                if (cmp < 0)
                {
                    node = node.Left;
                }
                else if (cmp > 0)
                {
                    node = node.Right;
                }
                else
                {
                    return (0, node);
                }
            }
        }
        else
        {
            // See the forward direction for the null handling.
            if (key is null)
            {
                if (ReferenceEquals(comparer, Comparer<TKey>.Default))
                {
                    while (node is not null)
                    {
                        if (node.Key is null)
                        {
                            return (0, node);
                        }

                        parent = node;
                        cmp = 1;
                        node = node.Right;
                    }

                    return (cmp, parent);
                }
            }
            else if (hotMethod is not null)
            {
                return hotMethod.SearchNodeReverse(node, key);
            }

            if (typeof(TKey).IsValueType &&
                ReferenceEquals(comparer, Comparer<TKey>.Default))
            {
                while (node is not null)
                {
                    var c = Comparer<TKey>.Default.Compare(key, node.Key);
                    parent = node;
                    if (c > 0)
                    {
                        cmp = -1;
                        node = node.Left;
                    }
                    else if (c < 0)
                    {
                        cmp = 1;
                        node = node.Right;
                    }
                    else
                    {
                        return (0, node);
                    }
                }

                return (cmp, parent);
            }

            if (!typeof(TKey).IsValueType &&
                ReferenceEquals(comparer, Comparer<TKey>.Default) &&
                key is IComparable<TKey> comparable)
            {
                while (node is not null)
                {
                    var c = node.Key is null ? 1 : comparable.CompareTo(node.Key);
                    parent = node;
                    if (c > 0)
                    {
                        cmp = -1;
                        node = node.Left;
                    }
                    else if (c < 0)
                    {
                        cmp = 1;
                        node = node.Right;
                    }
                    else
                    {
                        return (0, node);
                    }
                }

                return (cmp, parent);
            }

            while (node is not null)
            {
                var c = comparer.Compare(key, node.Key);
                parent = node;
                if (c > 0)
                {
                    cmp = -1;
                    node = node.Left;
                }
                else if (c < 0)
                {
                    cmp = 1;
                    node = node.Right;
                }
                else
                {
                    return (0, node);
                }
            }
        }

        return (cmp, parent);
    }

    /// <summary>
    /// Finds the oldest entry with the specified key.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The first matching node in map order, or <see langword="null"/> if not found.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Node? FindFirstNode(TKey? key)
    {
        var result = this.SearchFirstNode(this.root, key);
        return result.Comparison == 0 ? result.Node : null;
    }

    /// <summary>
    /// Finds the oldest entry with the specified key and value.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value to match, using <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <returns>The first matching node in map order, or <see langword="null"/> if not found.</returns>
    public Node? FindNode(TKey? key, TValue value)
    {
        var result = this.SearchFirstNode(this.root, key);
        if (result.Comparison != 0 || result.Node is null)
        {
            return null;
        }

        var node = result.Node;
        var comparer = EqualityComparer<TValue>.Default;
        if (node.IsSingleNode)
        {
            return comparer.Equals(node.Value, value)
                ? node
                : null;
        }

        do
        {
            if (comparer.Equals(node.Value, value))
            {
                return node;
            }

            node = node.ListNext!;
        }
        while (node.IsLinkedListNode);

        return null;
    }

    /// <summary>
    /// Gets the first node at or after the specified key in map order. The key itself does not have to exist.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The first node at or after <paramref name="key"/> in map order (the oldest entry of its key), or <see langword="null"/> if none
    /// exists.</returns>
    public Node? GetLowerBound(TKey? key)
    {
        var (cmp, node) = this.SearchFirstNode(this.root, key);
        if (node is null || cmp <= 0)
        {
            return node;
        }

        return GetNextTreeNode(node);
    }

    /// <summary>
    /// Gets the last node at or before the specified key in map order. The key itself does not have to exist.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>The last node at or before <paramref name="key"/> in map order (the newest entry of its key), or <see langword="null"/> if none
    /// exists.</returns>
    public Node? GetUpperBound(TKey? key)
    {
        var (cmp, node) = this.SearchFirstNode(this.root, key);
        if (node is null)
        {
            return null;
        }

        if (cmp >= 0)
        {
            return node.IsSingleNode
                ? node
                : node.ListPrevious;
        }

        return node.Previous;
    }

    /// <summary>
    /// Gets the first and last nodes of the inclusive range between two keys, including duplicates. To visit the range, follow
    /// <see cref="Node.Next"/> from <c>Lower</c> through <c>Upper</c>.
    /// </summary>
    /// <param name="lower">The bound that comes first in map order (the larger key when the map is reversed).</param>
    /// <param name="upper">The bound that comes last in map order (the smaller key when the map is reversed).</param>
    /// <returns><c>Lower</c>: the first node at or after <paramref name="lower"/>. <c>Upper</c>: the last node at or before <paramref name="upper"/>.
    /// Both are <see langword="null"/> if the range is empty.</returns>
    public (Node? Lower, Node? Upper) GetRange(TKey? lower, TKey? upper)
    {
        var lowerNode = this.GetLowerBound(lower);
        if (lowerNode is null)
        {
            return (null, null);
        }

        var upperNode = this.GetUpperBound(upper);
        if (upperNode is null ||
            this.CompareInTreeOrder(lowerNode.Key, upperNode.Key) > 0)
        {
            return (null, null);
        }

        return (lowerNode, upperNode);
    }

    /// <summary>
    /// Enumerates the nodes with the specified key in insertion order, without allocation.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>A struct for <c>foreach</c>. It is empty if the key does not exist.</returns>
    /// <remarks>
    /// Modifying the map during the enumeration, including removing the current node, makes the enumerator throw
    /// <see cref="InvalidOperationException"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public NodeEnumerable EnumerateNodes(TKey? key)
        => new(this, key);

    /// <summary>
    /// Enumerates the values with the specified key in insertion order, without allocation.
    /// </summary>
    /// <param name="key">The key.</param>
    /// <returns>A struct for <c>foreach</c>. It is empty if the key does not exist.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MatchedValueEnumerable EnumerateValues(TKey? key)
        => new(this, key);

    /// <summary>
    /// The nodes with one key, in insertion order. Returned by <see cref="EnumerateNodes(TKey)"/>.
    /// </summary>
    public readonly struct NodeEnumerable : IEnumerable<Node>
    {
        private readonly OrderedMultiMap<TKey, TValue> map;
        private readonly TKey? key;

        internal NodeEnumerable(OrderedMultiMap<TKey, TValue> map, TKey? key)
        {
            this.map = map;
            this.key = key;
        }

        /// <summary>
        /// Returns a struct enumerator over the matching nodes, for use by <c>foreach</c>.
        /// </summary>
        /// <returns>An enumerator positioned before the first node.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Enumerator GetEnumerator()
            => new(this.map, this.key);

        IEnumerator<Node> IEnumerable<Node>.GetEnumerator()
            => new Enumerator(this.map, this.key);

        IEnumerator IEnumerable.GetEnumerator()
            => new Enumerator(this.map, this.key);

        /// <summary>
        /// Enumerates the nodes of a duplicate-key group in insertion order.
        /// </summary>
        public struct Enumerator : IEnumerator<Node>
        {
            private readonly OrderedMultiMap<TKey, TValue> map;
            private readonly TKey? key;
            private readonly int version;
            private Node? current;
            private Node? next;

            internal Enumerator(OrderedMultiMap<TKey, TValue> map, TKey? key)
            {
                this.map = map;
                this.key = key;
                this.version = map.version;
                this.current = null;
                this.next = map.FindFirstNode(key);
            }

            /// <summary>
            /// Gets the element at the current position of the enumerator.
            /// </summary>
            public readonly Node Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => this.current!;
            }

            object IEnumerator.Current => this.GetValidatedCurrent();

            /// <summary>
            /// Advances the enumerator to the next element.
            /// </summary>
            /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
            /// <exception cref="InvalidOperationException">The map was modified after the enumerator was created.</exception>
            public bool MoveNext()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                var node = this.next;
                if (node is null)
                {
                    this.current = null;
                    return false;
                }

                this.current = node;
                if (node.IsSingleNode)
                {
                    this.next = null;
                }
                else
                {
                    var listNext = node.ListNext!;
                    this.next = listNext.IsLinkedListNode ? listNext : null;
                }

                return true;
            }

            /// <summary>
            /// Releases the resources used by the enumerator. This is a no-op.
            /// </summary>
            public void Dispose()
            {
            }

            void IEnumerator.Reset() => this.ResetCore();

            // Non-interface members, so that a wrapping enumerator can use them on its field
            // without boxing a copy (which would reset or read the copy instead).
            internal readonly Node GetValidatedCurrent()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                if (this.current is null)
                {
                    ThrowInvalidEnumeratorState();
                }

                return this.current;
            }

            internal void ResetCore()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                this.current = null;
                this.next = this.map.FindFirstNode(this.key);
            }
        }
    }

    /// <summary>
    /// The values with one key, in insertion order. Returned by <see cref="EnumerateValues(TKey)"/>.
    /// </summary>
    public readonly struct MatchedValueEnumerable : IEnumerable<TValue>
    {
        private readonly OrderedMultiMap<TKey, TValue> map;
        private readonly TKey? key;

        internal MatchedValueEnumerable(OrderedMultiMap<TKey, TValue> map, TKey? key)
        {
            this.map = map;
            this.key = key;
        }

        /// <summary>
        /// Returns a struct enumerator over the matching values, for use by <c>foreach</c>.
        /// </summary>
        /// <returns>An enumerator positioned before the first value.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Enumerator GetEnumerator()
            => new(this.map, this.key);

        IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator()
            => new Enumerator(this.map, this.key);

        IEnumerator IEnumerable.GetEnumerator()
            => new Enumerator(this.map, this.key);

        /// <summary>
        /// Enumerates the values of a duplicate-key group in insertion order.
        /// </summary>
        public struct Enumerator : IEnumerator<TValue>
        {
            private NodeEnumerable.Enumerator enumerator;

            internal Enumerator(OrderedMultiMap<TKey, TValue> map, TKey? key)
            {
                this.enumerator = new NodeEnumerable.Enumerator(map, key);
            }

            /// <summary>
            /// Gets the element at the current position of the enumerator.
            /// </summary>
            public readonly TValue Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => this.enumerator.Current.Value;
            }

            object? IEnumerator.Current
                => this.enumerator.GetValidatedCurrent().Value;

            /// <summary>
            /// Advances the enumerator to the next element.
            /// </summary>
            /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
            /// <exception cref="InvalidOperationException">The map was modified after the enumerator was created.</exception>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
                => this.enumerator.MoveNext();

            /// <summary>
            /// Releases the resources used by the enumerator. This is a no-op.
            /// </summary>
            public void Dispose()
            {
            }

            void IEnumerator.Reset()
                => this.enumerator.ResetCore();
        }
    }

    #endregion

    #region Enumerator

    /// <summary>
    /// Returns a struct enumerator over the key-value pairs in map order, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first entry.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator()
        => new(this);

    IEnumerator<KeyValuePair<TKey, TValue>>
        IEnumerable<KeyValuePair<TKey, TValue>>.GetEnumerator()
        => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator()
        => new Enumerator(this);

    /// <summary>
    /// Enumerates the key/value pairs of an <see cref="OrderedMultiMap{TKey, TValue}"/> in map order.
    /// </summary>
    public struct Enumerator : IEnumerator<KeyValuePair<TKey, TValue>>
    {
        private readonly OrderedMultiMap<TKey, TValue> map;
        private readonly int version;
        private Node? current;
        private Node? next;

        internal Enumerator(OrderedMultiMap<TKey, TValue> map)
        {
            this.map = map;
            this.version = map.version;
            this.current = null;
            this.next = GetFirst(map.root);
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        public readonly KeyValuePair<TKey, TValue> Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var node = this.current!;
                return new(node.Key, node.Value);
            }
        }

        object IEnumerator.Current
        {
            get
            {
                this.ValidateCurrent();
                return this.Current;
            }
        }

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
        /// <exception cref="InvalidOperationException">The map was modified after the enumerator was created.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            if (this.version != this.map.version)
            {
                ThrowVersionMismatch();
            }

            var node = this.next;
            if (node is null)
            {
                this.current = null;
                return false;
            }

            this.current = node;
            this.next = GetNextNode(node);
            return true;
        }

        /// <summary>
        /// Releases the resources used by the enumerator. This is a no-op.
        /// </summary>
        public void Dispose()
        {
        }

        void IEnumerator.Reset()
        {
            if (this.version != this.map.version)
            {
                ThrowVersionMismatch();
            }

            this.current = null;
            this.next = GetFirst(this.map.root);
        }

        private readonly void ValidateCurrent()
        {
            if (this.version != this.map.version)
            {
                ThrowVersionMismatch();
            }

            if (this.current is null)
            {
                ThrowInvalidEnumeratorState();
            }
        }
    }

    /// <summary>
    /// A live view of the keys in map order. A key with several entries is repeated.
    /// </summary>
    /// <remarks>
    /// <c>foreach</c> over this struct does not allocate; enumerating through <see cref="IEnumerable{T}"/> (for example, with LINQ) boxes it.
    /// </remarks>
    public readonly struct KeyEnumerable : IEnumerable<TKey>
    {
        private readonly OrderedMultiMap<TKey, TValue> map;

        internal KeyEnumerable(OrderedMultiMap<TKey, TValue> map)
        {
            this.map = map;
        }

        /// <summary>
        /// Returns a struct enumerator over the keys, for use by <c>foreach</c>.
        /// </summary>
        /// <returns>An enumerator positioned before the first key.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Enumerator GetEnumerator()
            => new(this.map);

        IEnumerator<TKey> IEnumerable<TKey>.GetEnumerator()
            => new Enumerator(this.map);

        IEnumerator IEnumerable.GetEnumerator()
            => new Enumerator(this.map);

        /// <summary>
        /// Enumerates keys in map order.
        /// </summary>
        public struct Enumerator : IEnumerator<TKey>
        {
            private readonly OrderedMultiMap<TKey, TValue> map;
            private readonly int version;
            private Node? current;
            private Node? next;

            internal Enumerator(OrderedMultiMap<TKey, TValue> map)
            {
                this.map = map;
                this.version = map.version;
                this.current = null;
                this.next = GetFirst(map.root);
            }

            /// <summary>
            /// Gets the element at the current position of the enumerator.
            /// </summary>
            public readonly TKey Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => this.current!.Key;
            }

            object? IEnumerator.Current
            {
                get
                {
                    this.ValidateCurrent();
                    return this.current!.Key;
                }
            }

            /// <summary>
            /// Advances the enumerator to the next element.
            /// </summary>
            /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
            /// <exception cref="InvalidOperationException">The map was modified after the enumerator was created.</exception>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                var node = this.next;
                if (node is null)
                {
                    this.current = null;
                    return false;
                }

                this.current = node;
                this.next = GetNextNode(node);
                return true;
            }

            /// <summary>
            /// Releases the resources used by the enumerator. This is a no-op.
            /// </summary>
            public void Dispose()
            {
            }

            void IEnumerator.Reset()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                this.current = null;
                this.next = GetFirst(this.map.root);
            }

            internal readonly void ValidateCurrent()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                if (this.current is null)
                {
                    ThrowInvalidEnumeratorState();
                }
            }
        }
    }

    /// <summary>
    /// A live view of the values in map order.
    /// </summary>
    /// <remarks>
    /// <c>foreach</c> over this struct does not allocate; enumerating through <see cref="IEnumerable{T}"/> (for example, with LINQ) boxes it.
    /// </remarks>
    public readonly struct ValueEnumerable : IEnumerable<TValue>
    {
        private readonly OrderedMultiMap<TKey, TValue> map;

        internal ValueEnumerable(OrderedMultiMap<TKey, TValue> map)
        {
            this.map = map;
        }

        /// <summary>
        /// Returns a struct enumerator over the values, for use by <c>foreach</c>.
        /// </summary>
        /// <returns>An enumerator positioned before the first value.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Enumerator GetEnumerator()
            => new(this.map);

        IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator()
            => new Enumerator(this.map);

        IEnumerator IEnumerable.GetEnumerator()
            => new Enumerator(this.map);

        /// <summary>
        /// Enumerates values in map order.
        /// </summary>
        public struct Enumerator : IEnumerator<TValue>
        {
            private readonly OrderedMultiMap<TKey, TValue> map;
            private readonly int version;
            private Node? current;
            private Node? next;

            internal Enumerator(OrderedMultiMap<TKey, TValue> map)
            {
                this.map = map;
                this.version = map.version;
                this.current = null;
                this.next = GetFirst(map.root);
            }

            /// <summary>
            /// Gets the element at the current position of the enumerator.
            /// </summary>
            public readonly TValue Current
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => this.current!.Value;
            }

            object? IEnumerator.Current
            {
                get
                {
                    this.ValidateCurrent();
                    return this.current!.Value;
                }
            }

            /// <summary>
            /// Advances the enumerator to the next element.
            /// </summary>
            /// <returns><see langword="true"/> if the enumerator was advanced; <see langword="false"/> if it passed the end.</returns>
            /// <exception cref="InvalidOperationException">The map was modified after the enumerator was created.</exception>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public bool MoveNext()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                var node = this.next;
                if (node is null)
                {
                    this.current = null;
                    return false;
                }

                this.current = node;
                this.next = GetNextNode(node);
                return true;
            }

            /// <summary>
            /// Releases the resources used by the enumerator. This is a no-op.
            /// </summary>
            public void Dispose()
            {
            }

            void IEnumerator.Reset()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                this.current = null;
                this.next = GetFirst(this.map.root);
            }

            private readonly void ValidateCurrent()
            {
                if (this.version != this.map.version)
                {
                    ThrowVersionMismatch();
                }

                if (this.current is null)
                {
                    ThrowInvalidEnumeratorState();
                }
            }
        }
    }

    #endregion

    #region Insert

    private (Node Node, bool NewlyAdded) Probe(TKey key, TValue value, Node? reuse)
    {
        var (cmp, parent) = this.SearchFirstNode(this.root, key);
        return this.Link(cmp, parent, key, value, reuse);
    }

    /// <summary>
    /// Inserts a node at the position found by <see cref="SearchFirstNode"/>, without comparing keys.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Leash.Exempt("Keep node reuse, duplicate-group linking, and red-black balancing in the insertion hot path to avoid additional helper calls and state passing.")]
    private (Node Node, bool NewlyAdded) Link(int cmp, Node? parent, TKey key, TValue value, Node? reuse)
    {
        Node node;
        if (reuse is not null && reuse.IsUnused)
        {
            reuse.Reset(key, value, NodeColor.Red);
            node = reuse;
        }
        else
        {
            node = new Node(key, value, NodeColor.Red);
        }

        this.version++;
        this.count++;

        if (cmp == 0 && parent is not null)
        {
            node.Color = NodeColor.LinkedList;
            if (parent.IsSingleNode)
            {
                parent.ListPrevious = node;
                parent.ListNext = node;
                node.ListPrevious = parent;
                node.ListNext = parent;
            }
            else
            {
                node.ListPrevious = parent.ListPrevious;
                node.ListNext = parent;
                parent.ListPrevious!.ListNext = node;
                parent.ListPrevious = node;
            }

            return (node, true);
        }

        node.Parent = parent;
        if (parent is null)
        {
            this.root = node;
            node.ColorBlack();
            return (node, true);
        }

        if (cmp < 0)
        {
            parent.Left = node;
        }
        else
        {
            parent.Right = node;
        }

        var current = node;
#nullable disable
        while (current.Parent is not null && current.Parent.IsRed)
        {
            var grandParent = current.Parent.Parent;
            if (ReferenceEquals(current.Parent, grandParent.Right))
            {
                var uncle = grandParent.Left;
                if (uncle is not null && uncle.IsRed)
                {
                    uncle.ColorBlack();
                    current.Parent.ColorBlack();
                    grandParent.ColorRed();
                    current = grandParent;
                }
                else
                {
                    if (ReferenceEquals(current, current.Parent.Left))
                    {
                        current = current.Parent;
                        this.RotateRight(current);
                    }

                    current.Parent.ColorBlack();
                    current.Parent.Parent.ColorRed();
                    this.RotateLeft(current.Parent.Parent);
                    break;
                }
            }
            else
            {
                var uncle = grandParent.Right;
                if (uncle is not null && uncle.IsRed)
                {
                    uncle.ColorBlack();
                    current.Parent.ColorBlack();
                    grandParent.ColorRed();
                    current = grandParent;
                }
                else
                {
                    if (ReferenceEquals(current, current.Parent.Right))
                    {
                        current = current.Parent;
                        this.RotateLeft(current);
                    }

                    current.Parent.ColorBlack();
                    current.Parent.Parent.ColorRed();
                    this.RotateRight(current.Parent.Parent);
                    break;
                }
            }
        }
#nullable enable

        this.root!.ColorBlack();
        return (node, true);
    }

    #endregion

    #region Validation

    /// <summary>
    /// Checks the red-black tree invariants, node links, key order, duplicate-group lists, and count. O(n); intended for diagnostics.
    /// </summary>
    /// <returns><see langword="true"/> if the internal structure is valid; otherwise, <see langword="false"/>.</returns>
    public bool Validate()
    {
        if (this.root is null)
        {
            return this.count == 0;
        }

        if (!this.root.IsBlack || this.root.Parent is not null)
        {
            return false;
        }

        Node? previous = null;
        var actualCount = 0;
        if (!this.ValidateNode(this.root, ref previous, ref actualCount))
        {
            return false;
        }

        if (actualCount != this.count)
        {
            return false;
        }

        if (!ValidateColors(this.root))
        {
            return false;
        }

        return ValidateBlackHeight(this.root) >= 0;
    }

    private bool ValidateNode(Node? node, ref Node? previous, ref int actualCount)
    {
        if (node is null)
        {
            return true;
        }

        if (node.IsLinkedListNode || node.IsUnused)
        {
            return false;
        }

        if (node.Left is not null && !ReferenceEquals(node.Left.Parent, node))
        {
            return false;
        }

        if (node.Right is not null && !ReferenceEquals(node.Right.Parent, node))
        {
            return false;
        }

        if (!this.ValidateNode(node.Left, ref previous, ref actualCount))
        {
            return false;
        }

        if (previous is not null &&
            this.CompareInTreeOrder(previous.Key, node.Key) >= 0)
        {
            return false;
        }

        previous = node;
        actualCount++;

        // Duplicate-group invariants: a circular list of LinkedList-colored nodes
        // holding the same key, consistently linked in both directions.
        if (!node.IsSingleNode)
        {
            var p = node;
            var q = node.ListNext;
            while (true)
            {
                if (q is null || !ReferenceEquals(q.ListPrevious, p))
                {
                    return false;
                }

                if (ReferenceEquals(q, node))
                {
                    break;
                }

                if (!q.IsLinkedListNode ||
                    this.CompareInTreeOrder(q.Key, node.Key) != 0)
                {
                    return false;
                }

                actualCount++;
                if (actualCount > this.count)
                {
                    return false;
                }

                p = q;
                q = q.ListNext;
            }
        }

        return this.ValidateNode(node.Right, ref previous, ref actualCount);
    }

    private static bool ValidateColors(Node? node)
    {
        if (node is null)
        {
            return true;
        }

        if (node.IsRed &&
            (Node.IsNonNullRed(node.Left) || Node.IsNonNullRed(node.Right)))
        {
            return false;
        }

        return ValidateColors(node.Left) && ValidateColors(node.Right);
    }

    private static int ValidateBlackHeight(Node? node)
    {
        if (node is null)
        {
            return 0;
        }

        var left = ValidateBlackHeight(node.Left);
        var right = ValidateBlackHeight(node.Right);
        if (left < 0 || right < 0 || left != right)
        {
            return -1;
        }

        return left + (node.IsBlack ? 1 : 0);
    }

    #endregion

    #region LowLevel

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Node? GetFirst(Node? node)
    {
        if (node is null)
        {
            return null;
        }

        while (node.Left is not null)
        {
            node = node.Left;
        }

        return node;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Node? GetLastTreeNode(Node? node)
    {
        if (node is null)
        {
            return null;
        }

        while (node.Right is not null)
        {
            node = node.Right;
        }

        return node;
    }

    private static Node? GetNextNode(Node node)
    {
        if (!node.IsSingleNode)
        {
            var next = node.ListNext!;
            if (!node.IsLinkedListNode ||
                next.IsLinkedListNode)
            {
                return next;
            }

            // The last duplicate points back to the tree head.
            node = next;
        }

        return GetNextTreeNode(node);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Node? GetNextTreeNode(Node node)
    {
        if (node.Right is not null)
        {
            node = node.Right;
            while (node.Left is not null)
            {
                node = node.Left;
            }

            return node;
        }

        var current = node;
        var parent = node.Parent;
        while (parent is not null &&
               ReferenceEquals(current, parent.Right))
        {
            current = parent;
            parent = parent.Parent;
        }

        return parent;
    }

    private int CompareInTreeOrder(TKey? x, TKey? y)
    {
        int cmp;
        if (!typeof(TKey).IsValueType &&
            ReferenceEquals(this.comparer, Comparer<TKey>.Default) &&
            x is IComparable<TKey> comparable)
        {
            // Compare like SearchFirstNode: Comparer<TKey>.Default does not use the runtime
            // IComparable<TKey> of keys typed as an interface or base class.
            cmp = y is null ? 1 : comparable.CompareTo(y);
        }
        else
        {
            // Comparer<TKey>.Default orders null first; a custom comparer defines its own null order.
            cmp = this.comparer.Compare(x, y);
        }

        if (!this.IsReversed)
        {
            return cmp;
        }

        return cmp < 0
            ? 1
            : cmp > 0
                ? -1
                : 0;
    }

    // Red-Black tree depth is O(log n), so recursion depth remains small.
    private static void ClearTree(Node? node)
    {
        if (node is null)
        {
            return;
        }

        ClearTree(node.Left);
        ClearTree(node.Right);
        if (!node.IsSingleNode)
        {
            var listNode = node.ListNext!;
            while (!ReferenceEquals(listNode, node))
            {
                var next = listNode.ListNext!;
                listNode.Clear();
                listNode = next;
            }
        }

        node.Clear();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void TransplantNode(Node? node, Node destination)
    {
        var parent = destination.Parent;
        if (parent is null)
        {
            this.root = node;
        }
        else if (ReferenceEquals(destination, parent.Left))
        {
            parent.Left = node;
        }
        else
        {
            parent.Right = node;
        }

        if (node is not null)
        {
            node.Parent = parent;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RotateLeft(Node node)
    {
        var right = node.Right!;
        node.Right = right.Left;
        if (right.Left is not null)
        {
            right.Left.Parent = node;
        }

        var parent = node.Parent;
        right.Parent = parent;
        if (parent is null)
        {
            this.root = right;
        }
        else if (ReferenceEquals(node, parent.Left))
        {
            parent.Left = right;
        }
        else
        {
            parent.Right = right;
        }

        right.Left = node;
        node.Parent = right;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void RotateRight(Node node)
    {
        var left = node.Left!;
        node.Left = left.Right;
        if (left.Right is not null)
        {
            left.Right.Parent = node;
        }

        var parent = node.Parent;
        left.Parent = parent;
        if (parent is null)
        {
            this.root = left;
        }
        else if (ReferenceEquals(node, parent.Right))
        {
            parent.Right = left;
        }
        else
        {
            parent.Left = left;
        }

        left.Right = node;
        node.Parent = left;
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowVersionMismatch()
        => throw new InvalidOperationException(
            "Collection was modified after the enumerator was instantiated.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidEnumeratorState()
        => throw new InvalidOperationException(
            "Enumeration has either not started or has already finished.");

    #endregion
}
