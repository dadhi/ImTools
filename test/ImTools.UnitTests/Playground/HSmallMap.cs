#nullable disable
#if NET8_0_OR_GREATER
#define SUPPORTS_UNSAFE
#define SUPPORTS_CREATE_SPAN
#endif

namespace ImTools;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
#if NET7_0_OR_GREATER
using System.Numerics;
using System.Runtime.Intrinsics;
#endif

#region HSmallMap

/// <summary>Configuration and the tools for the SmallMap and friends</summary>
public static class HSmallMap
{
    internal const byte MinFreeCapacityShift = 3; // e.g. for the capacity 16: 16 >> 3 => 2, 12.5% of the free hash slots (it does not mean the entries free slot)
    internal const byte MinCapacityBits = 3; // 1 << 3 == 8

    /// <summary>Upper hash bits spent on storing the probes, e.g. 5 bits mean 31 probes max.</summary>
    public const byte MaxProbeBits = 5;
    internal const byte MaxProbeCount = (1 << MaxProbeBits) - 1;
    internal const byte ProbeCountShift = 32 - MaxProbeBits;
    internal const int HashAndIndexMask = ~(MaxProbeCount << ProbeCountShift);
    internal const int HashAndIndexMaskWithIndex = HashAndIndexMask | MaxProbeCount;

    /// <summary>Creates the map with the <see cref="SingleArrayEntries{K, V, TEq}"/> storage</summary>
    [MethodImpl((MethodImplOptions)256)]
    public static HSmallMap<K, V, TEq, HSmallMap.SingleArrayEntries<K, V, TEq>> New<K, V, TEq>(byte capacityBitShift = 0)
        where TEq : struct, IEq<K> =>
        new HSmallMap<K, V, TEq, HSmallMap.SingleArrayEntries<K, V, TEq>>(capacityBitShift);

    /// <summary>Creates the map with the <see cref="ChunkedArrayEntries{K, V, TEq}"/> storage</summary>
    [MethodImpl((MethodImplOptions)256)]
    public static HSmallMap<K, V, TEq, HSmallMap.ChunkedArrayEntries<K, V, TEq>> NewChunked<K, V, TEq>(byte capacityBitShift = 0)
        where TEq : struct, IEq<K> =>
        new HSmallMap<K, V, TEq, HSmallMap.ChunkedArrayEntries<K, V, TEq>>(capacityBitShift);

    /// <summary>Holds a single entry consisting of key and value. 
    /// Value may be set or changed but the key is set in stone (by construction).</summary>
    [DebuggerDisplay("{Key.ToString()}->{Value}")]
    public struct Entry<K, V>
    {
        /// <summary>The readonly key</summary>
        public readonly K Key;
        /// <summary>The mutable value</summary>
        public V Value;
        /// <summary>Construct with the key and default value</summary>
        public Entry(K key) => Key = key;
        /// <summary>Construct with the key and value</summary>
        public Entry(K key, V value)
        {
            Key = key;
            Value = value;
        }
    }

    /// <summary>Converts the packed hashes and entries into the human readable info for debugging visualization</summary>
    public static DebugHashItem<K, V>[] Explain<K, V, TEq, TEntries>(this HSmallMap<K, V, TEq, TEntries> map)
        where TEq : struct, IEq<K>
        where TEntries : struct, IEntries<K, V, TEq>
    {
        var hashes = map.PackedHashesAndIndexes;
        var capacity = map.Capacity;
        var indexMask = capacity - 1;

        var items = new DebugHashItem<K, V>[hashes.Length];
        for (var i = 0; i < hashes.Length; i++)
        {
            var h = hashes[i];
            if (h == 0)
                continue;

            var probe = h >>> ProbeCountShift;
            var hashIndex = ((capacity + i) - (probe - 1)) & indexMask;

            var hash = (h & HashAndIndexMask & ~indexMask) | hashIndex;
            var entryIndex = h & indexMask;

            ref var e = ref map.Entries.GetSurePresentEntryRef(entryIndex);
            var kh = default(TEq).GetHashCode(e.Key) & HashAndIndexMask;
            var heq = kh == hash;
            items[i] = new DebugHashItem<K, V> { Probe = probe, Hash = toB(hash), Index = entryIndex, HEq = heq };
        }
        return items;

        // binary representation of the `int`
        static string toB(int x) => Convert.ToString(x, 2).PadLeft(32, '0');
    }

    [MethodImpl((MethodImplOptions)256)]
#if NET7_0_OR_GREATER
    internal static ref int GetItemRef(ref int start, int distance) => ref Unsafe.Add(ref start, distance);
#else
    internal static ref int GetItemRef(ref int[] start, int distance) => ref start[distance];
#endif

