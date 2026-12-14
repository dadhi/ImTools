#if NET6_0_OR_GREATER
#define CS_CHECK
using CsCheck;
#endif

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace ImTools.UnitTests;

[TestFixture]
public class UnifiedGrrAndSmallListTests
{
    [Test]
    public void Grr_biased_index_and_ref_stability_across_many_segments()
    {
        var g = default(Grr<int>);
        g.Init(16);
        Assert.AreEqual(16, g.Capacity);
        Assert.AreEqual(1, g.SegmentCount);

        g.GetSurePresentRef(0) = 100;
        g.GetSurePresentRef(15) = 115;
        ref var r0 = ref g.GetSurePresentRef(0);
        ref var r15 = ref g.GetSurePresentRef(15);

        g.GrowCapacity(5000);
        Assert.GreaterOrEqual(g.Capacity, 5000);

        for (var i = 16; i < 5000; ++i)
            g.GetSurePresentRef(i) = i + 100;

        Assert.AreEqual(100, r0);
        Assert.AreEqual(115, r15);
        r0 = -7;
        r15 = -9;
        Assert.AreEqual(-7, g.GetSurePresentRef(0));
        Assert.AreEqual(-9, g.GetSurePresentRef(15));

        for (var i = 16; i < 5000; ++i)
            Assert.AreEqual(i + 100, g.GetSurePresentRef(i));

        // Enumerate all capacity slots
        var count = 0;
        foreach (var _ in g) ++count;
        Assert.AreEqual(g.Capacity, count);

        // Clear only used portion and verify
        g.Clear(5000);
        Assert.AreEqual(0, g.GetSurePresentRef(0));
        Assert.AreEqual(0, g.GetSurePresentRef(4999));
    }

    [Test]
    public void SmallGrr_stays_on_stack_then_spills_with_stable_refs()
    {
        var sg = default(SmallGrr<int, Stack8<int>>);
        for (var i = 0; i < 8; ++i)
            Assert.AreEqual(i, sg.Add(i * 10));
        Assert.AreEqual(8, sg.Count);
        Assert.AreEqual(0, sg.Rest.Capacity);

        ref var stackRef = ref sg.GetSurePresentRef(3);
        for (var i = 8; i < 30; ++i)
            sg.Add(i * 10);

        ref var heapRef = ref sg.GetSurePresentRef(12);
        for (var i = 30; i < 1000; ++i)
            sg.Add(i * 10);

        Assert.AreEqual(1000, sg.Count);
        Assert.AreEqual(30, stackRef);
        Assert.AreEqual(120, heapRef);
        stackRef = -3;
        heapRef = -12;
        Assert.AreEqual(-3, sg[3]);
        Assert.AreEqual(-12, sg[12]);

        sg.Clear();
        Assert.AreEqual(0, sg.Count);
        sg.Add(42);
        Assert.AreEqual(1, sg.Count);
        Assert.AreEqual(42, sg[0]);
    }

    [Test]
    public void SmallList_heap_and_hybrid_expand_and_push_slot_work()
    {
        var list = default(SmallList<int>);
        for (var i = 0; i < 100; ++i)
            list.PushSlot() = i * 2;
        Assert.AreEqual(100, list.Count);
        for (var i = 0; i < 100; ++i)
            Assert.AreEqual(i * 2, list[i]);

        var list4 = default(SmallList4<int>);
        for (var i = 0; i < 50; ++i)
            list4.Add(i);
        Assert.AreEqual(50, list4.Count);
        CollectionAssert.AreEqual(Enumerable.Range(0, 50).ToArray(), list4.ToArray());

        var list16 = default(SmallList16<int>);
        for (var i = 0; i < 16; ++i)
            list16.Add(i);
        Assert.IsNull(list16.List.Rest); // stays purely on stack
        list16.Add(16);
        Assert.IsNotNull(list16.List.Rest);
        Assert.AreEqual(17, list16.Count);
        for (var i = 0; i < 17; ++i)
            Assert.AreEqual(i, list16[i]);
    }
}

