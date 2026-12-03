using Assets.BuildingBlueprint.Scripts.Components;
using Unity.Entities;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    // 把玩家身上的 SelectionOptionCD（实体/物块开关）写进存档
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModSerializationSystemGroup))]
    public partial class SelectionOptionSerializationSystem
        : ModComponentSerializationSystem<SelectionOptionCD, SelectionOptionSaved>
    {
    }

    // 读档时恢复 SelectionOptionCD
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModDeserializationSystemGroup))]
    public partial class SelectionOptionDeserializationSystem
        : ModComponentDeserializationSystem<SelectionOptionCD, SelectionOptionSaved>
    {
    }
}
