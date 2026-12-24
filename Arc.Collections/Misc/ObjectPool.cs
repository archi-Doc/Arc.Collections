// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Arc.Collections;

/// <summary>
/// A thread-safe pool that reuses objects created by a factory.
/// </summary>
/// <typeparam name="T">The type of the pooled objects.</typeparam>
/// <remarks>
/// <b>Use when:</b> Objects are expensive to create or allocated frequently, and can be reset for reuse. To cache an object under a key, use
/// <see cref="KeyedObjectCache{TKey, TObject}"/>.<br/>
/// <b>Reset:</b> The pool does not reset objects. Clear any state that the next renter must not see before calling <see cref="Return(T)"/>.<br/>
/// <b>Return once:</b> Returning the same object twice is not detected and gives it to two renters. Not returning an object is harmless; it is
/// garbage collected.<br/>
/// <b>Disposal:</b> <see cref="Return(T)"/> disposes an <see cref="IDisposable"/> object when the pool is full, and <see cref="Dispose"/> disposes
/// the objects in the pool.<br/>
/// <b>Thread safety:</b> <see cref="Rent"/> and <see cref="Return(T)"/> can be called concurrently. <see cref="Dispose"/> must not overlap them.
/// </remarks>
/// <example>
/// <code>
/// var pool = new ObjectPool&lt;StringBuilder&gt;(static () =&gt; new StringBuilder());
/// var sb = pool.Rent();
/// try
/// {
///     sb.Append("text");
///     Console.WriteLine(sb.ToString()); // text
/// }
/// finally
/// {
///     sb.Clear(); // The pool does not reset objects.
///     pool.Return(sb);
/// }
/// </code>
/// </example>
public sealed class ObjectPool<T> : IDisposable
    where T : class
{
    /// <summary>
    /// The default number of objects the pool retains.
    /// </summary>
    public const int DefaultPoolSize = 32;

    /// <summary>
    /// Initializes a new instance of the <see cref="ObjectPool{T}"/> class that is empty. Objects are created on demand by <see cref="Rent"/>.
    /// </summary>
    /// <param name="factory">Creates an object when the pool is empty. It must be thread-safe and return a new, non-null instance on each
    /// call.</param>
    /// <param name="poolSize">The number of objects to retain, rounded up to a power of two (at least 2). This does not limit how many objects can be
    /// rented.</param>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public ObjectPool(Func<T> factory, int poolSize = DefaultPoolSize)
    {
        this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
        this.queue = new(poolSize);
    }

    #region FieldAndProperty

    /// <summary>
    /// Gets the maximum number of objects the pool retains.
    /// </summary>
    public int PoolSize => this.queue.Capacity;

    private readonly Func<T> factory;
    private readonly CircularQueue<T> queue;

    #endregion

    /// <summary>
    /// Gets an object from the pool, or creates one with the factory if the pool is empty.
    /// </summary>
    /// <returns>An object that the caller owns until it calls <see cref="Return(T)"/>. A reused object is in the state in which it was
    /// returned.</returns>
    /// <exception cref="ObjectDisposedException">The pool has been disposed.</exception>
    /// <exception cref="InvalidOperationException">The factory returned <see langword="null"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public T Rent()
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);

        if (this.queue.TryDequeue(out var item))
        {
            return item;
        }

        return this.factory() ?? throw new InvalidOperationException("The pool factory returned null.");
    }

    /// <summary>
    /// Returns an object to the pool. If the pool is full, the object is dropped, and disposed if it implements <see cref="IDisposable"/>.
    /// </summary>
    /// <param name="instance">The object to return. Do not use it, or return it again, after this call.</param>
    /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The pool has been disposed; <paramref name="instance"/> is not disposed.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Return(T instance)
    {
        ObjectDisposedException.ThrowIf(this.disposed, this);
        ArgumentNullException.ThrowIfNull(instance);

        if (!this.queue.TryEnqueue(instance))
        {// The pool is full.
            if (instance is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    #region IDisposable Support

    private bool disposed = false; // To detect redundant calls.

    /// <summary>
    /// Disposes every pooled object that implements <see cref="IDisposable"/> and empties the pool.
    /// </summary>
    /// <remarks>Must not be called concurrently with <see cref="Rent"/> or <see cref="Return"/>.</remarks>
    /// <exception cref="AggregateException">One or more objects failed to dispose. All pooled objects have been removed and disposal attempted.</exception>
    public void Dispose()
    {
        if (this.disposed)
        {
            return;
        }

        this.disposed = true;

        List<Exception>? exceptions = null;
        while (this.queue.TryDequeue(out var item))
        {
            if (item is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception exception)
                {
                    (exceptions ??= new()).Add(exception);
                }
            }
        }

        if (exceptions is not null)
        {
            throw new AggregateException(exceptions);
        }
    }

    #endregion
}
