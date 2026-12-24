// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

/// <summary>
/// A cached object that represents an integer tag from 0 to 255, for storing a small number in an <c>object</c> field without boxing.
/// </summary>
/// <remarks>
/// Each tag has exactly one instance, so instances can be compared by reference. All members are thread-safe.
/// </remarks>
/// <example>
/// <code>
/// object field = TagObject.FromTag(3); // No allocation.
/// Console.WriteLine(TagObject.ToTag(field)); // 3
/// Console.WriteLine(TagObject.ToTag("other") == TagObject.InvalidTag); // True
/// </code>
/// </example>
public sealed class TagObject
{
    /// <summary>
    /// The number of tags. Valid tags are 0 to <c>TagCount - 1</c>.
    /// </summary>
    public const int TagCount = 256;

    /// <summary>
    /// The value <see cref="ToTag(object?)"/> returns for an object that is not a <see cref="TagObject"/>.
    /// </summary>
    public const int InvalidTag = -1;

    private static readonly TagObject[] TagObjects;

    static TagObject()
    {
        TagObjects = new TagObject[TagCount];
        for (var i = 0; i < TagCount; i++)
        {
            TagObjects[i] = new(i);
        }
    }

    /// <summary>
    /// Gets the shared object for the specified tag.
    /// </summary>
    /// <param name="tag">The tag, from 0 to 255.</param>
    /// <returns>The same instance for every call with the same tag.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="tag"/> is negative or not less than <see cref="TagCount"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static TagObject FromTag(int tag)
        => TagObjects[tag];

    /// <summary>
    /// Gets the tag of an object created by <see cref="FromTag(int)"/>.
    /// </summary>
    /// <param name="obj">The object to inspect, which may be <see langword="null"/>.</param>
    /// <returns>The tag, or <see cref="InvalidTag"/> if <paramref name="obj"/> is not a <see cref="TagObject"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ToTag(object? obj)
        => obj is TagObject tagObject ? tagObject.Tag : InvalidTag;

    /// <summary>
    /// Gets the tag of this object.
    /// </summary>
    public int Tag { get; }

    private TagObject(int tag)
    {
        this.Tag = tag;
    }
}