    [MethodImpl((MethodImplOptions)256)]
#if NET7_0_OR_GREATER
    internal static int GetItem(ref int start, int distance) => Unsafe.Add(ref start, distance);
#else
    internal static int GetItem(ref int[] start, int distance) => start[distance];
#endif

    /// <summary>Uses Fibonacci hashing by multiplying the integer on the factor derived from the GoldenRatio</summary>
    public struct GoldenIntEq : IEq<int>
    {
        /// <summary>2^32 / phi for the Fibonacci hashing, where phi is the golden ratio ~1.61803</summary>
        public const uint GoldenRatio32 = 2654435769;

        /// <inheritdoc />
        [MethodImpl((MethodImplOptions)256)]
        public int GetTombstone() => int.MinValue;

        /// <inheritdoc />
        [MethodImpl((MethodImplOptions)256)]
        public bool Equals(int x, int y) => x == y;

        /// <inheritdoc />
        [MethodImpl((MethodImplOptions)256)]
        public int GetHashCode(int key) => (int)(key * GoldenRatio32) >>> MaxProbeBits;
    }

    // todo: @improve can we move the Entry into the type parameter to configure and possibly save the memory e.g. for the sets? 
    /// <summary>Abstraction to configure your own entries data structure. Check the derived types for the examples</summary>
    public interface IEntries<K, V, TEq> where TEq : IEq<K>
    {
        /// <summary>Initializes the entries storage to the specified capacity via the number of <paramref name="capacityBitShift"/> bits in the capacity</summary>
        void Init(byte capacityBitShift);

        /// <summary>Returns the actual number of the stored entries</summary>
        int GetCount();

        /// <summary>Returns the reference to entry by its index, index should map to the present/non-removed entry</summary>
        ref Entry<K, V> GetSurePresentEntryRef(int index);

        /// <summary>Adds the entry with the key at the "end" of entries so the order of addition is preserved.</summary>
        ref V AppendEntryAndGetValueRef(K key);

        /// <summary>Marks the entry as removed `TEq.GetTombstone` or removes it and frees the memory if possible.</summary>
        void SetTombstoneOrRemoveSurePresentEntry(int index);
    }

    internal const int MinEntriesCapacity = 2;

    /// <summary>Stores the entries in a single dynamically reallocated array</summary>
    public struct SingleArrayEntries<K, V, TEq> : IEntries<K, V, TEq> where TEq : struct, IEq<K>
    {
        int _entryCount;
        internal Entry<K, V>[] _entries;

        /// <inheritdoc/>
        public void Init(byte capacityBitShift) =>
            _entries = new Entry<K, V>[1 << capacityBitShift];

        /// <inheritdoc/>
        [MethodImpl((MethodImplOptions)256)]
        public int GetCount() => _entryCount;

        /// <inheritdoc/>
        [MethodImpl((MethodImplOptions)256)]
        public ref Entry<K, V> GetSurePresentEntryRef(int index)
        {
#if NET7_0_OR_GREATER
            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_entries), index);
#else
            return ref _entries[index];
#endif
        }

        /// <inheritdoc/>
        [MethodImpl((MethodImplOptions)256)]
        public ref V AppendEntryAndGetValueRef(K key)
        {
            var index = _entryCount;
            if (index == 0)
                _entries = new Entry<K, V>[MinEntriesCapacity];
            else if (index == _entries.Length)
            {
#if DEBUG
                Debug.WriteLine($"[AllocateEntries] Resize entries: {index} -> {index << 1}");
#endif
                Array.Resize(ref _entries, index << 1);
            }
#if NET7_0_OR_GREATER
            ref var e = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_entries), index);
#else
            ref var e = ref _entries[index];
