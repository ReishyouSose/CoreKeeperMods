using Assets.BuildingBlueprint.Scripts.Enums;
using Unity.Entities;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 实体筛选/附加数据项的静态列表（和 TileTargetBuffer 对应）。
    public struct EntityTargetBuffer : IBufferElementData
    {
        public EntityTargetType Type;
    }
}
