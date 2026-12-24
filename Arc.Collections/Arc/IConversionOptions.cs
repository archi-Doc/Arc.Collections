// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

namespace Arc;

/// <summary>
/// Carries optional settings to the parsers and formatters of <see cref="IStringConvertible{T}"/> and <see cref="IUtf8Convertible{T}"/> types.
/// </summary>
/// <remarks>
/// The library passes an instance through without reading it. Implement this interface only if your own types need settings.
/// </remarks>
public interface IConversionOptions
{
    /// <summary>
    /// Gets the settings object of the specified type.
    /// </summary>
    /// <typeparam name="T">The type of the settings, which identifies them.</typeparam>
    /// <returns>The settings, or <see langword="null"/> if there are none of that type.</returns>
    T? GetOption<T>()
        where T : class;
}
