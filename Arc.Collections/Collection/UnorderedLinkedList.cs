// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
#pragma warning disable SA1401
#pragma warning disable SA1611 // Element parameters should be documented
#pragma warning disable SA1615 // Element return value should be documented
#pragma warning disable SA1642 // Constructor summary documentation should begin with standard text

namespace Arc.Collections;

/// <summary>
/// A doubly linked list whose nodes can be moved, removed, and added again without allocation. Comparable to <see cref="LinkedList{T}"/>.
/// </summary>
/// <typeparam name="T">The type of elements in the list.</typeparam>
/// <remarks>
/// <b>Use when:</b> Elements are inserted, removed, or moved at known positions, for example in an LRU list. Unlike <see cref="LinkedList{T}"/>, it
/// has <see cref="MoveToFirst(Node)"/> and <see cref="MoveToLast(Node)"/>.<br/>
/// <b>Nodes:</b> <c>AddFirst</c>, <c>AddLast</c>, <c>AddBefore</c>, and <c>AddAfter</c> return the new <see cref="Node"/>, or accept a detached one.
/// Removing a node detaches it (<see cref="Node.List"/> becomes <see langword="null"/>, and the value is kept); add it again to avoid an allocation.
/// Unlike the nodes of the tree collections, ownership is checked: passing a node of another list, or adding a node that is still in a list, throws
/// <see cref="InvalidOperationException"/>.<br/>
/// <b>Duplicates and nulls:</b> Both are allowed. Searches are linear and use <see cref="EqualityComparer{T}.Default"/>.<br/>
/// <b>Complexity:</b> Operations given a node are O(1); operations given a value are O(n).<br/>
/// <b>Enumeration:</b> From first to last. Structural changes (adding, removing, or moving nodes, and clearing the list) make enumerators throw
/// <see cref="InvalidOperationException"/>; changing a value through <see cref="Node.ValueRef"/> or <see cref="Node.UnsafeChangeValue"/> does
/// not.<br/>
/// <b>Thread safety:</b> Concurrent reads are safe while no thread writes; otherwise, synchronize all access.
/// </remarks>
/// <example>
/// <code>
/// var list = new UnorderedLinkedList&lt;string&gt;();
/// var a = list.AddLast("a");
/// list.AddLast("b");
/// list.MoveToLast(a);
/// Console.WriteLine(string.Join(", ", list)); // b, a
///
/// list.Remove(a); // Detaches the node.
/// list.AddFirst(a); // Adds the same node again.
/// Console.WriteLine(string.Join(", ", list)); // a, b
/// </code>
/// </example>
public class UnorderedLinkedList<T> : ICollection<T>, IReadOnlyCollection<T>, ICollection
{
    /// <summary>
    /// A node of an <see cref="UnorderedLinkedList{T}"/>. Nodes are created by the list and cannot be constructed directly.
    /// </summary>
    public sealed class Node
    {
        internal UnorderedLinkedList<T>? list;
        internal Node? previous;
        internal Node? next;
        internal T value;

        internal Node(UnorderedLinkedList<T> list, T value)
        {
            this.list = list;
            this.value = value;
        }

        /// <summary>
        /// Gets the list that contains this node, or <see langword="null"/> if the node is detached and can be added to a list.
        /// </summary>
        public UnorderedLinkedList<T>? List => this.list;

