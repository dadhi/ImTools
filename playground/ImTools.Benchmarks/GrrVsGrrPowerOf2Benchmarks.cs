using System;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Engines;
using FastExpressionCompiler.ImTools;

namespace ImTools.Benchmarks;

/// <summary>Random access: biased-index Grr vs GrrPowerOf2 (both over Stack8 segment directory).</summary>
[MemoryDiagnoser]
[SimpleJob(RunStrategy.Throughput, launchCount: 1, warmupCount: 3, iterationCount: 10)]
public class GrrVsGrrPowerOf2Benchmarks
{
    [Params(16, 32, 64, 1024, 65536)]
    public int Count;

    private int[] _indices = null!;
    private Grr<int> _grr;
    private GrrPowerOf2<int, FastExpressionCompiler.ImTools.Stack8<int[]>> _grr2;

    [GlobalSetup]
    public void Setup()
    {
        _grr = default;
        _grr.Init(16);
        _grr.GrowCapacity((uint)Count);

        _grr2 = default;
        _grr2.Init(16);
        _grr2.GrowCapacity((uint)Count);

        for (var i = 0; i < Count; i++)
        {
            _grr.GetSurePresentRef(i) = i;
            _grr2.GetSurePresentRef(i) = i;
        }

        _indices = new int[Count * 4];
        var rng = new Random(42);
        for (var i = 0; i < _indices.Length; i++)
            _indices[i] = rng.Next(Count);
    }

    [Benchmark(Baseline = true)]
    public int GrrPowerOf2_RandomAccess()
    {
        var sum = 0;
        var idxs = _indices;
        ref var g = ref _grr2;
        for (var i = 0; i < idxs.Length; i++)
            sum += g.GetSurePresentRef(idxs[i]);
        return sum;
    }

    [Benchmark]
    public int Grr_RandomAccess()
    {
        var sum = 0;
        var idxs = _indices;
        ref var g = ref _grr;
        for (var i = 0; i < idxs.Length; i++)
            sum += g.GetSurePresentRef(idxs[i]);
        return sum;
    }

    [Benchmark]
    public int GrrPowerOf2_Sequential()
    {
        var sum = 0;
        ref var g = ref _grr2;
        for (var i = 0; i < Count; i++)
            sum += g.GetSurePresentRef(i);
        return sum;
    }

    [Benchmark]
    public int Grr_Sequential()
    {
        var sum = 0;
        ref var g = ref _grr;
        for (var i = 0; i < Count; i++)
            sum += g.GetSurePresentRef(i);
        return sum;
    }
}
