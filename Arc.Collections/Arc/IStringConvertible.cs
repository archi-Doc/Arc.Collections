// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Diagnostics.CodeAnalysis;

namespace Arc;

/// <summary>
/// Converts a type to and from UTF-16 text through spans. Comparable to <see cref="ISpanParsable{T}"/> and <see cref="ISpanFormattable"/>, but
/// parsing also reports how many characters were read, so that a value can be parsed from the start of a longer text.
/// </summary>
/// <typeparam name="T">The implementing type itself.</typeparam>
/// <remarks>
/// <b>Implement:</b> All four members. <see cref="GetStringLength"/> or <see cref="MaxStringLength"/> must provide a buffer length; the other may
/// return -1.<br/>
/// <b>Use:</b> <see cref="BaseHelper.ConvertToString{T}(T, IConversionOptions?)"/>,
/// <see cref="BaseHelper.ConvertToUtf8{T}(T, IConversionOptions?)"/>, and
/// <see cref="BaseHelper.TryParseFromEnvironmentVariable{T}(string, out T, IConversionOptions?)"/> accept any implementing type.
/// </remarks>
/// <example>
/// <code>
/// public readonly record struct Port(ushort Value) : IStringConvertible&lt;Port&gt;
/// {
///     public static int MaxStringLength =&gt; 5;
///
///     public int GetStringLength() =&gt; BaseHelper.CountDecimalChars((uint)this.Value);
///
///     public bool TryFormat(Span&lt;char&gt; destination, out int charsWritten, IConversionOptions? conversionOptions = default)
///         =&gt; this.Value.TryFormat(destination, out charsWritten);
///
///     public static bool TryParse(ReadOnlySpan&lt;char&gt; source, out Port result, out int charsRead, IConversionOptions? conversionOptions = default)
///     {
///         var length = source.IndexOfAnyExceptInRange('0', '9');
///         charsRead = length &lt; 0 ? source.Length : length;
///         var parsed = ushort.TryParse(source[..charsRead], out var value);
///         result = new(value);
///         return parsed;
///     }
/// }
///
/// // new Port(8080).ConvertToString() returns "8080".
/// </code>
/// </example>
public interface IStringConvertible<T>
    where T : IStringConvertible<T>
{
    /// <summary>
    /// Parses a value from the start of the text.
    /// </summary>
    /// <param name="source">The text to parse.</param>
    /// <param name="result">The parsed value when the method returns <see langword="true"/>.</param>
    /// <param name="charsRead">The number of characters read from <paramref name="source"/>. The caller decides whether the characters after them are
    /// allowed.</param>
    /// <param name="conversionOptions">Settings for the parser, or <see langword="null"/> for the default behavior.</param>
    /// <returns><see langword="true"/> if a value was parsed; otherwise, <see langword="false"/>.</returns>
    [Leash.Exempt("The public parsing contract returns both the parsed value and consumed character count through out parameters; preserve compatibility and direct result passing.")]
    static abstract bool TryParse(ReadOnlySpan<char> source, [MaybeNullWhen(false)] out T? result, out int charsRead, IConversionOptions? conversionOptions = default);

    /// <summary>
    /// Gets the maximum formatted length of any value, or -1 if there is no maximum.
    /// </summary>
    /// <value>The maximum number of characters, or -1.</value>
    static abstract int MaxStringLength { get; }

    /// <summary>
    /// Gets a buffer length that is sufficient to format this value without conversion options, or -1 if it is not known in advance.
    /// </summary>
    /// <returns>The number of characters, or -1.</returns>
    int GetStringLength();

    /// <summary>
    /// Writes this value to a span as text.
    /// </summary>
    /// <param name="destination">The buffer to write to. Its length is usually <see cref="GetStringLength"/> or
    /// <see cref="MaxStringLength"/>.</param>
    /// <param name="charsWritten">The number of characters written.</param>
    /// <param name="conversionOptions">Settings for the formatter, or <see langword="null"/> for the default behavior.</param>
    /// <returns><see langword="true"/> if the value was written; <see langword="false"/> if it cannot be written, for example because the buffer is
    /// too short.</returns>
    bool TryFormat(Span<char> destination, out int charsWritten, IConversionOptions? conversionOptions = default);
}