#endif
            ++_entryCount;
            e = new(key);
            return ref e.Value;
        }

        /// <summary>Tombstones the entry key</summary>
        [MethodImpl((MethodImplOptions)256)]
        public void SetTombstoneOrRemoveSurePresentEntry(int index)
        {
            GetSurePresentEntryRef(index) = new(default(TEq).GetTombstone());
            --_entryCount;
        }
    }

    // todo: @improve make it configurable
    /// <summary>The capacity of chunk in bits for <see cref="ChunkedArrayEntries{K, V, TEq}"/></summary>
    public const byte ChunkCapacityBitShift = 8; // 8 bits == 256
    internal const int ChunkCapacity = 1 << ChunkCapacityBitShift;
    // 0b11111111 == 255, so the mask for the capacity is 255
    internal const int ChunkCapacityMask = ChunkCapacity - 1;

    // todo: @perf recently (07-2025) a similar data structure was presented on BestSoftwareConference and 
    // has name Xar (extendible growable array with the stable references). 
    // I can implement O(1) random access by precalculating starting offsets of each chunk then using SIMD to compare the input index against offsets,
    // e.g. `var offsets = Vector256.Create<ushort>(16, 16+32, 16+32+64, 16+32+64+128,...); 
    // var matches = Vector256.ExtractMostSignificantBits(Vector256.Greater(Vector256.Create(Index), offsets));
    // var chunkIndex = BitOperations.TrailingZeroCount(matches);`
    /// <summary>The array of array buckets, where bucket is the fixed size. 
    /// It enables adding the new bucket without for the new entries without reallocating the existing data.
    /// It may allow to drop the empty bucket as well, reclaiming the memory after remove.
    /// The structure is similar to Hashed Array Tree (HAT)</summary>
    public struct ChunkedArrayEntries<K, V, TEq> : IEntries<K, V, TEq> where TEq : struct, IEq<K>
    {
        int _entryCount;
        Entry<K, V>[][] _entries;
        /// <inheritdoc/>
        public void Init(byte capacityBitShift) =>
            _entries = new[] { new Entry<K, V>[(1 << capacityBitShift) & ChunkCapacityMask] };

        /// <inheritdoc/>
        [MethodImpl((MethodImplOptions)256)]
        public int GetCount() => _entryCount;

        /// <inheritdoc/>
        [MethodImpl((MethodImplOptions)256)]
        public ref Entry<K, V> GetSurePresentEntryRef(int index)
        {
#if NET7_0_OR_GREATER
            ref var entries = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_entries), index >>> ChunkCapacityBitShift);
            return ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(entries), index & ChunkCapacityMask);
#else
            return ref _entries[index >>> ChunkCapacityBitShift][index & ChunkCapacityMask];
#endif
        }

        /// <inheritdoc/>
        public ref V AppendEntryAndGetValueRef(K key)
        {
            var index = _entryCount++;
            var bucketIndex = index >>> ChunkCapacityBitShift;
            if (bucketIndex == 0) // small count of element fit into a single array
            {
                if (index != 0)
                {
#if NET7_0_OR_GREATER
                    ref var bucket = ref MemoryMarshal.GetArrayDataReference(_entries);
#else
                    ref var bucket = ref _entries[0];
#endif
                    if (index == bucket.Length)
                        Array.Resize(ref bucket, index << 1);

#if NET7_0_OR_GREATER
                    ref var e = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(bucket), index);
#else
                    ref var e = ref bucket[index];
#endif
                    e = new(key);
                    return ref e.Value;
                }
                {
                    var bucket = new Entry<K, V>[MinEntriesCapacity];
                    _entries = new[] { bucket };
#if NET7_0_OR_GREATER
                    ref var e = ref MemoryMarshal.GetArrayDataReference(bucket);
#else
                    ref var e = ref bucket[0];
#endif
                    e = new(key);
                    return ref e.Value;
                }
            }

            if ((index & ChunkCapacityMask) != 0)
            {
                ref var e = ref GetSurePresentEntryRef(index);
                e = new(key);
                return ref e.Value;
            }
            {
                if (bucketIndex == _entries.Length)
                    Array.Resize(ref _entries, bucketIndex << 1);
#if NET7_0_OR_GREATER
                ref var bucket = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_entries), bucketIndex);
#else
                ref var bucket = ref _entries[bucketIndex];
#endif
                bucket = new Entry<K, V>[ChunkCapacity];
#if NET7_0_OR_GREATER
                ref var e = ref MemoryMarshal.GetArrayDataReference(bucket);
#else
                ref var e = ref bucket[0];
#endif
                e = new(key);
                return ref e.Value;
            }
        }

        /// <summary>Tombstones the entry key</summary>
        [MethodImpl((MethodImplOptions)256)]
        public void SetTombstoneOrRemoveSurePresentEntry(int index)
        {
            GetSurePresentEntryRef(index) = new(default(TEq).GetTombstone()); // this actually resets the value as well
            --_entryCount;
            // todo: @perf we may try to free the chunk if it is empty
        }
    }

