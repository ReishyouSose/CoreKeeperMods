using Unity.Entities;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 每个玩家一份：实体筛选/附加数据项开关（和 TileTargetStateBuffer 对应）。
    [InternalBufferCapacity(0)]
    public struct EntityTargetStateBuffer : IBufferElementData
    {
        [GhostField]
        public bool State;
    }
}
