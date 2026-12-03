using Pug.Conversion;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.PointShop.Scripts.Core
{
    public class WallPointRecorderAuthoring : MonoBehaviour
    {
    }

    public class WallPointRecorderConverter : SingleAuthoringComponentConverter<WallPointRecorderAuthoring>
    {
        protected override void Convert(WallPointRecorderAuthoring authoring)
        {
            AddComponentData(new WallPointRecorderCD());
            EnsureHasBuffer<WallLedgerEntry>();
        }
    }

    // 世界级墙体台账的载体标记。
    public struct WallPointRecorderCD : IComponentData
    {
    }

    // 存档结构直接复用 buffer 元素：int2 的 chunk 坐标 + 32 字节位图。
    // 改字段布局时必须把 SaveVersion 加 1，不能改 SavedTypeHash。
    [InternalBufferCapacity(0)]
    public struct WallLedgerEntry : IBufferElementData, IModSavedType, IModSerializable<WallLedgerEntry>
    {
        public const ulong SavedTypeHash = 0xF6AF08BD17368340UL; // FNV-1a("PointShop.WallLedger")

        public int2 Chunk;
        public WallChunkBits Bits;

        public readonly ulong TypeHash => SavedTypeHash;

        public readonly int SaveVersion => 1;

        public WallLedgerEntry Serialize() => this;

        public bool Deserialize(in WallLedgerEntry saved)
        {
            this = saved;
            return true;
        }
    }
}