[TestFixture]
public class UnifiedSmallMapTests
{
    public struct ConstantHashEq : IEq<int>
    {
        public int GetHashCode(int key) => 0x12345;
        public bool Equals(int x, int y) => x == y;
        public int GetTombstone() => int.MinValue;
    }

    public struct TinyHashEq : IEq<int>
    {
        public int GetHashCode(int key) => key & 3;
        public bool Equals(int x, int y) => x == y;
        public int GetTombstone() => int.MinValue;
    }

    [Test]
    public void Default_SmallMap16_allocates_nothing_while_on_stack_then_migrates_cleanly()
    {
        var map = default(SmallMap16<int, string, GoldenIntEq>);
        Assert.AreEqual(0, map.Count);
        Assert.IsFalse(map.TryGetValue(1, out _));
        Assert.IsFalse(map.TryRemove(1));

        for (var i = 0; i < 16; ++i)
            Assert.IsFalse(map.AddOrUpdate(i, "v" + i));

        Assert.AreEqual(16, map.Count);
        Assert.AreEqual(16, map.Capacity); // still on stack

        // Update existing on stack
        Assert.IsTrue(map.AddOrUpdate(5, "updated"));
        Assert.AreEqual("updated", map.GetValueOrDefault(5));
        Assert.AreEqual(16, map.Count);

        // Remove on stack and re-add
        Assert.IsTrue(map.TryRemove(5));
        Assert.AreEqual(15, map.Count);
        Assert.IsFalse(map.ContainsKey(5));
        Assert.IsFalse(map.AddOrUpdate(5, "readded"));
        Assert.AreEqual(16, map.Count);
        Assert.AreEqual(16, map.Capacity);

        // Spill to heap on 17th entry
        Assert.IsFalse(map.AddOrUpdate(16, "v16"));
        Assert.AreEqual(17, map.Count);
        Assert.Greater(map.Capacity, 16);

        for (var i = 0; i <= 16; ++i)
        {
            Assert.IsTrue(map.TryGetValue(i, out var val), $"Missing key {i}");
            Assert.AreEqual(i == 5 ? "readded" : "v" + i, val);
        }
    }

    [Test]
    public void Heap_Grr_entry_refs_remain_stable_across_resizes_and_removals()
    {
        var map = default(SmallMap4<int, int, GoldenIntEq>);
        for (var i = 0; i < 20; ++i)
            map.AddOrUpdate(i, i * 10);

        // Key 10 is in heap Grr storage
        ref var valRef = ref map.AddOrGetValueRef(10, out var found);
        Assert.IsTrue(found);
        Assert.AreEqual(100, valRef);

        // Force multiple resizes + removals of other keys
        for (var i = 20; i < 1000; ++i)
            map.AddOrUpdate(i, i * 10);
        for (var i = 5; i < 9; ++i)
            Assert.IsTrue(map.TryRemove(i));

        // Ref must still point directly to key 10's value!
        Assert.AreEqual(100, valRef);
        valRef = 9999;
        Assert.IsTrue(map.TryGetValue(10, out var readBack));
        Assert.AreEqual(9999, readBack);
    }

    [Test]
    public void Remove_and_reinsert_never_overwrites_live_entries()
    {
        // Regression test for HSmallMap's old _entryCount decrement bug
        var map = SmallMap.New<int, int, GoldenIntEq>();
        for (var i = 0; i < 200; ++i)
            map.AddOrUpdate(i, i);

        // Remove every even key
        for (var i = 0; i < 200; i += 2)
            Assert.IsTrue(map.TryRemove(i));
        Assert.AreEqual(100, map.Count);

        // Insert 200 new keys: must NOT overwrite any odd keys!
        for (var i = 1000; i < 1200; ++i)
            Assert.IsFalse(map.AddOrUpdate(i, i));
        Assert.AreEqual(300, map.Count);

        for (var i = 1; i < 200; i += 2)
        {
            Assert.IsTrue(map.TryGetValue(i, out var v), $"Live key {i} was corrupted!");
            Assert.AreEqual(i, v);
        }
        for (var i = 1000; i < 1200; ++i)
        {
            Assert.IsTrue(map.TryGetValue(i, out var v), $"New key {i} missing!");
            Assert.AreEqual(i, v);
        }
    }

