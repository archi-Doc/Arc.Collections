// Copyright (c) All contributors. All rights reserved. Licensed under the MIT license.

using System;
using System.Collections.Generic;
using Arc.Collections;
using Benchmark;
using Xunit;

#pragma warning disable CS8714 // The type cannot be used as type parameter in the generic type or method. Nullability of type argument doesn't match 'notnull' constraint.

namespace XunitTest;

public static class TestHelper
{
    public static void ValidateWithDictionary<TKey, TValue>(this UnorderedMap<TKey, TValue> um, Dictionary<TKey, TValue> dic)
    {
        um.Count.Is(dic.Count);
        foreach (var x in um)
        {
            dic.TryGetValue(x.Key, out var value).IsTrue();
            Comparer<TValue>.Default.Compare(x.Value, value).Is(0);
        }

        foreach (var x in dic)
        {
            um.TryGetValue(x.Key, out var value).IsTrue();
            Comparer<TValue>.Default.Compare(x.Value, value).Is(0);
        }
    }

    public static void ValidateWithDictionary<TKey, TValue>(this UnorderedMapSlim<TKey, TValue> um, Dictionary<TKey, TValue> dic)
    {
        um.Count.Is(dic.Count);
        foreach (var x in um)
        {
            dic.TryGetValue(x.Key, out var value).IsTrue();
            Comparer<TValue>.Default.Compare(x.Value, value).Is(0);
        }

        foreach (var x in dic)
        {
            um.TryGetValue(x.Key, out var value).IsTrue();
            Comparer<TValue>.Default.Compare(x.Value, value).Is(0);
        }
    }

    public static OrderedMap<T, byte>.Node AddAndValidate<T>(this OrderedSet<T> os, T value)
    {
        var result = os.AddNode(value);
        os.Validate().IsTrue();
        return result.Node;
    }

    public static bool RemoveAndValidate<T>(this OrderedSet<T> os, T value)
    {
        var result = os.Remove(value);
        os.Validate().IsTrue();
        return result;

    }

    public static OrderedMap<TKey, TValue>.Node AddAndValidate<TKey, TValue>(this OrderedMap<TKey, TValue> om, TKey key, TValue value)
    {
        var result = om.Add(key, value);
        om.Validate().IsTrue();
        return result.Node;
    }

    public static bool RemoveAndValidate<TKey, TValue>(this OrderedMap<TKey, TValue> om, TKey key)
    {
        var result = om.Remove(key);
        om.Validate().IsTrue();
        return result;
    }

    public static void Shuffle<T>(Random r, T[] array)
        => BenchmarkHelper.Shuffle(r, array);

    public static IEnumerable<int> GetUniqueRandomNumbers(Random r, int start, int end, int count)
        => BenchmarkHelper.GetUniqueRandomNumbers(r, start, end, count);

    public static IEnumerable<int> GetRandomNumbers(Random r, int start, int end, int count)
        => BenchmarkHelper.GetRandomNumbers(r, start, end, count);

    public static KeyValuePair<TKey, TValue>[] ToReverseArray<TKey, TValue>(OrderedMultiMap<TKey, TValue> map)
    {
        var list = new KeyValuePair<TKey, TValue>[map.Count];
        var n = map.Count - 1;
        var node = map.Last;
        while (node != null)
        {
            list[n--] = new KeyValuePair<TKey, TValue>(node.Key, node.Value);
            node = node.Previous;
        }

        n.Is(-1);
        return list;
    }
}
