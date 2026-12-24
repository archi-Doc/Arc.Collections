// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;

namespace Arc;

/// <summary>
/// Converts a type to and from UTF-8 text through spans. Comparable to <see cref="IUtf8SpanParsable{T}"/> and <see cref="IUtf8SpanFormattable"/>, but
/// parsing also reports how many bytes were read, so that a value can be parsed from the start of a longer text.
/// </summary>
/// <typeparam name="T">The implementing type itself.</typeparam>
/// <remarks>
/// Implement all four members. <see cref="GetUtf8Length"/> or <see cref="MaxUtf8Length"/> must provide a buffer length; the other may return -1.
/// <see cref="IStringConvertible{T}"/> is the UTF-16 counterpart and has an example. The library only defines this interface and does not call it.
/// </remarks>
public interface IUtf8Convertible<T>
    where T : IUtf8Convertible<T>
{
    /// <summary>
    /// Parses a value from the start of the text.
    /// </summary>
    /// <param name="source">The UTF-8 text to parse.</param>
    /// <param name="result">The parsed value when the method returns <see langword="true"/>.</param>
    /// <param name="bytesRead">The number of bytes read from <paramref name="source"/>. The caller decides whether the bytes after them are
    /// allowed.</param>
    /// <param name="conversionOptions">Settings for the parser, or <see langword="null"/> for the default behavior.</param>
    /// <returns><see langword="true"/> if a value was parsed; otherwise, <see langword="false"/>.</returns>
    [Leash.Exempt("The public parsing contract returns both the parsed value and consumed byte count through out parameters; preserve compatibility and direct result passing.")]
    static abstract bool TryParse(ReadOnlySpan<byte> source, [MaybeNullWhen(false)] out T? result, out int bytesRead, IConversionOptions? conversionOptions = default);

    /// <summary>
    /// Gets the maximum formatted length of any value, or -1 if there is no maximum.
    /// </summary>
    /// <value>The maximum number of bytes, or -1.</value>
    static abstract int MaxUtf8Length { get; }

    /// <summary>
    /// Gets a buffer length that is sufficient to format this value without conversion options, or -1 if it is not known in advance.
    /// </summary>
    /// <returns>The number of bytes, or -1.</returns>
    int GetUtf8Length();

    /// <summary>
    /// Writes this value to a span as UTF-8 text.
    /// </summary>
    /// <param name="destination">The buffer to write to. Its length is usually <see cref="GetUtf8Length"/> or <see cref="MaxUtf8Length"/>.</param>
    /// <param name="bytesWritten">The number of bytes written.</param>
    /// <param name="conversionOptions">Settings for the formatter, or <see langword="null"/> for the default behavior.</param>
    /// <returns><see langword="true"/> if the value was written; <see langword="false"/> if it cannot be written, for example because the buffer is
    /// too short.</returns>
    bool TryFormat(Span<byte> destination, out int bytesWritten, IConversionOptions? conversionOptions = default);
}