    [Test]
    public void Saturated_probe_31_all_same_hash_insert_lookup_resize_remove()
    {
        // 80 keys all hashing to the exact same value -> forces probe count > 31 (saturation at 31)
        var map = default(SmallMap4<int, int, ConstantHashEq>);
        const int n = 80;
        for (var i = 1; i <= n; ++i)
            Assert.IsFalse(map.AddOrUpdate(i, i * 100));

        Assert.AreEqual(n, map.Count);
        for (var i = 1; i <= n; ++i)
        {
            Assert.IsTrue(map.TryGetValue(i, out var v), $"Missing key {i}");
            Assert.AreEqual(i * 100, v);
        }
        Assert.IsFalse(map.TryGetValue(9999, out _));

        // Update existing deep-probe key
        Assert.IsTrue(map.AddOrUpdate(n, -n));
        Assert.AreEqual(-n, map.GetValueOrDefault(n));

        // Remove half the saturated cluster in mixed order
        for (var i = 1; i <= n; i += 2)
            Assert.IsTrue(map.TryRemove(i), $"Failed to remove {i}");

        Assert.AreEqual(n / 2, map.Count);
        for (var i = 1; i <= n; ++i)
        {
            var present = map.TryGetValue(i, out var v);
            if (i % 2 == 1)
                Assert.IsFalse(present, $"Removed key {i} still found");
            else
            {
                Assert.IsTrue(present, $"Surviving key {i} lost after remove");
                Assert.AreEqual(i == n ? -n : i * 100, v);
            }
        }

        // Re-insert more colliding keys to trigger another resize while saturated
        for (var i = 100; i < 200; ++i)
            Assert.IsFalse(map.AddOrUpdate(i, i));
        Assert.AreEqual(n / 2 + 100, map.Count);
        for (var i = 100; i < 200; ++i)
            Assert.AreEqual(i, map.GetValueOrDefault(i));
    }

    [Test]
    public void SmallSet_and_Clear_and_Enumeration_order_work()
    {
        var set = default(SmallSet8<int, GoldenIntEq>);
        for (var i = 0; i < 50; ++i)
            Assert.IsTrue(set.Add(i));
        for (var i = 0; i < 50; ++i)
            Assert.IsFalse(set.Add(i));

        Assert.AreEqual(50, set.Count);
        Assert.IsTrue(set.TryRemove(0));
        Assert.IsTrue(set.TryRemove(25));
        Assert.IsTrue(set.TryRemove(49));
        Assert.AreEqual(47, set.Count);

        var items = set.Select(e => e.Key).ToList();
        var expected = Enumerable.Range(0, 50).Where(x => x != 0 && x != 25 && x != 49).ToList();
        CollectionAssert.AreEqual(expected, items);

        set.Clear();
        Assert.AreEqual(0, set.Count);
        Assert.IsFalse(set.Contains(1));
        Assert.IsTrue(set.Add(7));
        Assert.AreEqual(1, set.Count);
        Assert.IsTrue(set.Contains(7));
    }

    [Test]
    public void Real_world_RefEq_Types_1000_entries_enumerate_and_remove()
    {
        var types = typeof(Dictionary<,>).Assembly.GetTypes().Take(1000).ToList();
        var map = default(SmallMap16<Type, int, RefEq<Type>>);
        for (var i = 0; i < types.Count; ++i)
            Assert.IsFalse(map.AddOrUpdate(types[i], i));

        Assert.AreEqual(types.Count, map.Count);
        CollectionAssert.AreEqual(types, map.Select(e => e.Key).ToList());

        Assert.IsTrue(map.TryRemove(types[0]));
        Assert.IsTrue(map.TryRemove(types[500]));
        Assert.IsTrue(map.TryRemove(types[999]));
        Assert.AreEqual(types.Count - 3, map.Count);

        var expected = types.Where((_, i) => i != 0 && i != 500 && i != 999).ToList();
        CollectionAssert.AreEqual(expected, map.Select(e => e.Key).ToList());
    }

#if CS_CHECK
    private enum Op { AddOrUpdate, AddOrGetRef, TryGet, TryRemove, Clear }