#if DEBUG
    internal struct ProbesTracker
    {
        internal int MaxProbes;
        internal int[] Probes;

        // will output something like
        // [Add] Probes abs max = 10, curr max = 6, all = [1: 180, 2: 103, 3: 59, 4: 23, 5: 3, 6: 1]; first 4 probes are 365 out of 369
        internal void DebugOutputProbes(string label)
        {
            Probes ??= new int[1];
            Debug.Write($"[{label}] Probes abs max={MaxProbes}, curr max={Probes.Length}, all=[");
            var first4probes = 0;
            var allProbes = 0;
            for (var i = 0; i < Probes.Length; i++)
            {
                var p = Probes[i];
                Debug.Write($"{(i == 0 ? "" : ", ")}{i + 1}: {p}");
                if (i < 4)
                    first4probes += p;
                allProbes += p;
            }
            Debug.WriteLine($"]; first 4 probes are {first4probes} out of {allProbes}");
        }

        internal void DebugCollectAndOutputProbes(int probes, [CallerMemberName] string label = "")
        {
            Probes ??= new int[1];
            if (probes > Probes.Length)
            {
                if (probes > MaxProbes)
                    MaxProbes = probes;
                Array.Resize(ref Probes, probes);
                Probes[probes - 1] = 1;
                DebugOutputProbes(label);
            }
            else
                ++Probes[probes - 1];
        }

        internal void DebugReCollectAndOutputProbes(int[] packedHashes, [CallerMemberName] string label = "")
        {
            var newProbes = new int[1];
            foreach (var h in packedHashes)
            {
                if (h == 0) continue;
                var p = h >>> ProbeCountShift;
                if (p > MaxProbes)
                    MaxProbes = p;
                if (p > newProbes.Length)
                    Array.Resize(ref newProbes, p);
                ++newProbes[p - 1];
            }
            Probes = newProbes;
            DebugOutputProbes(label);
        }

        internal void RemoveProbes(int probes)
        {
            Probes ??= new int[1];
            ref var p = ref Probes[probes - 1];
            --p;
            if (p == 0 && probes == Probes.Length)
            {
                Array.Resize(ref Probes, probes - 1);
                if (MaxProbes == probes)
                    --MaxProbes;
            }
        }
    }
#endif
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
    public struct DebugHashItem<K, V>
    {
        public int Probe;
        public string Hash;
        public int Index;
        public bool IsEmpty => Probe == 0;
        public bool HEq;

        public override string ToString() => IsEmpty ? "empty" : $"{Probe}|{Hash}|{Index}";
    }

    public class DebugProxy<K, V, TEq, TEntries>
        where TEq : struct, IEq<K>
        where TEntries : struct, IEntries<K, V, TEq>
    {
        private readonly HSmallMap<K, V, TEq, TEntries> _map;
        internal DebugProxy(HSmallMap<K, V, TEq, TEntries> map) => _map = map;
        public DebugHashItem<K, V>[] PackedHashes => _map.Explain();
        public TEntries Entries => _map.Entries;
    }
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
}

// todo: @improve ? how/where to add SIMD to improve CPU utilization but not losing perf for smaller sizes
// todo: @perf In case of using RefEq it might be faster for the small map to lookup by comparing entry key instead of reaching for hash
// todo: @perf We may additionally implement the Enumerator for the Entries or just expose the array for the SingleArrayEntries to allow fastest iteration without checks for Removed! entries (if you have knowledge the nothing is removed ever).
// todo: @perf ...related to the Enumerator above, another option is to expose GetIncludingRemovedEntriesEnumerator() on the map itself

