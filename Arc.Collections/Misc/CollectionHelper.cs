// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

/// <summary>
/// Calculates power-of-two and prime capacities for implementing hash tables and other collections. The collections in this library do not require
/// calling it.
/// </summary>
public static class CollectionHelper
{
    /// <summary>
    /// The smallest power-of-two capacity returned by <see cref="CalculatePowerOfTwoCapacity(uint)"/>.
    /// </summary>
    public const uint MinimumCapacity = 8;

    /// <summary>
    /// The largest power-of-two capacity returned by <see cref="CalculatePowerOfTwoCapacity(uint)"/>.
    /// </summary>
    public const uint MaximumCapacity = 1u << 30;

    /*public static T? GetOption<T>(this IConversionOptions conversionOptions)
        where T : class
        => conversionOptions.GetOption(typeof(T)) as T;*/

    /// <summary>
    /// Rounds a requested capacity up to a power of two, subject to the supported limits.
    /// </summary>
    /// <param name="minimumCapacity">The minimum required capacity.</param>
    /// <returns>
    /// A power-of-two value that is greater than or equal to <paramref name="minimumCapacity"/>,
    /// clamped between <see cref="MinimumCapacity"/> and <see cref="MaximumCapacity"/>.
    /// </returns>
    /// <remarks>
    /// Requests above <see cref="MaximumCapacity"/> return that maximum.
    /// </remarks>
    public static uint CalculatePowerOfTwoCapacity(uint minimumCapacity)
    {
        if (minimumCapacity < MinimumCapacity)
        {
            return MinimumCapacity;
        }
        else if (minimumCapacity >= MaximumCapacity)
        {
            return MaximumCapacity;
        }

        return 1u << (32 - BitOperations.LeadingZeroCount(minimumCapacity - 1));
    }

    /// <summary>
    /// Rounds a requested capacity up to a power of two, subject to the supported limits.
    /// </summary>
    /// <param name="minimumCapacity">The minimum required capacity.</param>
    /// <returns>
    /// A power-of-two value that is greater than or equal to <paramref name="minimumCapacity"/>,
    /// clamped between <see cref="MinimumCapacity"/> and <see cref="MaximumCapacity"/>.
    /// </returns>
    /// <remarks>
    /// Requests above <see cref="MaximumCapacity"/> return that maximum.
    /// </remarks>
    public static int CalculatePowerOfTwoCapacity(int minimumCapacity)
    {
        if (minimumCapacity < MinimumCapacity)
        {
            return (int)MinimumCapacity;
        }
        else if (minimumCapacity >= MaximumCapacity)
        {
            return (int)MaximumCapacity;
        }

        return 1 << (32 - BitOperations.LeadingZeroCount((uint)minimumCapacity - 1));
    }

    /// <summary>
    /// The largest array length that <see cref="ExpandPrime(int)"/> can return.
    /// </summary>
    public const int MaxPrimeArrayLength = 0x7FEFFFFD;

    /// <summary>
    /// A table of prime numbers, in ascending order, used to size prime-bucketed hash tables.<br/>
    /// Do not modify the array.
    /// </summary>
    public static readonly int[] Primes =
    {
        3, 5, 7, 11, 17, 29, 43, 67, 101, 151, 227, 347, 521, 787, 1181, 1777, 2671, 4007,
        6011, 9029, 13553, 20333, 30509, 45763, 68659, 103001, 154501, 231779, 347671,
        521519, 782297, 1173463, 1760203, 2640317, 3960497, 5940761, 8911141, 13366711,
        20050081, 30075127, 45112693, 67669079, 101503627, 152255461, 228383273,
        342574909, 513862367, 770793589, 1156190419, 1734285653,
    };

    /// <summary>
    /// Gets the smallest prime in <see cref="Primes"/> that is greater than or equal to the specified value.
    /// </summary>
    /// <param name="minimum">The minimum required value.</param>
    /// <returns>The matching prime, or the largest entry of <see cref="Primes"/> if none is large enough.</returns>
    public static int GetPrime(int minimum)
    {
        for (var i = 0; i < Primes.Length; i++)
        {
            if (Primes[i] >= minimum)
            {
                return Primes[i];
            }
        }

        return Primes[Primes.Length - 1];
    }

    /// <summary>
    /// Gets the prime capacity to grow to, roughly doubling the specified size.
    /// </summary>
    /// <param name="oldSize">The current size.</param>
    /// <returns>
    /// For a non-negative <paramref name="oldSize"/>, <see cref="GetPrime(int)"/> for twice <paramref name="oldSize"/>,
    /// or <see cref="MaxPrimeArrayLength"/> when twice <paramref name="oldSize"/> exceeds it.
    /// </returns>
    public static int ExpandPrime(int oldSize)
    {
        int newSize = 2 * oldSize;
        if (oldSize >= MaxPrimeArrayLength || (uint)newSize > MaxPrimeArrayLength)
        {
            return MaxPrimeArrayLength;
        }

        return GetPrime(newSize);
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static TValue ThrowKeyNotFound<TValue>()
        => throw new KeyNotFoundException();
}