    [Test]
    public void CsCheck_SmallMap16_GoldenIntEq_matches_Dictionary_model()
    {
        var opGen = Gen.Select(
            Gen.Frequency((4, Gen.Const(Op.AddOrUpdate)), (2, Gen.Const(Op.AddOrGetRef)), (3, Gen.Const(Op.TryGet)), (2, Gen.Const(Op.TryRemove)), (1, Gen.Const(Op.Clear))),
            Gen.Int[-50, 200],
            Gen.Int[-1000, 1000]);

        opGen.Array[1, 120].Sample(ops =>
        {
            var dict = new Dictionary<int, int>();
            var map16 = default(SmallMap16<int, int, GoldenIntEq>);
            var mapSingle = default(SmallMap16SingleArray<int, int, GoldenIntEq>);
            var mapHeap = SmallMap.New<int, int, GoldenIntEq>();
            var mapHeapSingle = SmallMap.NewSingleArray<int, int, GoldenIntEq>();

            foreach (var (op, k, v) in ops)
            {
                if (k == int.MinValue) continue;
                switch (op)
                {
                    case Op.AddOrUpdate:
                    {
                        var expectedUpdated = dict.ContainsKey(k);
                        dict[k] = v;
                        Assert.AreEqual(expectedUpdated, map16.AddOrUpdate(k, v));
                        Assert.AreEqual(expectedUpdated, mapSingle.AddOrUpdate(k, v));
                        Assert.AreEqual(expectedUpdated, mapHeap.AddOrUpdate(k, v));
                        Assert.AreEqual(expectedUpdated, mapHeapSingle.AddOrUpdate(k, v));
                        break;
                    }
                    case Op.AddOrGetRef:
                    {
                        var expectedFound = dict.ContainsKey(k);
                        dict[k] = v;
                        map16.AddOrGetValueRef(k, out var f1) = v;
                        mapSingle.AddOrGetValueRef(k, out var f2) = v;
                        mapHeap.AddOrGetValueRef(k, out var f3) = v;
                        mapHeapSingle.AddOrGetValueRef(k, out var f4) = v;
                        Assert.AreEqual(expectedFound, f1);
                        Assert.AreEqual(expectedFound, f2);
                        Assert.AreEqual(expectedFound, f3);
                        Assert.AreEqual(expectedFound, f4);
                        break;
                    }
                    case Op.TryGet:
                    {
                        var ok = dict.TryGetValue(k, out var dv);
                        Assert.AreEqual(ok, map16.TryGetValue(k, out var v1));
                        Assert.AreEqual(ok, mapSingle.TryGetValue(k, out var v2));
                        Assert.AreEqual(ok, mapHeap.TryGetValue(k, out var v3));
                        Assert.AreEqual(ok, mapHeapSingle.TryGetValue(k, out var v4));
                        if (ok)
                        {
                            Assert.AreEqual(dv, v1);
                            Assert.AreEqual(dv, v2);
                            Assert.AreEqual(dv, v3);
                            Assert.AreEqual(dv, v4);
                        }
                        break;
                    }
                    case Op.TryRemove:
                    {
                        var rem = dict.Remove(k);
                        Assert.AreEqual(rem, map16.TryRemove(k));
                        Assert.AreEqual(rem, mapSingle.TryRemove(k));
                        Assert.AreEqual(rem, mapHeap.TryRemove(k));
                        Assert.AreEqual(rem, mapHeapSingle.TryRemove(k));
                        break;
                    }
                    case Op.Clear:
                    {
                        dict.Clear();
                        map16.Clear();
                        mapSingle.Clear();
                        mapHeap.Clear();
                        mapHeapSingle.Clear();
                        break;
                    }
                }
                Assert.AreEqual(dict.Count, map16.Count);
                Assert.AreEqual(dict.Count, mapSingle.Count);
                Assert.AreEqual(dict.Count, mapHeap.Count);
                Assert.AreEqual(dict.Count, mapHeapSingle.Count);
            }

            // Full equality via enumeration
            CollectionAssert.AreEquivalent(dict, map16.ToDictionary(e => e.Key, e => e.Value));
            CollectionAssert.AreEquivalent(dict, mapSingle.ToDictionary(e => e.Key, e => e.Value));
            CollectionAssert.AreEquivalent(dict, mapHeap.ToDictionary(e => e.Key, e => e.Value));
            CollectionAssert.AreEquivalent(dict, mapHeapSingle.ToDictionary(e => e.Key, e => e.Value));
        }, iter: 1000);
    }

