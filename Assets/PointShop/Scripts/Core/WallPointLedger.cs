using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Assets.PointShop.Scripts.Core
{
    // 16×16 = 256 格，正好 4 个 ulong。
    public struct WallChunkBits
    {
        public ulong W0, W1, W2, W3;
    }

    // 墙体给分账本：一个格子一辈子只给一次墙体分（仅存在于当前会话）。
    // 按 16×16 chunk 压成位图（32 字节/chunk），用 NativeHashMap 存，Burst job 里可直接读写。
    // 这样"放置 → 拆掉 → 再放"永远只能拿到第一次的分，且和放置来源（原版/蓝图/其它 mod）无关。
    // TODO(官方持久化 API): 目前不做持久化——积分本身也还没进存档，所以这里保持一致，
    // 只保留会话内的内存位图。等官方持久化 API 就绪后，把 Chunks 直接序列化进存档即可，
    // 判定逻辑（ChunkOf/TrySet/Contains）不用动。
    public static class WallPointLedger
    {
        public const int ChunkShift = 4;                          // 16 格一块
        public const int ChunkMask = (1 << ChunkShift) - 1;

        // chunk 坐标 → 位图（只在该格的墙"给过第一次分"时置位）。
        public static NativeHashMap<int2, WallChunkBits> Chunks;

        // 台账是否发生变化，主线程同步到存档实体后清掉。
        public static bool Dirty;

        public static bool IsCreated => Chunks.IsCreated;

        public static void EnsureCreated()
        {
            if (Chunks.IsCreated)
                return;
            Chunks = new NativeHashMap<int2, WallChunkBits>(1024, Allocator.Persistent);
        }

        public static void Dispose()
        {
            if (Chunks.IsCreated)
                Chunks.Dispose();
            Chunks = default;
            Dirty = false;
        }

        // ---------------- 位运算（Burst 可用） ----------------

        public static int2 ChunkOf(int2 cell) => new(cell.x >> ChunkShift, cell.y >> ChunkShift);

        // 标记这一格；返回 true 表示是第一次（可以给分）。
        public static bool TrySet(ref WallChunkBits bits, int2 cell)
        {
            int index = ((cell.y & ChunkMask) << ChunkShift) | (cell.x & ChunkMask);   // 0..255
            int word = index >> 6;                                                     // 0..3
            ulong mask = 1UL << (index & 63);
            switch (word)
            {
                case 0:
                    if ((bits.W0 & mask) != 0)
                        return false;
                    bits.W0 |= mask;
                    return true;
                case 1:
                    if ((bits.W1 & mask) != 0)
                        return false;
                    bits.W1 |= mask;
                    return true;
                case 2:
                    if ((bits.W2 & mask) != 0)
                        return false;
                    bits.W2 |= mask;
                    return true;
                default:
                    if ((bits.W3 & mask) != 0)
                        return false;
                    bits.W3 |= mask;
                    return true;
            }
        }

        public static bool Contains(int2 cell)
        {
            if (!Chunks.IsCreated || !Chunks.TryGetValue(ChunkOf(cell), out var bits))
                return false;
            int index = ((cell.y & ChunkMask) << ChunkShift) | (cell.x & ChunkMask);
            ulong mask = 1UL << (index & 63);
            switch (index >> 6)
            {
                case 0: return (bits.W0 & mask) != 0;
                case 1: return (bits.W1 & mask) != 0;
                case 2: return (bits.W2 & mask) != 0;
                default: return (bits.W3 & mask) != 0;
            }
        }
    }
}
