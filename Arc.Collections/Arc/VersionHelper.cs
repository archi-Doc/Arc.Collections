// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Reflection;

namespace Arc;

/// <summary>
/// Provides the version of the running application, or of another loaded assembly, as numbers and as text.
/// </summary>
/// <remarks>
/// The version of the entry assembly is read on first use; it is 0.0.0 if there is no entry assembly. To use another assembly, call
/// <see cref="SetAssembly(string)"/> during startup, because updates are not synchronized with readers.
/// </remarks>
/// <example>
/// <code>
/// Console.WriteLine(VersionHelper.VersionString); // For example 1.2.3
/// VersionHelper.SetAssembly("Arc.Collections"); // Now the version of this library.
/// </code>
/// </example>
public static class VersionHelper
{
    static VersionHelper()
    {
        var assembly = Assembly.GetEntryAssembly();
        if (assembly is not null)
        {
            Update(assembly);
        }
    }

    /// <summary>
    /// Switches to the version of the first loaded assembly whose simple name contains the specified text.
    /// </summary>
    /// <param name="partialAssemblyName">The text to find in the assembly name. The comparison is ordinal and case-sensitive.</param>
    /// <exception cref="ArgumentNullException"><paramref name="partialAssemblyName"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// The version does not change if no loaded assembly matches. An assembly that is referenced but not used yet may not be loaded.
    /// </remarks>
    public static void SetAssembly(string partialAssemblyName)
    {
        ArgumentNullException.ThrowIfNull(partialAssemblyName);

        foreach (var x in AppDomain.CurrentDomain.GetAssemblies())
        {
            // Assembly.GetName() is used instead of ManifestModule.Name, since the latter is not available in single-file/Native AOT apps.
            if (x.GetName().Name?.Contains(partialAssemblyName, StringComparison.Ordinal) == true)
            {
                Update(x);
                break;
            }
        }
    }

    private static void Update(Assembly assembly)
    {
        var version = assembly.GetName().Version;
        if (version is not null)
        {
            MajorVersion = version.Major;
            MinorVersion = version.Minor;
            BuildVersion = version.Build;
        }

        VersionString = $"{MajorVersion}.{MinorVersion}.{BuildVersion}";
        EncodedVersion = (MajorVersion << 24) + (MinorVersion << 16) + (BuildVersion << 8);
    }

    /// <summary>
    /// Gets the version string in the format "Major.Minor.Build".
    /// </summary>
    public static string VersionString { get; private set; } = "0.0.0";

    /// <summary>
    /// Gets the major version number.
    /// </summary>
    public static int MajorVersion { get; private set; }

    /// <summary>
    /// Gets the minor version number.
    /// </summary>
    public static int MinorVersion { get; private set; }

    /// <summary>
    /// Gets the build number.
    /// </summary>
    public static int BuildVersion { get; private set; }

    /// <summary>
    /// Gets the version as an integer, encoded as (Major &lt;&lt; 24) + (Minor &lt;&lt; 16) + (Build &lt;&lt; 8).
    /// Each component should be below 256, and Major below 128. Larger Minor or Build values overlap the next field,
    /// Major values from 128 to 255 make the result negative, and Major bits above the lowest 8 are lost.
    /// </summary>
    public static int EncodedVersion { get; private set; }
}
