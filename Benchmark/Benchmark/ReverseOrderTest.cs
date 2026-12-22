using System;
using BenchmarkDotNet.Attributes;
using Arc.Collections;
using System.Linq;

namespace Benchmark;

[Config(typeof(BenchmarkConfig))]
public class ReverseOrderTest
{
    [Params(1000)]
    public int Length;

    public int[] IntArray = default!;

    public ReverseOrderTest()
    {
    }

    [GlobalSetup]
    public void Setup()
    {
        this.IntArray = BenchmarkHelper.GetUniqueRandomNumbers(new Random(1286), -this.Length, this.Length, this.Length).ToArray();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
    }

    [Benchmark]
    public int NewAndAdd_SortedSet()
    {
        var ss = new System.Collections.Generic.SortedSet<int>();
        foreach (var x in this.IntArray)
        {
            ss.Add(x);
        }

        return ss.Count;
    }

    [Benchmark]
    public int NewAndAdd_OrderedSet()
    {
        var ss = new OrderedSet<int>();
        foreach (var x in this.IntArray)
        {
            ss.Add(x);
        }

        return ss.Count;
    }

    [Benchmark]
    public int NewAndAdd_OrderedSetRev()
    {
        var ss = new OrderedSet<int>(true);
        foreach (var x in this.IntArray)
        {
            ss.Add(x);
        }

        return ss.Count;
    }

    [Benchmark]
    public int NewAndAdd2_SortedSet()
    {
        var ss = new System.Collections.Generic.SortedSet<OrderedSetClass>();
        foreach (var x in this.IntArray)
        {
            ss.Add(new OrderedSetClass(x));
        }
        return ss.Count;
    }

    [Benchmark]
    public int NewAndAdd2_OrderedSet()
    {
        var ss = new OrderedSet<OrderedSetClass>();
        foreach (var x in this.IntArray)
        {
            ss.Add(new OrderedSetClass(x));
        }
        return ss.Count;
    }

    [Benchmark]
    public int NewAndAdd2_OrderedSetRev()
    {
        var ss = new OrderedSet<OrderedSetClass>(true);
        foreach (var x in this.IntArray)
        {
            ss.Add(new OrderedSetClass(x));
        }
        return ss.Count;
    }
}
