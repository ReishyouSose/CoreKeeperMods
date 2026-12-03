using Assets.CoreEnhance.Scripts.Cores;
using CoreLib.Data.Configuration;
using Inventory;
using PlayerEquipment;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using static PugDatabase;

namespace Assets.CoreEnhance.Scripts.Systems.Infinity
{
    public enum InfinityDurabilityState
    {
        // 照常掉耐久，但每隔 Interval 秒把装备补满（坏的也会补回来）
        Refill,
        // 直接拦掉耐久消耗，永不掉；不做任何修补，坏的保持坏
        Block,
    }
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class InfinityDurabilityRefillSystem : PugSimulationSystemBase
    {
        private ComponentLookup<DurabilityCD> durabilityLookup;
        private BufferLookup<InventoryChangeBuffer> invLookup;
        private float timer;
        protected override void OnCreate()
        {
            durabilityLookup = SystemAPI.GetComponentLookup<DurabilityCD>();
            invLookup = SystemAPI.GetBufferLookup<InventoryChangeBuffer>();
            NeedDatabase();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!EnhanceConfig.TryGetValues(EnhanceCategory.Durability, out var values))
                return;
            // Block 模式不做任何修补（坏的就让它坏着），只有 Refill 模式才周期性补满
            if (values["State"] is not ConfigEntry<InfinityDurabilityState> state
                || state.Value != InfinityDurabilityState.Refill)
                return;
            float interval = 3f;
            if (values["Interval"] is ConfigEntry<float> intervalEntry)
                interval = math.max(0.1f, intervalEntry.Value);
            if (timer < interval)
            {
                timer += World.Time.DeltaTime;
                return;
            }
            timer = 0;
            var database = this.database;
            var invChangeEntity = SystemAPI.GetSingletonEntity<InventoryChangeBuffer>();
            var invLookup = this.invLookup;
            var durabilityLookup = this.durabilityLookup;
            Entities.ForEach((Entity e, in EquippedObjectCD held, in EquipmentCD equip, in DynamicBuffer<ContainedObjectsBuffer> containers) =>
            {
                var invChangeBuffer = invLookup[invChangeEntity];
                int length = containers.Length;
                for (int i = 0; i < length; i++)
                {
                    ContainedObjectsBuffer item = containers[i];
                    Entity primaryPrefabEntity = GetPrimaryPrefabEntity(item.objectID, database, item.variation);
                    var durability = durabilityLookup.GetRefRWOptional(primaryPrefabEntity);
                    if (!durability.IsValid)
                    {
                        continue;
                    }
                    int maxDurability = durability.ValueRO.maxDurability;
                    int amount = durability.ValueRO.IsReinforced(item.amount) ? maxDurability * 2 : maxDurability;
                    invChangeBuffer.Add(new InventoryChangeBuffer
                    {
                        inventoryChangeData = Create.SetAmount(e, i, item.objectID, amount),
                        playerEntity = e
                    });
                }
            })
                .WithName("Infinity_Durability_Refill")
                .WithAll<PlayerGhost>()
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
    }

    // Block 模式：在 ChangeDurabilitySystem 读之前把"扣耐久"的计数器清零。
    // ChangeDurabilitySystem 每个 tick 自己也会把这两个组件重置并 disable，
    // 所以只要拦在它前面，不会留下任何累积值。
    [UpdateInGroup(typeof(EndPredictedSimulationSystemGroup))]
    [UpdateBefore(typeof(ChangeDurabilitySystem))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ClientSimulation)]
    public partial class InfinityDurabilityBlockSystem : PugSimulationSystemBase
    {
        private ComponentLookup<ReduceDurabilityOfEquippedTriggerCD> equippedLookup;
        private ComponentLookup<ReduceDurabilityOfAllEquipmentTriggerCD> allEquipmentLookup;
        protected override void OnCreate()
        {
            equippedLookup = SystemAPI.GetComponentLookup<ReduceDurabilityOfEquippedTriggerCD>();
            allEquipmentLookup = SystemAPI.GetComponentLookup<ReduceDurabilityOfAllEquipmentTriggerCD>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!EnhanceConfig.TryGetValues(EnhanceCategory.Durability, out var values))
                return;
            if (values["State"] is not ConfigEntry<InfinityDurabilityState> state
                || state.Value != InfinityDurabilityState.Block)
                return;
            var equippedLookup = this.equippedLookup;
            var allEquipmentLookup = this.allEquipmentLookup;
            Entities.ForEach((Entity e, in PlayerGhost ghost) =>
            {
                // 手里正在用的那件
                var equipped = equippedLookup.GetRefRWOptional(e);
                if (equipped.IsValid)
                    equipped.ValueRW.triggerCounter = 0;
                // 受伤时全身装备的耐久损失
                var all = allEquipmentLookup.GetRefRWOptional(e);
                if (all.IsValid)
                {
                    all.ValueRW.damage = 0;
                    all.ValueRW.percentage = 0f;
                }
            })
                .WithName("Infinity_Durability_Block")
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
    }
}