/// <summary>
/// Fast and less-allocating hash map without thread safety nets. Please measure it in your own use case before use.
/// It is configurable in regard of hash calculation/equality via `TEq` type parameter and 
/// in regard of key-value storage via `TEntries` type parameter.
/// 
/// Details:
/// - Implemented as a struct so that the empty/default map does not allocate on heap
/// - Hashes and key-values are the separate collections enabling better cash locality and faster performance (data-oriented design)
/// - No SIMD for now to avoid complexity and costs for the smaller maps, so the map is more fit for the smaller sizes.
/// - Provides the "stable" enumeration of the entries in the added order
/// - The TryRemove method removes the hash but replaces the key-value entry with the tombstone key and the default value.
/// For instance, for the `RefEq` the tombstone is <see langword="null"/>. You may redefine it in the `IEq{K}.GetTombstone()` implementation.
/// 
/// </summary>
[DebuggerTypeProxy(typeof(HSmallMap.DebugProxy<,,,>))]
[DebuggerDisplay("Count={Count}")]
public struct HSmallMap<K, V, TEq, TEntries> : IReadOnlyCollection<HSmallMap.Entry<K, V>>
    where TEq : struct, IEq<K>
    where TEntries : struct, HSmallMap.IEntries<K, V, TEq>
{
#if DEBUG
    HSmallMap.ProbesTracker _dbg;
#endif
    private int _indexMask;

    // The _packedHashesAndIndexes elements are of `Int32` with the bits split as following:
    // 00010|000...110|01101
    // |     |         |- The index into the _entries structure, 0-based. The index bit count (indexMask) is the hashes capacity - 1.
    // |     |         | This part of the erased hash is used to get the ideal index into the hashes array, so later this part of hash may be restored from the hash index and its probes.
    // |     |- The remaining middle bits of the original hash
    // |- 5 (MaxProbeBits) high bits of the Probe count, with the minimal value of b00001 indicating the non-empty slot.
    private int[] _packedHashesAndIndexes;

#pragma warning disable IDE0044 // it tries to make the _entries readonly but they should stay modifiable to prevent its defensive struct copying  
#pragma warning disable CS0649 // Field is never assigned to, and will always have its default value
    private TEntries _entries;
#pragma warning restore CS0649
#pragma warning restore IDE0044

    /// <summary>The capacity</summary>
    public int Capacity => _indexMask + 1;

    /// <summary>Access to the hashes and indexes</summary>
    public int[] PackedHashesAndIndexes => _packedHashesAndIndexes;

    /// <summary>Number of entries in the map</summary>
    public int Count => _entries.GetCount();

    /// <summary>Access to the key-value entries</summary>
    public TEntries Entries => _entries;

    /// <summary>Capacity calculates as `1 leftShift capacityBitShift`</summary>
    public HSmallMap(byte capacityBitShift)
    {
        capacityBitShift = capacityBitShift < HSmallMap.MinCapacityBits ? HSmallMap.MinCapacityBits : capacityBitShift;
        _indexMask = (1 << capacityBitShift) - 1;

        // the overflow tail to the hashes is the size of log2N where N==capacityBitShift, 
        // it is probably fine to have the check for the overflow of capacity because it will be mis-predicted only once at the end of loop (it even rarely for the lookup)
        _packedHashesAndIndexes = new int[1 << capacityBitShift];
        _entries.Init(capacityBitShift);
    }

#if NET7_0_OR_GREATER
    internal static readonly Vector256<int> InitialProbesVec = Vector256.Create(1, 2, 3, 4, 5, 6, 7, 8);
    internal static readonly Vector256<int> VectorSizeVec = Vector256.Create(8);
#endif

    // todo: @wip @remove
    /// <summary>Lookup for the key and get the associated value if the key is found</summary>
    [MethodImpl((MethodImplOptions)256)]
    public bool TryGetValue_SIMD(K key, out V value)
    {
        if (_packedHashesAndIndexes != null)
        {
            var hash = default(TEq).GetHashCode(key);

            var indexMask = _indexMask;
            var hashMiddleMask = HSmallMap.HashAndIndexMask & ~indexMask;
            var hashMiddle = hash & hashMiddleMask;
            var hashIndex = hash & indexMask;

#if NET7_0_OR_GREATER
            if (Vector256.IsHardwareAccelerated)
            {
                var hashesAndIndexesVec = MemoryMarshal.Cast<int, Vector256<int>>(_packedHashesAndIndexes.AsSpan());

                var vIndexMask = indexMask >> 3;
                var vIndex = hashIndex >> 3;

                // Adjust probes if starting index is not aligned to 8
                // e.g. if hashIndex = 1 -> V(0, 1, 2, 3, 4, 5, 6, 7) to V(-1, 0, 1, 2, 3, 4, 5, 6)
                var expectedProbeVec = Vector256.Subtract(InitialProbesVec, Vector256.Create(hashIndex & 7));

                while (true)
                {
                    var hVec = hashesAndIndexesVec[vIndex++ & vIndexMask];

                    // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
                    var hProbeVec = Vector256.ShiftRightLogical(hVec, HSmallMap.ProbeCountShift);
                    var probeDistanceVec = Vector256.Subtract(hProbeVec, expectedProbeVec);

                    for (var i = 0; i < Vector256<int>.Count; i++)
                    {
                        var dist = probeDistanceVec.GetElement(i);
                        if (dist == 0)
                        {
                            if ((hVec.GetElement(i) & hashMiddleMask) == hashMiddle)
                            {
                                ref var e = ref _entries.GetSurePresentEntryRef(hVec.GetElement(i) & indexMask);
                                if (default(TEq).Equals(e.Key, key))
                                {
                                    value = e.Value;
                                    return true;
                                }
                            }
                        }
                        else if (dist < 0)
                        {
                            value = default;
                            return false;
                        }
                    }

                    // e.g. V(-1, 0, 1, 2, 3, 4, 5, 6) + 8 -> V(7, 8, 9, 10, 11, 12, 13, 14)
                    expectedProbeVec = Vector256.Add(expectedProbeVec, VectorSizeVec);
                }
            }
#endif
#if NET7_0_OR_GREATER
            ref var hashesAndIndexes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
#else
            var hashesAndIndexes = _packedHashesAndIndexes;
#endif

            var h = HSmallMap.GetItem(ref hashesAndIndexes, hashIndex);

            // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
            var probe = 1;
            while (true)
            {
                var probeDistance = (h >>> HSmallMap.ProbeCountShift) - probe;
                if (probeDistance == 0)
                {
                    if ((h & hashMiddleMask) == hashMiddle)
                    {
                        ref var e = ref _entries.GetSurePresentEntryRef(h & indexMask);
                        if (default(TEq).Equals(e.Key, key))
                        {
                            value = e.Value;
                            return true;
                        }
                    }
                }
                else if (probeDistance < 0)
                    break;

                h = HSmallMap.GetItem(ref hashesAndIndexes, ++hashIndex & indexMask);
                ++probe;
            }
        }

        value = default;
        return false;
    }

    /// <summary>Lookup for the key and get the associated value if the key is found</summary>
    [MethodImpl((MethodImplOptions)256)]
    public bool TryGetValue(K key, out V value)
    {
        if (_packedHashesAndIndexes != null)
        {
            var hash = default(TEq).GetHashCode(key);

            var indexMask = _indexMask;
            var hashMiddleMask = HSmallMap.HashAndIndexMask & ~indexMask;
            var hashMiddle = hash & hashMiddleMask;
            var hashIndex = hash & indexMask;

#if NET7_0_OR_GREATER
            ref var hashesAndIndexes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
#else
            var hashesAndIndexes = _packedHashesAndIndexes;
#endif

            var h = HSmallMap.GetItem(ref hashesAndIndexes, hashIndex);

            // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
            var probe = 1;
            while (true)
            {
                var probeDistance = (h >>> HSmallMap.ProbeCountShift) - probe;
                if (probeDistance == 0)
                {
                    if ((h & hashMiddleMask) == hashMiddle)
                    {
                        ref var e = ref _entries.GetSurePresentEntryRef(h & indexMask);
                        if (default(TEq).Equals(e.Key, key))
                        {
                            value = e.Value;
                            return true;
                        }
                    }
                }
                else if (probeDistance < 0)
                    break;

                h = HSmallMap.GetItem(ref hashesAndIndexes, ++hashIndex & indexMask);
                ++probe;
            }
        }

        value = default;
        return false;
    }

    /// <summary>Lookup for the key and get the associated value or the default value if the key is not found</summary>
    [MethodImpl((MethodImplOptions)256)]
    public V GetValueOrDefault(K key, V defaultValue = default) =>
        TryGetValue(key, out var value) ? value : defaultValue;

    /// <summary>Find and return the index of the `key` in the `TEntries`. If not found return `-1`.
    /// Then you may use method `GetSurePresentValueRef` to access and modify the value in-place!
    /// The approach differs from the `GetOrAddValueRef` because it does not add the new entry if the key is missing.</summary>
    [MethodImpl((MethodImplOptions)256)]
    public int GetEntryIndex(K key)
    {
        if (_packedHashesAndIndexes != null)
        {
            var hash = default(TEq).GetHashCode(key);

            var indexMask = _indexMask;
            var hashMiddleMask = HSmallMap.HashAndIndexMask & ~indexMask;
            var hashMiddle = hash & hashMiddleMask;
            var hashIndex = hash & indexMask;

#if NET7_0_OR_GREATER
            ref var hashesAndIndexes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
#else
            var hashesAndIndexes = _packedHashesAndIndexes;
#endif

            var h = HSmallMap.GetItem(ref hashesAndIndexes, hashIndex);

            // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
            var probes = 1;
            while ((h >>> HSmallMap.ProbeCountShift) >= probes)
            {
                // 2. For the equal probes check for equality the hash middle part, and update the entry if the keys are equal too 
                if (((h >>> HSmallMap.ProbeCountShift) == probes) & ((h & hashMiddleMask) == hashMiddle))
                {
                    ref var e = ref _entries.GetSurePresentEntryRef(h & indexMask);
                    if (default(TEq).Equals(e.Key, key))
                        return h & indexMask;
                }

                h = HSmallMap.GetItem(ref hashesAndIndexes, ++hashIndex & indexMask);
                ++probes;
            }
        }
        return -1;
    }

    /// <summary>Allows to access and modify the present value in-place</summary>
    [MethodImpl((MethodImplOptions)256)]
    public ref V GetSurePresentValueRef(int index) =>
        ref _entries.GetSurePresentEntryRef(index).Value;

    /// <summary>Returns true if the map contains the `key`</summary>
    [MethodImpl((MethodImplOptions)256)]
    public bool Contains(K key) => GetEntryIndex(key) != -1;

    /// <summary>Gets the reference to the existing value of the provided key, or the default value to set for the newly added key.</summary>
    [MethodImpl((MethodImplOptions)256)]
    public ref V GetOrAddValueRef(K key)
    {
        var hash = default(TEq).GetHashCode(key);

        var indexMask = _indexMask;
        var entryCount = _entries.GetCount();

        // if the free space is less than 1/8 of capacity (12.5%) then Resize
        if (indexMask - entryCount <= (indexMask >>> HSmallMap.MinFreeCapacityShift))
            indexMask = ResizeHashes(indexMask);

        var hashMiddleMask = HSmallMap.HashAndIndexMask & ~indexMask; // todo: @perf put in its own field to avoid the redundant calculation
        var hashMiddle = hash & hashMiddleMask;
        var hashIndex = hash & indexMask;

#if NET7_0_OR_GREATER
        ref var hashesAndIndexes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
#else
        var hashesAndIndexes = _packedHashesAndIndexes;
#endif
        ref var h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, hashIndex);

        // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
        var probes = 1;
        while ((h >>> HSmallMap.ProbeCountShift) >= probes)
        {
            // 2. For the equal probes check for equality the hash middle part, and update the entry if the keys are equal too 
            if (((h >>> HSmallMap.ProbeCountShift) == probes) & ((h & hashMiddleMask) == hashMiddle))
            {
                ref var e = ref _entries.GetSurePresentEntryRef(h & indexMask);
#if DEBUG
                Debug.WriteLine($"[Add] Probes and Hash parts are matching: probes {probes}, new key:`{key}` with matched hash of key:`{e.Key}`");
#endif
                if (default(TEq).Equals(e.Key, key))
                    return ref e.Value;
            }
            h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, ++hashIndex & indexMask);
            ++probes;
        }

        // 3. We did not find the hash and therefore the key, so insert the new entry
        var hRobinHooded = h;
        h = (probes << HSmallMap.ProbeCountShift) | hashMiddle | entryCount; // old entryCount is the new index of the added hash