    [Test]
    public void CsCheck_SmallMap4_TinyHashEq_heavy_collisions_matches_Dictionary()
    {
        var opGen = Gen.Select(
            Gen.Frequency((5, Gen.Const(Op.AddOrUpdate)), (3, Gen.Const(Op.TryGet)), (2, Gen.Const(Op.TryRemove))),
            Gen.Int[0, 120],
            Gen.Int[-500, 500]);

        opGen.Array[1, 160].Sample(ops =>
        {
            var dict = new Dictionary<int, int>();
            var map = default(SmallMap4<int, int, TinyHashEq>);

            foreach (var (op, k, v) in ops)
            {
                switch (op)
                {
                    case Op.AddOrUpdate:
                        var updated = dict.ContainsKey(k);
                        dict[k] = v;
                        Assert.AreEqual(updated, map.AddOrUpdate(k, v));
                        break;
                    case Op.TryGet:
                        var ok = dict.TryGetValue(k, out var dv);
                        Assert.AreEqual(ok, map.TryGetValue(k, out var mv));
                        if (ok) Assert.AreEqual(dv, mv);
                        break;
                    case Op.TryRemove:
                        Assert.AreEqual(dict.Remove(k), map.TryRemove(k));
                        break;
                }
                Assert.AreEqual(dict.Count, map.Count);
            }

            foreach (var kv in dict)
            {
                Assert.IsTrue(map.TryGetValue(kv.Key, out var mv));
                Assert.AreEqual(kv.Value, mv);
            }
            CollectionAssert.AreEquivalent(dict, map.ToDictionary(e => e.Key, e => e.Value));
        }, iter: 1000);
    }
#endif

    private struct IntDescCompare : ICompare<int>
    {
        public int Compare(in int x, in int y) => y.CompareTo(x);
    }

    private struct CollidingStringIgnoreCaseEq : IEq<string>
    {
        public string GetTombstone() => null;
        public bool Equals(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode(string key) => 42; // force hash conflicts across all keys
    }

    [Test]
    public void SmallList_Sort_FilterInPlace_Contains_Truncate_work_on_stack_and_heap()
    {
        // Small (insertion sort path <= 32)
        SmallList8<int> small = default;
        foreach (var v in new[] { 5, 1, 4, 2, 3, 2, 0 })
            small.Add(v);
        Assert.IsTrue(small.Contains(4, default(IntEq)));
        Assert.IsFalse(small.Contains(99, default(IntEq)));

        small.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(new[] { 0, 1, 2, 2, 3, 4, 5 }, small.ToArray());

        small.Sort(default(IntDescCompare));
        CollectionAssert.AreEqual(new[] { 5, 4, 3, 2, 2, 1, 0 }, small.ToArray());

        int threshold = 2;
        small.FilterInPlace(ref threshold, static (in int x, ref int min) => x >= min);
        CollectionAssert.AreEqual(new[] { 5, 4, 3, 2, 2 }, small.ToArray());

        small.Truncate(3);
        CollectionAssert.AreEqual(new[] { 5, 4, 3 }, small.ToArray());

        // Large (Array.Sort fallback path > 32)
        SmallList4<int> large = default;
        for (var i = 50; i >= 1; --i)
            large.Add(i);
        large.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(Enumerable.Range(1, 50).ToArray(), large.ToArray());

        large.FilterInPlace(static x => x % 10 == 0);
        CollectionAssert.AreEqual(new[] { 10, 20, 30, 40, 50 }, large.ToArray());
    }