        /// <summary>
        /// Gets the previous node, or <see langword="null"/> if this node is the first node or is detached.
        /// </summary>
        public Node? Previous
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var list = this.list;
                return list is null || ReferenceEquals(this, list.head)
                    ? null
                    : this.previous;
            }
        }

        /// <summary>
        /// Gets the next node, or <see langword="null"/> if this node is the last node or is detached.
        /// </summary>
        public Node? Next
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var list = this.list;
                var next = this.next;
                return list is null || ReferenceEquals(next, list.head)
                    ? null
                    : next;
            }
        }

        /// <summary>
        /// Gets the value contained in the node.
        /// </summary>
        public T Value => this.value;

        /// <summary>
        /// Gets a writable reference to the value contained in the node. Writing to it does not invalidate enumerators.
        /// </summary>
        public ref T ValueRef => ref this.value;

        /// <summary>
        /// Changes the value contained in the node. This does not invalidate enumerators.
        /// </summary>
        /// <param name="value">The new value.</param>
        public void UnsafeChangeValue(T value) => this.value = value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Clear()
        {
            this.list = null;
            this.previous = null;
            this.next = null;
        }
    }

    /// <summary>
    /// The first node of the doubly linked circular list, or <see langword="null"/> if empty.
    /// </summary>
    protected Node? head; // Doubly linked circular list.

    /// <summary>
    /// The number of nodes in the list.
    /// </summary>
    protected int size;

    /// <summary>
    /// The modification counter used to invalidate enumerators.
    /// </summary>
    protected int version;

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedLinkedList{T}"/> class that is empty.
    /// </summary>
    public UnorderedLinkedList()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UnorderedLinkedList{T}"/> class with the elements of a sequence, in the same order.
    /// </summary>
    /// <param name="collection">The elements to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> is <see langword="null"/>.</exception>
    public UnorderedLinkedList(IEnumerable<T> collection)
    {
        ArgumentNullException.ThrowIfNull(collection);

        // Build the chain locally and close the circle once, instead of paying the
        // insert-before-head bookkeeping (head lookup, version increment) per element.
        Node? first = null;
        Node? last = null;
        var count = 0;
        foreach (var x in collection)
        {
            var node = new Node(this, x);
            if (last is null)
            {
                first = node;
            }
            else
            {
                last.next = node;
                node.previous = last;
            }

            last = node;
            count++;
        }

        if (first is not null)
        {
            first.previous = last;
            last!.next = first;
            this.head = first;
            this.size = count;
        }
    }

    /// <summary>
    /// Gets the first node, or <see langword="null"/> if the list is empty.
    /// </summary>
    public Node? First => this.head;

    /// <summary>
    /// Gets the last node, or <see langword="null"/> if the list is empty.
    /// </summary>
    public Node? Last => this.head?.previous;

    #region ICollection

    /// <summary>
    /// Gets the number of elements in the list.
    /// </summary>
    public int Count => this.size;

    /// <summary>
    /// Gets a value indicating whether the collection is read-only. Always <see langword="false"/>.
    /// </summary>
    public bool IsReadOnly => false;

    /// <summary>
    /// Gets a value indicating whether access to the list is synchronized. Always <see langword="false"/>.
    /// </summary>
    public bool IsSynchronized => false;

    object ICollection.SyncRoot => this;

    void ICollection<T>.Add(T value) => this.AddLast(value);

    /// <summary>
    /// Removes all elements from the list. Every node is detached and can be reused.
    /// <br/>O(n) operation.
    /// </summary>
    public void Clear()
    {
        var head = this.head;
        if (head is not null)
        {
            var node = head;
            do
            {
                var next = node.next!;
                node.Clear();
                node = next;
            }
            while (!ReferenceEquals(node, head));

            this.head = null;
            this.size = 0;
        }

        this.version++;
    }

    /// <summary>
    /// Determines whether an element is in the list.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate in the list.</param>
    /// <returns><see langword="true"/> if the value is found; otherwise, <see langword="false"/>.</returns>
    public bool Contains(T value) => this.Find(value) is not null;

    /// <summary>
    /// Copies the elements of the list to an array, starting at the specified index.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <param name="arrayIndex">The zero-based destination index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="arrayIndex"/> is negative or greater than the array length.</exception>
    /// <exception cref="ArgumentException">The destination array is too small.</exception>
    public void CopyTo(T[] array, int arrayIndex)
    {
        ArgumentNullException.ThrowIfNull(array);
        if ((uint)arrayIndex > (uint)array.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(arrayIndex));
        }

        if (array.Length - arrayIndex < this.size)
        {
            throw new ArgumentException("The destination array is too small.", nameof(array));
        }

        var node = this.head;
        var end = arrayIndex + this.size;
        while (arrayIndex < end)
        {
            array[arrayIndex++] = node!.value;
            node = node.next;
        }
    }

    /// <summary>
    /// Copies the elements of the list to the start of an array.
    /// </summary>
    /// <param name="array">The destination array.</param>
    /// <exception cref="ArgumentNullException"><paramref name="array"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The destination array is too small.</exception>
    public void CopyTo(T[] array) => this.CopyTo(array, 0);

    void ICollection.CopyTo(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (array.Rank != 1)
        {
            throw new ArgumentException("The array must be one-dimensional.", nameof(array));
        }

        if (array.GetLowerBound(0) != 0)
        {
            throw new ArgumentException("The array must have a zero lower bound.", nameof(array));
        }

        if ((uint)index > (uint)array.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        if (array.Length - index < this.size)
        {
            throw new ArgumentException("The destination array is too small.", nameof(array));
        }

        try
        {
            if (array is T[] tarray)
            {
                this.CopyTo(tarray, index);
                return;
            }

            if (array is not object?[] objects)
            {
                throw new ArgumentException("Invalid array type.", nameof(array));
            }

            var node = this.head;
            var end = index + this.size;
            while (index < end)
            {
                objects[index++] = node!.value;
                node = node.next;
            }
        }
        catch (ArrayTypeMismatchException)
        {
            throw new ArgumentException("Invalid array type.", nameof(array));
        }
    }

    /// <summary>
    /// Removes the first element equal to the specified value, using <see cref="EqualityComparer{T}.Default"/>. O(n).
    /// </summary>
    /// <param name="value">The value to remove.</param>
    /// <returns><see langword="true"/> if an element was removed; otherwise, <see langword="false"/>.</returns>
    public bool Remove(T value)
    {
        var node = this.Find(value);
        if (node is null)
        {
            return false;
        }

        this.InternalRemoveNode(node);
        return true;
    }

    #endregion

    #region Enumerator

    /// <summary>
    /// Returns a struct enumerator over the values from first to last, for use by <c>foreach</c>.
    /// </summary>
    /// <returns>An enumerator positioned before the first element.</returns>
    /// <remarks>
    /// To visit nodes instead of values, start at <see cref="First"/> and follow <see cref="Node.Next"/>.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Enumerator GetEnumerator() => new(this);

    IEnumerator<T> IEnumerable<T>.GetEnumerator() => new Enumerator(this);

    IEnumerator IEnumerable.GetEnumerator() => new Enumerator(this);

    /// <summary>
    /// Enumerates the elements of an <see cref="UnorderedLinkedList{T}"/>.
    /// </summary>
    public struct Enumerator : IEnumerator<T>
    {
        private readonly UnorderedLinkedList<T> list;
        private readonly Node? head; // Cached: saves a dependent memory load per MoveNext; a stale value is unreachable because the version check fires first.
        private readonly int version;
        private Node? nextNode;
        private Node? currentNode;

        internal Enumerator(UnorderedLinkedList<T> list)
        {
            this.list = list;
            this.head = list.head;
            this.version = list.version;
            this.nextNode = this.head;
            this.currentNode = null;
        }

        /// <summary>
        /// Gets the element at the current position of the enumerator.
        /// </summary>
        /// <exception cref="InvalidOperationException">
        /// <see cref="MoveNext"/> has not been called, or it has returned <see langword="false"/>.
        /// </exception>
        public T Current
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                var node = this.currentNode;
                if (node is null)
                {
                    ThrowInvalidEnumeratorState();
                }

                return node.value;
            }
        }

        object? IEnumerator.Current => this.Current;

        /// <summary>
        /// Advances the enumerator to the next element.
        /// </summary>
        /// <returns><see langword="true"/> if the enumerator was advanced; otherwise, <see langword="false"/>.</returns>
        /// <exception cref="InvalidOperationException">The list was modified after the enumerator was created.</exception>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            if (this.version != this.list.version)
            {
                ThrowVersionMismatch();
            }

            var node = this.nextNode;
            if (node is null)
            {
                this.currentNode = null;
                return false;
            }

            this.currentNode = node;
            var next = node.next;
            this.nextNode = ReferenceEquals(next, this.head)
                ? null
                : next;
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
            if (this.version != this.list.version)
            {
                ThrowVersionMismatch();
            }

            this.nextNode = this.head;
            this.currentNode = null;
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
    }

    #endregion

    #region LinkedList

    /// <summary>
    /// Finds the first node containing the specified value.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns>The first matching node, or <see langword="null"/> if not found.</returns>
    public Node? Find(T value)
    {
        var head = this.head;
        if (head is null)
        {
            return null;
        }

        var node = head;
        if (value is not null)
        {
            // Looked up once: for reference types, shared generic code would repeat the lookup for every node.
            var comparer = EqualityComparer<T>.Default;
            do
            {
                if (comparer.Equals(node.value, value))
                {
                    return node;
                }

                node = node.next!;
            }
            while (!ReferenceEquals(node, head));
        }
        else
        {
            do
            {
                if (node.value is null)
                {
                    return node;
                }

                node = node.next!;
            }
            while (!ReferenceEquals(node, head));
        }

        return null;
    }

    /// <summary>
    /// Finds the last node containing the specified value.
    /// <br/>O(n) operation.
    /// </summary>
    /// <param name="value">The value to locate.</param>
    /// <returns>The last matching node, or <see langword="null"/> if not found.</returns>
    public Node? FindLast(T value)
    {
        var head = this.head;
        if (head is null)
        {
            return null;
        }

        var last = head.previous!;
        var node = last;
        if (value is not null)
        {
            var comparer = EqualityComparer<T>.Default;
            do
            {
                if (comparer.Equals(node.value, value))
                {
                    return node;
                }

                node = node.previous!;
            }
            while (!ReferenceEquals(node, last));
        }
        else
        {
            do
            {
                if (node.value is null)
                {
                    return node;
                }

                node = node.previous!;
            }
            while (!ReferenceEquals(node, last));
        }

        return null;
    }

    /// <summary>
    /// Adds a new value after the specified node.
    /// </summary>
    /// <param name="node">The node in this list after which to insert.</param>
    /// <param name="value">The value.</param>
    /// <returns>The new node.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> does not belong to this list.</exception>
    public Node AddAfter(Node node, T value)
    {
        this.ValidateNode(node);
        var result = new Node(this, value);
        this.InternalInsertNodeBefore(node.next!, result);
        return result;
    }

    /// <summary>
    /// Adds a detached node after an existing node.
    /// </summary>
    /// <param name="node">The node in this list after which to insert.</param>
    /// <param name="newNode">The detached node to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> or <paramref name="newNode"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="node"/> does not belong to this list, or <paramref name="newNode"/> already belongs to a list.
    /// </exception>
    public void AddAfter(Node node, Node newNode)
    {
        this.ValidateNode(node);
        this.ValidateNewNode(newNode);
        this.InternalInsertNodeBefore(node.next!, newNode);
        newNode.list = this;
    }

    /// <summary>
    /// Adds a new value before the specified node.
    /// </summary>
    /// <param name="node">The node in this list before which to insert.</param>
    /// <param name="value">The value.</param>
    /// <returns>The new node.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> does not belong to this list.</exception>
    public Node AddBefore(Node node, T value)
    {
        this.ValidateNode(node);
        var result = new Node(this, value);
        this.InternalInsertNodeBefore(node, result);
        if (ReferenceEquals(node, this.head))
        {
            this.head = result;
        }

        return result;
    }

    /// <summary>
    /// Adds a detached node before an existing node.
    /// </summary>
    /// <param name="node">The node in this list before which to insert.</param>
    /// <param name="newNode">The detached node to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> or <paramref name="newNode"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="node"/> does not belong to this list, or <paramref name="newNode"/> already belongs to a list.
    /// </exception>
    public void AddBefore(Node node, Node newNode)
    {
        this.ValidateNode(node);
        this.ValidateNewNode(newNode);
        this.InternalInsertNodeBefore(node, newNode);
        newNode.list = this;
        if (ReferenceEquals(node, this.head))
        {
            this.head = newNode;
        }
    }

    /// <summary>
    /// Adds a value at the start of the list.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The new node.</returns>
    public Node AddFirst(T value)
    {
        var result = new Node(this, value);
        var head = this.head;
        if (head is null)
        {
            this.InternalInsertNodeToEmptyList(result);
        }
        else
        {
            this.InternalInsertNodeBefore(head, result);
            this.head = result;
        }

        return result;
    }

    /// <summary>
    /// Adds a detached node at the start of the list.
    /// </summary>
    /// <param name="node">The detached node to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> already belongs to a list.</exception>
    public void AddFirst(Node node)
    {
        this.ValidateNewNode(node);
        var head = this.head;
        if (head is null)
        {
            this.InternalInsertNodeToEmptyList(node);
        }
        else
        {
            this.InternalInsertNodeBefore(head, node);
            this.head = node;
        }

        node.list = this;
    }

    /// <summary>
    /// Adds a value at the end of the list.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>The new node.</returns>
    public Node AddLast(T value)
    {
        var result = new Node(this, value);
        var head = this.head;
        if (head is null)
        {
            this.InternalInsertNodeToEmptyList(result);
        }
        else
        {
            this.InternalInsertNodeBefore(head, result);
        }

        return result;
    }

    /// <summary>
    /// Adds a detached node at the end of the list.
    /// </summary>
    /// <param name="node">The detached node to add.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> already belongs to a list.</exception>
    public void AddLast(Node node)
    {
        this.ValidateNewNode(node);
        var head = this.head;
        if (head is null)
        {
            this.InternalInsertNodeToEmptyList(node);
        }
        else
        {
            this.InternalInsertNodeBefore(head, node);
        }

        node.list = this;
    }

    /// <summary>
    /// Removes the specified node. O(1). The node is detached, keeps its value, and can be added to a list again.
    /// </summary>
    /// <param name="node">A node of this list.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> does not belong to this list.</exception>
    public void Remove(Node node)
    {
        this.ValidateNode(node);
        this.InternalRemoveNode(node);
    }

    /// <summary>
    /// Moves the specified node to the start of the list. Does nothing if it is already the first node.
    /// </summary>
    /// <param name="node">The node in this list to move.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> does not belong to this list.</exception>
    public void MoveToFirst(Node node)
    {
        this.ValidateNode(node);
        var head = this.head!;
        if (ReferenceEquals(node, head))
        {
            return;
        }

        if (ReferenceEquals(node, head.previous))
        {// The list is circular, so moving the last node to the start only rotates the head.
            this.head = node;
            this.version++;
            return;
        }

        node.next!.previous = node.previous;
        node.previous!.next = node.next;
        node.next = head;
        node.previous = head.previous;
        head.previous!.next = node;
        head.previous = node;
        this.head = node;
        this.version++;
    }

    /// <summary>
    /// Moves the specified node to the end of the list. Does nothing if it is already the last node.
    /// </summary>
    /// <param name="node">The node in this list to move.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="node"/> does not belong to this list.</exception>
    public void MoveToLast(Node node)
    {
        this.ValidateNode(node);
        var head = this.head!;
        if (ReferenceEquals(node, head.previous))
        {
            return;
        }

        if (ReferenceEquals(node, head))
        {// The list is circular, so moving the first node to the end only rotates the head.
            this.head = node.next;
            this.version++;
            return;
        }

        node.next!.previous = node.previous;
        node.previous!.next = node.next;
        node.next = head;
        node.previous = head.previous;
        head.previous!.next = node;
        head.previous = node;
        this.version++;
    }

    /// <summary>
    /// Removes the node at the start of the list.
    /// </summary>
    /// <exception cref="InvalidOperationException">The list is empty.</exception>
    public void RemoveFirst()
    {
        var head = this.head;
        if (head is null)
        {
            ThrowEmptyList();
        }

        this.InternalRemoveNode(head);
    }

    /// <summary>
    /// Removes the node at the end of the list.
    /// </summary>
    /// <exception cref="InvalidOperationException">The list is empty.</exception>
    public void RemoveLast()
    {
        var head = this.head;
        if (head is null)
        {
            ThrowEmptyList();
        }

        this.InternalRemoveNode(head.previous!);
    }

    internal void InternalInsertNodeToEmptyList(Node newNode)
    {
        Debug.Assert(
            this.head is null && this.size == 0,
            "LinkedList must be empty when this method is called.");
        newNode.next = newNode;
        newNode.previous = newNode;
        this.head = newNode;
        this.size++;
        this.version++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void InternalInsertNodeBefore(Node node, Node newNode)
    {
        newNode.next = node;
        newNode.previous = node.previous;
        node.previous!.next = newNode;
        node.previous = newNode;
        this.size++;
        this.version++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void InternalRemoveNode(Node node)
    {
        Debug.Assert(
            ReferenceEquals(node.list, this),
            "Deleting a node from another list.");
        Debug.Assert(
            this.head is not null,
            "This method must not be called on an empty list.");
        if (ReferenceEquals(node.next, node))
        {
            Debug.Assert(
                this.size == 1 && ReferenceEquals(this.head, node),
                "A self-referencing node must be the only node in the list.");
            this.head = null;
        }
        else
        {
            node.next!.previous = node.previous;
            node.previous!.next = node.next;
            if (ReferenceEquals(this.head, node))
            {
                this.head = node.next;
            }
        }

        node.Clear();
        this.size--;
        this.version++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ValidateNewNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node.list is not null)
        {
            ThrowNodeAlreadyBelongsToList();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void ValidateNode(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (!ReferenceEquals(node.list, this))
        {
            ThrowNodeDoesNotBelongToList();
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowEmptyList()
        => throw new InvalidOperationException("The LinkedList is empty.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNodeAlreadyBelongsToList()
        => throw new InvalidOperationException(
            "The LinkedList node already belongs to a LinkedList.");

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNodeDoesNotBelongToList()
        => throw new InvalidOperationException(
            "The LinkedList node does not belong to the current LinkedList.");

    #endregion
}
