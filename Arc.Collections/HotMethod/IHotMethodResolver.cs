// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Arc.Collections.HotMethod;

/// <summary>
/// The interface of the built-in resolver behind <see cref="HotMethodResolver"/>. There is no need to implement or call it: the library does not
/// accept custom resolvers.
/// </summary>
public interface IHotMethodResolver
{
    /// <summary>
    /// Gets the specialized span search for <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <returns>The specialized implementation, or <see langword="null"/> if this resolver has none for <typeparamref name="T"/>.</returns>
    IHotMethod<T>? GetHotMethod<T>();

    /// <summary>
    /// Gets the specialized tree search for keys of type <typeparamref name="TKey"/>.
    /// </summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <returns>The specialized implementation, or <see langword="null"/> if this resolver has none for <typeparamref name="TKey"/>.</returns>
    IHotTreeMethod<TKey, TValue>? GetHotTreeMethod<TKey, TValue>();
}

/// <summary>
/// Provides the specialized searches that the ordered collections use for primitive types with the default comparer. The collections select them
/// automatically; call this class only to search your own sorted spans.
/// </summary>
/// <remarks>
/// <b>Supported types:</b> <see cref="byte"/>, <see cref="sbyte"/>, <see cref="ushort"/>, <see cref="short"/>, <see cref="uint"/>, <see cref="int"/>,
/// <see cref="ulong"/>, <see cref="long"/>, <see cref="UInt128"/>, <see cref="Int128"/>, <see cref="float"/>, <see cref="double"/>, and
/// <see cref="DateTime"/>. For other types or comparers, the methods return <see langword="null"/>.<br/>
/// <b>Thread safety:</b> The returned objects are stateless, cached, and thread-safe.
/// </remarks>
/// <example>
/// <code>
/// int[] sorted = [10, 20, 20, 30];
/// IHotMethod&lt;int&gt;? method = HotMethodResolver.Get&lt;int&gt;(Comparer&lt;int&gt;.Default);
/// Console.WriteLine(method!.LowerBound(sorted, 20)); // 1
/// Console.WriteLine(method.UpperBoundExclusive(sorted, 20)); // 3
/// </code>
/// </example>
public static class HotMethodResolver
{
    /// <summary>
    /// Gets the specialized <see cref="IHotMethod{T}"/> for <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="comparer">The comparer in use. A specialized implementation is returned only for <see cref="Comparer{T}.Default"/>.</param>
    /// <returns>The specialized implementation, or <see langword="null"/> if none is available.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IHotMethod<T>? Get<T>(IComparer<T> comparer)
    {
        IHotMethod<T>? method = null;

        if (comparer == Comparer<T>.Default)
        {
            method = PrimitiveResolver.Instance.GetHotMethod<T>();
        }

        return method;
    }

    /// <summary>
    /// Gets the specialized <see cref="IHotTreeMethod{TKey, TValue}"/> for <typeparamref name="TKey"/>.
    /// </summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="comparer">The comparer in use. A specialized implementation is returned only for <see cref="Comparer{T}.Default"/>.</param>
    /// <returns>The specialized implementation, or <see langword="null"/> if none is available.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IHotTreeMethod<TKey, TValue>? Get<TKey, TValue>(IComparer<TKey> comparer)
    {
        IHotTreeMethod<TKey, TValue>? method = null;

        if (comparer == Comparer<TKey>.Default)
        {
            method = PrimitiveResolver.Instance.GetHotTreeMethod<TKey, TValue>();
        }

        return method;
    }

    /// <summary>
    /// Gets the specialized <see cref="IHotTreeMethod{TKey, TValue}"/> for <typeparamref name="TKey"/>,
    /// the same instance that <see cref="Get{TKey, TValue}(IComparer{TKey})"/> returns for the default comparer.
    /// </summary>
    /// <typeparam name="TKey">The key type.</typeparam>
    /// <typeparam name="TValue">The value type.</typeparam>
    /// <param name="comparer">The equality comparer in use. A specialized implementation is returned only for <see cref="EqualityComparer{T}.Default"/>.</param>
    /// <returns>The specialized implementation, or <see langword="null"/> if none is available.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IHotTreeMethod<TKey, TValue>? Get<TKey, TValue>(IEqualityComparer<TKey> comparer)
    {
        IHotTreeMethod<TKey, TValue>? method = null;

        if (comparer == EqualityComparer<TKey>.Default)
        {
            method = PrimitiveResolver.Instance.GetHotTreeMethod<TKey, TValue>();
        }

        return method;
    }
}