    [Test]
    public void SmallMap_TryAdd_TryRemoveOutValue_and_SmallSet_heap_work()
    {
        SmallMap4<string, int, StringIgnoreCaseEq> map = default;
        Assert.IsTrue(map.TryAdd("Alpha", 1));
        Assert.IsFalse(map.TryAdd("ALPHA", 999));
        Assert.AreEqual(1, map.GetValueOrDefault("alpha"));

        Assert.IsTrue(map.TryRemove("alpha", out var removed));
        Assert.AreEqual(1, removed);
        Assert.IsFalse(map.TryRemove("alpha", out _));
        Assert.AreEqual(0, map.Count);

        SmallSet<long, LongEq> set = default;
        Assert.AreEqual(0, set.Count);
        for (long i = 0; i < 20; ++i)
            Assert.IsTrue(set.Add(i * 1_000_000_000_000L));
        Assert.IsFalse(set.Add(5_000_000_000_000L));
        Assert.AreEqual(20, set.Count);
        Assert.AreEqual(20, set.ToArray().Length);
    }

    [Test]
    public void ImHashMap_and_PartitionedHashMap_IEq_unification_works_including_collisions()
    {
        // Normal StringIgnoreCaseEq
        var map = ImHashMap<string, int>.Empty;
        var eq = default(StringIgnoreCaseEq);
        map = map.AddOrUpdate("Hello", 1, eq);
        map = map.AddOrUpdate("World", 2, eq);
        Assert.IsTrue(map.Contains("hello", eq));
        Assert.AreEqual(1, map.GetValueOrDefault("HELLO", eq));
        Assert.IsTrue(map.TryFind("world", out var w, eq));
        Assert.AreEqual(2, w);

        // AddOrKeep preserves existing
        map = map.AddOrKeep("HELLO", 99, eq);
        Assert.AreEqual(1, map.GetValueOrDefault("hello", eq));

        // Update + Remove
        map = map.Update("hello", 10, eq);
        Assert.AreEqual(10, map.GetValueOrDefault("Hello", eq));
        map = map.Remove("WORLD", eq);
        Assert.IsFalse(map.Contains("world", eq));

        // Heavy hash collisions with custom IEq
        var cmap = ImHashMap<string, int>.Empty;
        var ceq = default(CollidingStringIgnoreCaseEq);
        cmap = cmap.AddOrUpdate("One", 1, ceq);
        cmap = cmap.AddOrUpdate("Two", 2, ceq);
        cmap = cmap.AddOrUpdate("Three", 3, ceq);
        cmap = cmap.AddOrUpdate("two", 20, ceq);
        Assert.AreEqual(3, cmap.Count());
        Assert.AreEqual(20, cmap.GetValueOrDefault("TWO", ceq));
        Assert.AreEqual(1, cmap.GetValueOrDefault("one", ceq));
        cmap = cmap.Remove("THREE", ceq);
        Assert.AreEqual(2, cmap.Count());
        Assert.IsFalse(cmap.Contains("three", ceq));

        // PartitionedHashMap with TEq
        var parts = PartitionedHashMap.CreateEmpty<string, int>();
        parts.AddOrUpdate("Foo", 7, eq);
        parts.AddOrKeep("FOO", 99, eq);
        Assert.AreEqual(7, parts.GetValueOrDefault("foo", eq));
        Assert.IsTrue(parts.TryFind("FOO", out var fv, eq));
        Assert.AreEqual(7, fv);

        // RefEq + UpdateToDefaultByReferenceEquals + RemoveByReferenceEquals
        var k1 = new object();
        var k2 = new object();
        var rmap = ImHashMap<object, string>.Empty
            .AddOrUpdateByReferenceEquals(k1, "a")
            .AddOrUpdateByReferenceEquals(k2, "b");
        rmap = rmap.UpdateToDefaultByReferenceEquals(k1.GetHashCode(), k1);
        Assert.IsNull(rmap.GetValueOrDefaultByReferenceEquals(k1));
        rmap = rmap.RemoveByReferenceEquals(k2);
        Assert.IsFalse(rmap.Contains(k2.GetHashCode(), k2, default(ObjectRefEq<object>)));
    }

