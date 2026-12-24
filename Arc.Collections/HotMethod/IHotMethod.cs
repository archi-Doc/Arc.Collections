// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;

namespace Arc.Collections.HotMethod;

/// <summary>
/// The non-generic base of <see cref="IHotMethod{T}"/>. It has no members.
/// </summary>
public interface IHotMethod
{
}

/// <summary>
/// Binary searches over sorted spans, specialized for one element type. Get an instance from
/// <see cref="HotMethodResolver.Get{T}(System.Collections.Generic.IComparer{T})"/>.
/// </summary>
/// <typeparam name="T">The element type.</typeparam>
/// <remarks>
/// The span must be sorted in the ascending order of <see cref="System.Collections.Generic.Comparer{T}.Default"/>, in which NaN precedes all other
/// numbers. Otherwise, the result is unspecified.
/// </remarks>
public interface IHotMethod<T> : IHotMethod
{
    /// <summary>
    /// Finds the first element that is greater than or equal to a value.
    /// </summary>
    /// <param name="span">The sorted span to search.</param>
    /// <param name="value">The value to search for.</param>
    /// <returns>The index of the element, or the length of <paramref name="span"/> if every element is less than <paramref name="value"/>. This is
    /// also the index at which <paramref name="value"/> can be inserted before equal elements.</returns>
    int LowerBound(ReadOnlySpan<T> span, T value);

    /// <summary>
    /// Finds the first element that is greater than a value.
    /// </summary>
    /// <param name="span">The sorted span to search.</param>
    /// <param name="value">The value to search for.</param>
    /// <returns>The index of the element, or the length of <paramref name="span"/> if no element is greater than <paramref name="value"/>. This is
    /// also the index at which <paramref name="value"/> can be inserted after equal elements.</returns>
    int UpperBoundExclusive(ReadOnlySpan<T> span, T value);
}
