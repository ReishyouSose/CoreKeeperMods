using Unity.Collections;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 一条命令块。命令放在 FixedString4096Bytes 里按字节传：
    // NetCode 的源生成器只认识 FixedStringN，不认识 FixedList（会静默跳过元素），
    // 而 FixedStringN 线上只发 Length + 2 字节长度头，尾包不浪费。
    public struct PlaceCommandChunkRPC : IRpcCommand
    {
        // FixedString4096Bytes 真正可用的字节数（4096 减去 2 字节长度头，也就是 4093）。
        public static readonly int StringCapacity = default(FixedString4096Bytes).Capacity;

        // NetCode 把每条 RPC 塞进单个包发送，包容量是 NetworkParameterConstants.MTU(1200)，
        // 留给单条 RPC 的只有约 1180 字节；超出会在 RpcSystem 抛
        // "An RPC was too big to be sent"（Burst job 里会直接终止进程）。
        // 这里按 1024 字节留出 RPC/包头余量。
        public const int MaxPayloadBytes = 1024;

        // 本包实际可用的字节数。
        public static readonly int PayloadCapacity = StringCapacity < MaxPayloadBytes ? StringCapacity : MaxPayloadBytes;

        // 一个包最多装多少条命令。
        public static readonly int ChunkSize = PayloadCapacity / PlaceCommand.EncodedSize;

        public int ID;
        // 本包序号。
        public int Index;
        // 这份蓝图一共拆成几个包（接收端按位图判收齐）。
        public int Chunks;
        // 整份蓝图的命令总数（不是本包的条数）。
        public int Total;
        public FixedString4096Bytes Data;
    }
}