    private struct Byte3
    {
        public byte A, B, C;
        public Byte3(byte a, byte b, byte c) { A = a; B = b; C = c; }
    }

    [Test]
    public void Stack64_and_SmallList32_SmallList64_work_across_boundaries()
    {
        // Stack64 with odd-sized struct and reference type
        Stack64<Byte3> sb = default;
        Stack64<string> ss = default;
        for (var i = 0; i < 64; ++i)
        {
            sb[i] = new Byte3((byte)i, (byte)(i + 1), (byte)(i + 2));
            ss[i] = "s" + i;
        }
        for (var i = 0; i < 64; ++i)
        {
            var b = sb.GetSurePresentRef(i);
            Assert.AreEqual((byte)i, b.A);
            Assert.AreEqual((byte)(i + 2), b.C);
            Assert.AreEqual("s" + i, ss[i]);
        }
        Assert.Throws<IndexOutOfRangeException>(() => _ = sb[-1]);
        Assert.Throws<IndexOutOfRangeException>(() => _ = sb[64]);
#if NET8_0_OR_GREATER
        Assert.AreEqual(64, sb.AsSpan().Length);
        Assert.AreEqual("s63", ss.AsSpan()[63]);
#endif

        // SmallList32: stack (32) + heap overflow (50) + CopyToArray + Sort
        SmallList32<int> l32 = default;
        for (var i = 31; i >= 0; --i)
            l32.Add(i);
        Assert.AreEqual(32, l32.Count);
        Assert.IsNull(l32.List.Rest);
        l32.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(Enumerable.Range(0, 32).ToArray(), l32.ToArray());

        for (var i = 49; i >= 32; --i)
            l32.Add(i);
        Assert.AreEqual(50, l32.Count);
        Assert.IsNotNull(l32.List.Rest);
        l32.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(Enumerable.Range(0, 50).ToArray(), l32.ToArray());

        // SmallList64: stack-only SortLarge (48 items > 32, <= 64, zero heap overflow) + overflow (80 items)
        SmallList64<int> l64 = default;
        for (var i = 47; i >= 0; --i)
            l64.Add(i);
        Assert.AreEqual(48, l64.Count);
        Assert.IsNull(l64.List.Rest);
        l64.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(Enumerable.Range(0, 48).ToArray(), l64.ToArray());

        for (var i = 79; i >= 48; --i)
            l64.Add(i);
        Assert.AreEqual(80, l64.Count);
        Assert.IsNotNull(l64.List.Rest);
        l64.Sort(default(DefaultCompare<int>));
        CollectionAssert.AreEqual(Enumerable.Range(0, 80).ToArray(), l64.ToArray());

        l64.FilterInPlace(static x => x % 10 == 0);
        CollectionAssert.AreEqual(new[] { 0, 10, 20, 30, 40, 50, 60, 70 }, l64.ToArray());
        l64.Clear();
        Assert.AreEqual(0, l64.Count);
    }

