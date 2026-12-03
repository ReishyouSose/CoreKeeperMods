using System.Collections.Generic;
using Unity.Entities;

namespace Assets.GeneralConfigMenu.Scripts.ConfigSync
{
    // 收一份同步（整份快照或一批改动）。整批的字节流按包切分、记录可能跨包，
    // 所以边收边解析（凑不够一条就先留着），并按包的位图判断是否收齐。
    // 收齐后系统才统一应用，权限只校验一次。
    public class ConfigSyncCollector
    {
        public readonly int SyncID;
        public readonly int ConfigCount;
        public readonly Entity Player;
        public readonly Dictionary<int, byte[]> Changes = new();

        // 第 i 个包是否已收到。
        private readonly bool[] received;
        // 还没凑成完整记录的字节（上一次残留的记录尾/记录头）。
        private readonly List<byte> pending = new();
        private int receivedCount;

        public bool Completed => receivedCount >= received.Length;

        public ConfigSyncCollector(ConfigSyncRpc sync)
        {
            SyncID = sync.SyncID;
            ConfigCount = sync.ConfigCount;
            Player = sync.Player;
            received = new bool[sync.ChunkCount];
        }

        public void CollectChunk(ConfigChunkRpc chunk)
        {
            if (!TryMarkChunk(chunk.ChunkIndex))
                return;
            var payload = chunk.Payload;
            for (int i = 0; i < payload.Length; i++)
                pending.Add(payload[i]);
            Drain();
        }

        // 把 pending 里已经完整的记录取出来，不足一条的留到下一包。
        private void Drain()
        {
            int offset = 0;
            while (pending.Count - offset >= ConfigChunkRpc.RecordHeaderSize)
            {
                int id = pending[offset] | (pending[offset + 1] << 8);
                int size = pending[offset + 2] | (pending[offset + 3] << 8);
                int start = offset + ConfigChunkRpc.RecordHeaderSize;
                if (pending.Count - start < size)
                    break;
                var value = new byte[size];
                pending.CopyTo(start, value, 0, size);
                Changes[id] = value;
                offset = start + size;
            }
            if (offset > 0)
                pending.RemoveRange(0, offset);
        }

        private bool TryMarkChunk(int index)
        {
            if ((uint)index >= (uint)received.Length || received[index])
                return false;
            received[index] = true;
            receivedCount++;
            return true;
        }
    }
}
