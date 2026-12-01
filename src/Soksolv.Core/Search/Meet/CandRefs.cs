using System.Runtime.InteropServices;

namespace Soksolv.Search.Meet;

/// <summary>
/// Go's candidate reference table (fess_pull.go refPut/refGet/packRef): perimeter key of a generated (maybe never stored) child ->
/// (parent node, box index, target cell, final side), flat open addressing in native memory (first reference wins, never removed).
/// A meeting on such a child resolves by replaying the box macro from the parent.
/// </summary>
public sealed unsafe class CandRefs : IDisposable
{
    ulong* t;          // 2 words per slot: key (0 = empty), reference
    int slots;         // power of two
    int count;

    public CandRefs() { slots = 1 << 16; t = (ulong*)NativeMemory.AllocZeroed((nuint)slots * 16); }
    ~CandRefs() => Dispose();

    public long Bytes => (long)slots * 16;
    public int Count => count;
    /// <summary>Order-independent checksum of every (key, reference) pair (parity probe against the Go reference table).</summary>
    public ulong Checksum() { ulong x = 0; for (int j = 0; j < slots; j++) if (t[2 * j] != 0) x += t[2 * j] * 0x9E3779B97F4A7C15UL + t[2 * j + 1]; return x; }

    public static ulong Pack(int parent, int box, int target, int side) => (uint)parent | (ulong)box << 32 | (ulong)target << 44 | (ulong)side << 60;
    public static void Unpack(ulong r, out int parent, out int box, out int target, out int side)
    {
        parent = (int)(uint)r; box = (int)(r >> 32 & 0xFFF); target = (int)(r >> 44 & 0xFFFF); side = (int)(r >> 60 & 3);
    }

    public void Put(ulong k, ulong r)
    {
        if ((long)count * 4 >= (long)slots * 3) Grow();
        Insert(k, r);
    }

    void Insert(ulong k, ulong r)
    {
        ulong mask = (ulong)(slots - 1);
        for (ulong i = k & mask; ; i = (i + 1) & mask)
        {
            ulong x = t[2 * i];
            if (x == 0) { t[2 * i] = k; t[2 * i + 1] = r; count++; return; }
            if (x == k) return;                       // first reference wins
        }
    }

    void Grow()
    {
        var old = t; int oldSlots = slots;
        slots *= 2; t = (ulong*)NativeMemory.AllocZeroed((nuint)slots * 16); count = 0;
        for (int j = 0; j < oldSlots; j++) if (old[2 * j] != 0) Insert(old[2 * j], old[2 * j + 1]);
        NativeMemory.Free(old);
    }

    public bool TryGet(ulong k, out ulong r)
    {
        if (t == null) { r = 0; return false; }
        ulong mask = (ulong)(slots - 1);
        for (ulong i = k & mask; ; i = (i + 1) & mask)
        {
            ulong x = t[2 * i];
            if (x == 0) { r = 0; return false; }
            if (x == k) { r = t[2 * i + 1]; return true; }
        }
    }

    public void Dispose() { if (t != null) { NativeMemory.Free(t); t = null; slots = 0; count = 0; } GC.SuppressFinalize(this); }
}