    [Test]
    public void SmallMap32_SmallMap64_SingleArray_and_SmallSet32_64_work_across_simd_and_heap_boundaries()
    {
        // Specifically verify SIMD masks at exact boundary counts: 1, 31, 32, 33, 63, 64, 65, 130
        SmallMap32<int, string, IntEq> m32 = default;
        SmallMap32SingleArray<int, string, IntEq> m32s = default;
        SmallMap64<int, string, IntEq> m64 = default;
        SmallMap64SingleArray<int, string, IntEq> m64s = default;
        SmallMap4SingleArray<int, string, IntEq> m4s = default;
        SmallMap8SingleArray<int, string, IntEq> m8s = default;
        SmallSet32<int, IntEq> s32 = default;
        SmallSet64<int, IntEq> s64 = default;

        for (var i = 0; i < 130; ++i)
        {
            var val = "v" + i;
            Assert.IsTrue(m32.TryAdd(i, val));
            Assert.IsTrue(m32s.TryAdd(i, val));
            Assert.IsTrue(m64.TryAdd(i, val));
            Assert.IsTrue(m64s.TryAdd(i, val));
            Assert.IsTrue(m4s.TryAdd(i, val));
            Assert.IsTrue(m8s.TryAdd(i, val));
            Assert.IsTrue(s32.Add(i));
            Assert.IsTrue(s64.Add(i));

            // Check stack vs heap boundary invariants
            if (i < 32)
            {
                Assert.IsNull(m32.Map.PackedMetadata);
                Assert.IsNull(s32.Set.PackedMetadata);
            }
            if (i < 64)
            {
                Assert.IsNull(m64.Map.PackedMetadata);
                Assert.IsNull(s64.Set.PackedMetadata);
            }

            // At critical boundary counts, verify every inserted key hits and absent keys miss
            if (i == 0 || i == 30 || i == 31 || i == 32 || i == 62 || i == 63 || i == 64 || i == 129)
            {
                for (var j = 0; j <= i; ++j)
                {
                    var expected = "v" + j;
                    Assert.AreEqual(expected, m32.GetValueOrDefault(j));
                    Assert.AreEqual(expected, m32s.GetValueOrDefault(j));
                    Assert.AreEqual(expected, m64.GetValueOrDefault(j));
                    Assert.AreEqual(expected, m64s.GetValueOrDefault(j));
                    Assert.AreEqual(expected, m4s.GetValueOrDefault(j));
                    Assert.AreEqual(expected, m8s.GetValueOrDefault(j));
                    Assert.IsTrue(s32.Contains(j));
                    Assert.IsTrue(s64.Contains(j));
                }
                Assert.IsFalse(m32.ContainsKey(i + 1));
                Assert.IsFalse(m64.ContainsKey(i + 1));
                Assert.IsFalse(s32.Contains(i + 1));
                Assert.IsFalse(s64.Contains(i + 1));
            }
        }

        // Verify TryRemove on stack for SmallMap32 and SmallMap64 with colliding hashes
        SmallMap32<int, int, TinyHashEq> cm32 = default;
        SmallMap64<int, int, TinyHashEq> cm64 = default;
        for (var i = 0; i < 64; ++i)
        {
            if (i < 32) cm32.AddOrUpdate(i, i * 10);
            cm64.AddOrUpdate(i, i * 10);
        }
        Assert.IsNull(cm32.Map.PackedMetadata);
        Assert.IsNull(cm64.Map.PackedMetadata);
        Assert.IsTrue(cm32.TryRemove(31, out var r31) && r31 == 310);
        Assert.IsFalse(cm32.ContainsKey(31));
        Assert.AreEqual(31, cm32.Count);
        Assert.IsTrue(cm64.TryRemove(63, out var r63) && r63 == 630);
        Assert.IsTrue(cm64.TryRemove(0, out var r0) && r0 == 0);
        Assert.IsFalse(cm64.ContainsKey(63));
        Assert.IsFalse(cm64.ContainsKey(0));
        Assert.AreEqual(62, cm64.Count);
        Assert.AreEqual(320, cm64.GetValueOrDefault(32));
        Assert.AreEqual(620, cm64.GetValueOrDefault(62));

        // Verify TryRemove on heap + ToArray
        Assert.IsTrue(m64.TryRemove(64, out var rem64) && rem64 == "v64");
        Assert.IsFalse(m64.ContainsKey(64));
        Assert.AreEqual(129, m64.Count);
        Assert.AreEqual(130, s64.ToArray().Length);
        Assert.IsTrue(s64.TryRemove(63));
        Assert.AreEqual(129, s64.Count);
    }
}