#if DEBUG
        _dbg.DebugCollectAndOutputProbes(probes, "Add");
#endif
        // 4. If the robin hooded hash is empty then we stop
        // 5. Otherwise we steal the slot with the smaller probes
        probes = hRobinHooded >>> HSmallMap.ProbeCountShift;
        while (hRobinHooded != 0)
        {
            h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, ++hashIndex & indexMask);
            if ((h >>> HSmallMap.ProbeCountShift) < ++probes)
            {
#if DEBUG
                if (h != 0)
                    _dbg.RemoveProbes(h >>> HSmallMap.ProbeCountShift);
                _dbg.DebugCollectAndOutputProbes(probes, "Add-RH");
#endif
                var tmp = h;
                h = (probes << HSmallMap.ProbeCountShift) | (hRobinHooded & HSmallMap.HashAndIndexMask);

                hRobinHooded = tmp;
                probes = hRobinHooded >>> HSmallMap.ProbeCountShift;
            }
        }
        return ref _entries.AppendEntryAndGetValueRef(key);
    }

    /// <summary>Same as `GetOrAddValueRef` but provides the value to add or override for the existing key</summary>
    [MethodImpl((MethodImplOptions)256)]
    public void AddOrUpdate(K key, in V value) =>
        GetOrAddValueRef(key) = value;

    /// <summary>Removes the hash and entry of the provided key or returns <see langword="false"/></summary>
    [MethodImpl((MethodImplOptions)256)]
    public bool TryRemove(K key)
    {
        var hash = default(TEq).GetHashCode(key);

        var indexMask = _indexMask;
        var hashMiddleMask = ~indexMask & HSmallMap.HashAndIndexMask;
        var hashMiddle = hash & hashMiddleMask;
        var hashIndex = hash & indexMask;

#if NET7_0_OR_GREATER
        ref var hashesAndIndexes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
#else
        var hashesAndIndexes = _packedHashesAndIndexes;
#endif
        ref var h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, hashIndex);

        var removed = false;

        // 1. Skip over hashes with the bigger and equal probes. The hashes with bigger probes overlapping from the earlier ideal positions
        var probes = 1;
        while ((h >>> HSmallMap.ProbeCountShift) >= probes)
        {
            // 2. For the equal probes check for equality the hash middle part, and update the entry if the keys are equal too 
            if (((h >>> HSmallMap.ProbeCountShift) == probes) & ((h & hashMiddleMask) == hashMiddle))
            {
                ref var e = ref _entries.GetSurePresentEntryRef(h & indexMask);
                if (default(TEq).Equals(e.Key, key))
                {
                    _entries.SetTombstoneOrRemoveSurePresentEntry(h & indexMask);
                    removed = true;
                    h = 0;
#if DEBUG
                    _dbg.RemoveProbes(probes);
#endif
                    break;
                }
            }
            h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, ++hashIndex & indexMask);
            ++probes;
        }

        if (!removed)
            return false;

        var emptiedIndex = hashIndex & indexMask;
        ref var emptied = ref h;
        h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, ++hashIndex & indexMask);

        // move the next hash into the emptied slot until the next hash is empty or ideally positioned (hash is 0 or probe is 1)
        while ((h >>> HSmallMap.ProbeCountShift) > 1)
        {
            // Decrease the probe count by one cause we moving the hash closer to the ideal index
            emptied = (((h >>> HSmallMap.ProbeCountShift) - 1) << HSmallMap.ProbeCountShift) | (h & HSmallMap.HashAndIndexMask);
            h = 0;

            emptied = ref h;
            h = ref HSmallMap.GetItemRef(ref hashesAndIndexes, ++hashIndex & indexMask);
        }
        return true;
    }

    internal int ResizeHashes(int indexMask)
    {
        if (indexMask == 0)
        {
            _indexMask = (1 << HSmallMap.MinCapacityBits) - 1;
            _packedHashesAndIndexes = new int[1 << HSmallMap.MinCapacityBits];
#if DEBUG
            Debug.WriteLine($"[ResizeHashes] new empty hashes {_indexMask + 1} -> {_packedHashesAndIndexes.Length}");
#endif
            return _indexMask;
        }

        var oldCapacity = indexMask + 1;
        var newHashAndIndexMask = HSmallMap.HashAndIndexMask & ~oldCapacity;
        var newIndexMask = (indexMask << 1) | 1;

        var newHashesAndIndexes = new int[oldCapacity << 1];

#if NET7_0_OR_GREATER
        ref var newHashes = ref MemoryMarshal.GetArrayDataReference(newHashesAndIndexes);
        ref var oldHashes = ref MemoryMarshal.GetArrayDataReference(_packedHashesAndIndexes);
        var oldHash = oldHashes;
#else
        var newHashes = newHashesAndIndexes;
        var oldHashes = _packedHashesAndIndexes;
        var oldHash = oldHashes[0];
#endif
        // Overflow segment is wrapped-around hashes
        // and! the hashes at the beginning robin hooded by the wrapped-around hashes
        var i = 0;
        while ((oldHash >>> HSmallMap.ProbeCountShift) > 1)
            oldHash = HSmallMap.GetItem(ref oldHashes, ++i);

        var oldCapacityWithOverflowSegment = i + oldCapacity;
        while (true)
        {
            if (oldHash != 0)
            {
                // get the new hash index from the old one with the next bit equal to the `oldCapacity`
                var indexWithNextBit = (oldHash & oldCapacity) | (((i + 1) - (oldHash >>> HSmallMap.ProbeCountShift)) & indexMask);

                // no need for robin-hooding because we already did it for the old hashes and 
                // now just sparcing the hashes into the new array which are already in order
                var probes = 1;
                ref var newHash = ref HSmallMap.GetItemRef(ref newHashes, indexWithNextBit);
                while (newHash != 0)
                {
                    newHash = ref HSmallMap.GetItemRef(ref newHashes, ++indexWithNextBit & newIndexMask);
                    ++probes;
                }
                newHash = (probes << HSmallMap.ProbeCountShift) | (oldHash & newHashAndIndexMask);
            }

            if (++i >= oldCapacityWithOverflowSegment)
                break;

            oldHash = HSmallMap.GetItem(ref oldHashes, i & indexMask);
        }
#if DEBUG
        Debug.WriteLine($"[ResizeHashes] {oldCapacity} -> {newHashesAndIndexes.Length}");
        _dbg.DebugReCollectAndOutputProbes(newHashesAndIndexes);
#endif

        _indexMask = _indexMask << 1 | 1;
        _packedHashesAndIndexes = newHashesAndIndexes;
        return newIndexMask;
    }

    /// <inheritdoc />
    [MethodImpl((MethodImplOptions)256)]
    public Enumerator GetEnumerator() => new(_entries); // prevents the boxing of the enumerator struct

    /// <inheritdoc />
    IEnumerator<HSmallMap.Entry<K, V>> IEnumerable<HSmallMap.Entry<K, V>>.GetEnumerator() => GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Enumerator of the entries in the order of their addition to the map</summary>
    public struct Enumerator : IEnumerator<HSmallMap.Entry<K, V>>
    {
        private int _index;
        private HSmallMap.Entry<K, V> _current;
        private readonly TEntries _entries;
        private int _countIncludingRemoved;
        internal Enumerator(TEntries entries)
        {
            _index = 0;
            _current = default;
            _entries = entries;
            _countIncludingRemoved = entries.GetCount();
        }

        /// <summary>Move to the next entry in the order of their addition to the map</summary>
        [MethodImpl((MethodImplOptions)256)]
        public bool MoveNext()
        {
        skipRemoved:
            if (_index < _countIncludingRemoved)
            {
                ref var e = ref _entries.GetSurePresentEntryRef(_index++);
                if (!default(TEq).Equals(e.Key, default(TEq).GetTombstone()))
                {
                    _current = e;
                    return true;
                }
                ++_countIncludingRemoved;
                goto skipRemoved;
            }
            _current = default;
            return false;
        }

        /// <inheritdoc />
        public HSmallMap.Entry<K, V> Current => _current;
        object IEnumerator.Current => _current;

        void IEnumerator.Reset()
        {
            _index = 0;
            _countIncludingRemoved = _entries.GetCount();
            _current = default;
        }

        /// <inheritdoc />
        public void Dispose() { }
    }
}

#endregion
