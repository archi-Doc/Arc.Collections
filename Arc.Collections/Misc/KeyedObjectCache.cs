// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

#pragma warning disable SA1202 // Elements should be ordered by access

namespace Arc.Collections;

/// <summary>
/// A thread-safe cache that lends out reusable objects by key. Taking an object removes it from the cache; the oldest object is evicted when the
/// cache is full.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TObject">The type of the cached objects.</typeparam>
/// <remarks>
/// <b>Use when:</b> An object is expensive to create for a key (such as an initialized cipher) and must be used by one caller at a time. For
/// interchangeable objects without a key, use <see cref="ObjectPool{T}"/>.<br/>
/// <b>Ownership:</b> <see cref="TakeOrDefault(TKey)"/> transfers the object to the caller. <see cref="TryAdd(TKey, TObject)"/> transfers it to the
/// cache only when it returns <see langword="true"/>. <see cref="CreateLease(TKey, TObject)"/> wraps the return in a <c>using</c> statement.<br/>
/// <b>One object per key:</b> Adding an object for a key that is already cached fails and keeps the cached one.<br/>
/// <b>Disposal:</b> Objects that implement <see cref="IDisposable"/> are disposed on eviction and when the cache is disposed, while the lock of the
/// cache is held. Their <c>Dispose</c> may call the cache, but must not wait for another thread that uses it.<br/>
/// <b>Thread safety:</b> All members can be called concurrently.
/// </remarks>
/// <example>
/// <code>
/// using var cache = new KeyedObjectCache&lt;string, StringBuilder&gt;(100);
/// using (var lease = cache.CreateLease("key", cache.TakeOrDefault("key") ?? new StringBuilder()))
/// {
///     lease.Object!.Append("text"); // This caller has exclusive use of the object.
/// } // Returns the object to the cache.
///
/// Console.WriteLine(cache.Count); // 1
/// </code>
/// </example>
public sealed class KeyedObjectCache<TKey, TObject> : IDisposable
    where TKey : IEquatable<TKey>
{
    /// <summary>
    /// Returns an object to its cache when disposed. Created by <see cref="CreateLease(TKey, TObject)"/>.
    /// </summary>
    /// <remarks>
    /// Return or dispose a lease exactly once. Copies count as the same lease, and disposing does not clear the struct, so disposing twice returns
    /// the object twice. A default lease, a lease without an object, and the lease returned by <see cref="Return"/> are safe to dispose.
    /// </remarks>
    public readonly struct Lease : IDisposable
    {
        /// <summary>
        /// The cache that the object is returned to.
        /// </summary>
        public readonly KeyedObjectCache<TKey, TObject> Cache;

        /// <summary>
        /// The key associated with the object.
        /// </summary>
        public readonly TKey Key;

        /// <summary>
        /// The leased object, or the default value if the lease is empty. Do not use it after the lease is disposed; the field is not cleared.
        /// </summary>
        public readonly TObject? Object;

        private readonly bool hasObject;

        internal Lease(KeyedObjectCache<TKey, TObject> objectCache, TKey key, TObject? obj, bool hasObject = true)
        {
            this.Cache = objectCache;
            this.Key = key;
            this.Object = obj;
            this.hasObject = hasObject && obj is not null;
        }

        /// <summary>
        /// Returns the object to the cache, like <see cref="Dispose"/>. If the cache does not accept the object, it is disposed when it implements
        /// <see cref="IDisposable"/>.
        /// </summary>
        /// <returns>An empty lease, so that <c>lease = lease.Return();</c> makes a later disposal harmless.</returns>
        /// <remarks>
        /// If insertion throws, disposal of the leased object is still attempted. If both operations throw, an <see cref="AggregateException"/>
        /// contains both errors.
        /// </remarks>
        public Lease Return()
        {
            this.Dispose();
            return new(this.Cache, this.Key, default, false);
        }

        /// <summary>
        /// Returns the object to the cache. If the cache does not accept the object (its key is already cached, or the cache has been disposed), it
        /// is disposed when it implements <see cref="IDisposable"/>.
        /// </summary>
        public void Dispose()
        {
            if (!this.hasObject)
            {
                return;
            }

            bool cached;
            try
            {
                cached = this.Cache.TryAdd(this.Key, this.Object!);
            }
            catch (Exception insertionError)
            {
                try
                {
                    DisposeObject(this.Object!);
                }
                catch (Exception disposalError)
                {
                    throw new AggregateException(insertionError, disposalError);
                }

                throw;
            }

            if (!cached)
            {
                DisposeObject(this.Object!);
            }
        }
    }

    private struct Entry
    {
        public Entry(TObject obj, int previous)
        {
            this.Object = obj;
            this.Previous = previous;
            this.Next = -1;
        }

#pragma warning disable SA1401 // Fields should be private
        internal TObject Object;
        internal int Previous; // The node index of the next older entry, or -1.
        internal int Next; // The node index of the next newer entry, or -1.
#pragma warning restore SA1401 // Fields should be private
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="KeyedObjectCache{TKey, TObject}"/> class that is empty.
    /// </summary>
    /// <param name="cacheSize">The maximum number of objects in the cache. Adding an object to a full cache evicts the oldest one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cacheSize"/> is less than 1.</exception>
    public KeyedObjectCache(int cacheSize)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cacheSize, 1);

        this.CacheSize = cacheSize;
    }

    /// <summary>
    /// Creates a <see cref="Lease"/> that returns the specified object to this cache when disposed. The cache itself is not changed until then.
    /// </summary>
    /// <param name="key">The key under which the object is cached.</param>
    /// <param name="obj">The object, usually the result of <see cref="TakeOrDefault(TKey)"/> or a new instance. <see langword="null"/> creates an
    /// empty lease.</param>
    /// <returns>A lease to be disposed exactly once.</returns>
    public Lease CreateLease(TKey key, TObject? obj)
        => new(this, key, obj);

    /// <summary>
    /// Takes the object with the specified key out of the cache. The caller owns it, and other callers no longer find it.
    /// </summary>
    /// <param name="key">The key of the object.</param>
    /// <returns>The object, or the default value if the key is not cached.</returns>
    public TObject? TakeOrDefault(TKey key)
    {
        using (this.lockObject.EnterScope())
        {
            var index = this.map.FindFirstNode(key);
            if (index >= 0)
            {// Remove
                return this.RemoveEntry(index);
            }
            else
            {
                return default;
            }
        }
    }

    /// <summary>
    /// Transfers an object to the cache, evicting the oldest object if the cache is full.
    /// </summary>
    /// <param name="key">The key under which the object is cached.</param>
    /// <param name="obj">The object. Do not use it after it was cached.</param>
    /// <returns><see langword="true"/> if the object was cached; <see langword="false"/> if the key is already cached, the cache has been disposed,
    /// or disposing the evicted object disposed or refilled the cache. In that case the caller still owns <paramref name="obj"/> and must dispose it
    /// if necessary.</returns>
    /// <remarks>
    /// An evicted object is disposed synchronously while the cache lock is held.
    /// </remarks>
    public bool TryAdd(TKey key, TObject obj)
    {
        using (this.lockObject.EnterScope())
        {
            if (this.disposed)
            {
                return false;
            }

            if (this.map.Count >= this.CacheSize)
            {// Evict the oldest object, unless the key is already cached.
                if (this.map.ContainsKey(key))
                {
                    return false;
                }

                DisposeObject(this.RemoveEntry(this.oldest));

                // Disposal can reenter this cache and change its state.
                if (this.disposed || this.map.Count >= this.CacheSize)
                {
                    return false;
                }
            }

            // Add() rejects an existing key, so the key is hashed only once when the cache is not full.
            var (index, newlyAdded) = this.map.Add(key, new(obj, this.newest));
            if (!newlyAdded)
            {
                return false;
            }

            if (this.newest >= 0)
            {
                this.GetEntry(this.newest).Next = index;
            }
            else
            {
                this.oldest = index;
            }

            this.newest = index;
            return true;
        }
    }

    /// <summary>
    /// Gets the maximum number of objects that the cache can hold.
    /// </summary>
    public int CacheSize { get; }

    /// <summary>
    /// Gets the number of objects currently held in the cache.
    /// </summary>
    public int Count
    {
        get
        {
            using (this.lockObject.EnterScope())
            {
                return this.map.Count;
            }
        }
    }

    private static void DisposeObject(TObject obj)
    {
        if (obj is IDisposable disposable)
        {
            disposable.Dispose();
        }
    }

    /// <summary>
    /// Gets a reference to an entry in the map. It must not be used after the map adds or removes a node.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ref Entry GetEntry(int index)
        => ref this.map.UnsafeGetNodes().Nodes[index].value;

    /// <summary>
    /// Unlinks and removes an entry before its object is handed out or disposed,
    /// so that reentrant calls observe a consistent cache.
    /// </summary>
    private TObject RemoveEntry(int index)
    {
        var entry = this.GetEntry(index);
        if (entry.Previous >= 0)
        {
            this.GetEntry(entry.Previous).Next = entry.Next;
        }
        else
        {
            this.oldest = entry.Next;
        }

        if (entry.Next >= 0)
        {
            this.GetEntry(entry.Next).Previous = entry.Previous;
        }
        else
        {
            this.newest = entry.Previous;
        }

        this.map.RemoveNode(index);
        return entry.Object;
    }

    private readonly Lock lockObject = new();

    // Entries form a doubly linked list from oldest to newest through their stable node indexes,
    // so caching an object does not allocate once the map has grown.
    private readonly UnorderedMap<TKey, Entry> map = new();
    private int oldest = -1; // The node index of the oldest entry, or -1 if the cache is empty.
    private int newest = -1; // The node index of the newest entry, or -1 if the cache is empty.

#pragma warning disable SA1124 // Do not use regions
    #region IDisposable Support
#pragma warning restore SA1124 // Do not use regions

    private bool disposed = false; // To detect redundant calls.

    /// <summary>
    /// Disposes all cached objects that implement <see cref="IDisposable"/> and empties the cache.
    /// </summary>
    /// <remarks>Call this to release disposable objects still owned by the cache.
    /// Later <see cref="TryAdd"/> calls fail, so leases returned afterward dispose their objects.</remarks>
    /// <exception cref="AggregateException">One or more objects failed to dispose. All remaining cached objects have been removed and disposal attempted.</exception>
    public void Dispose()
    {
        List<Exception>? exceptions = null;
        using (this.lockObject.EnterScope())
        {
            if (this.disposed)
            {
                return;
            }

            this.disposed = true;

            while (this.oldest >= 0)
            {
                var obj = this.RemoveEntry(this.oldest);
                try
                {
                    DisposeObject(obj);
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
