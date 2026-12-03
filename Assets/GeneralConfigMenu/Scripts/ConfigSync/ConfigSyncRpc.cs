using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.GeneralConfigMenu.Scripts.ConfigSync
{
    public struct SyncAllConfigRpc : IRpcCommand { }

    /// <summary>
    /// 一次同步的开头：SyncID 区分批次，ConfigCount 是本批一共有多少条配置，
    /// ChunkCount 是本批一共拆成几个包（接收端用位图判断是否收齐）。
    /// Player 用来在服务端核对权限。整批收齐后才应用，所以权限只校验一次、
    /// 生效值也能一次广播给所有客户端。
    /// </summary>
    public struct ConfigSyncRpc : IRpcCommand
    {
        public ushort SyncID;
        public ushort ConfigCount;
        public ushort ChunkCount;
        public Entity Player;
        public ConfigSyncRpc(int syncID, int configCount, int chunkCount, Entity player)
        {
            SyncID = (ushort)syncID;
            ConfigCount = (ushort)configCount;
            ChunkCount = (ushort)chunkCount;
            Player = player;
        }
    }

    /// <summary>
    /// 一包数据，是多包字节流的一段。整批的逻辑字节流是记录首尾相接：
    /// [ConfigID:2][Length:2][Value:Length] × N。
    /// 单条记录**允许跨包**（按字节灌满一包再进下一包），接收端按 ChunkIndex
    /// 把各包拼回完整字节流后统一解析，所以单条值的上限只受 Length 字段（ushort）限制。
    /// </summary>
    public struct ConfigChunkRpc : IRpcCommand
    {
        /// <summary>FixedString4096Bytes 真正可用的字节数（4096 减去 2 字节长度头）。</summary>
        public static readonly int StringCapacity = default(FixedString4096Bytes).Capacity;

        /// <summary>
        /// NetCode 把每条 RPC 塞进单个包发送，包容量是 NetworkParameterConstants.MTU(1200)，
        /// 留给单条 RPC 的只有约 1180 字节；超出会在 RpcSystem 抛
        /// "An RPC was too big to be sent"（Burst job 里会直接终止进程）。
        /// 这里按 1024 字节留出 RPC/包头余量。
        /// </summary>
        public const int MaxPayloadBytes = 1024;

        /// <summary>本包实际可用的字节数。</summary>
        public static readonly int PayloadCapacity = StringCapacity < MaxPayloadBytes ? StringCapacity : MaxPayloadBytes;

        /// <summary>一条记录的头：ConfigID(2 字节) + Length(2 字节)。</summary>
        public const int RecordHeaderSize = 4;

        public ushort SyncID;
        public ushort ChunkIndex;
        public FixedString4096Bytes Payload;

        /// <summary>往包里追加一段字节，灌满就封包、剩余部分继续进下一个包（允许跨包）。</summary>
        public static void AppendBytes(ref List<FixedString4096Bytes> chunks, ref FixedString4096Bytes current,
            int capacity, byte[] source, int offset, int count)
        {
            while (count > 0)
            {
                if (current.Length >= capacity)
                {
                    chunks.Add(current);
                    current = default;
                }
                int take = Math.Min(capacity - current.Length, count);
                for (int i = 0; i < take; i++)
                    current.Add(source[offset + i]);
                offset += take;
                count -= take;
            }
        }
    }
}
