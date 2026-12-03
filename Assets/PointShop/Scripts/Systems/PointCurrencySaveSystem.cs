using Assets.PointShop.Scripts.Core;
using Unity.Entities;

namespace Assets.PointShop.Scripts.Systems
{
    // 把玩家身上的 PointCurrencyBuffer 写进存档
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModSerializationSystemGroup))]
    public partial class PointCurrencySerializationSystem : ModBufferSerializationSystem<PointCurrencyBuffer, PointCurrencySaved>
    {
    }

    // 读档时恢复 PointCurrencyBuffer
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModDeserializationSystemGroup))]
    public partial class PointCurrencyDeserializationSystem : ModBufferDeserializationSystem<PointCurrencyBuffer, PointCurrencySaved>
    {
    }
}
