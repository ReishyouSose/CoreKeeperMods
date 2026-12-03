using Assets.PointShop.Scripts.Core;
using PugMod;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace Assets.PointShop.Scripts.Systems
{
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModSerializationSystemGroup))]
    public partial class WallLedgerSerializationSystem
        : ModBufferSerializationSystem<WallLedgerEntry, WallLedgerEntry>
    {
    }

    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation, WorldSystemFilterFlags.Default)]
    [UpdateInGroup(typeof(ModDeserializationSystemGroup))]
    public partial class WallLedgerDeserializationSystem
        : ModBufferDeserializationSystem<WallLedgerEntry, WallLedgerEntry>
    {
    }

    // 主线程：把 WallPointLedger.Chunks 同步到世界实体上的 WallLedgerEntry buffer，
    // 读档后反向把 buffer 载入 Chunks。
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class WallPointRecorderSyncSystem : SystemBase
    {
        private EntityQuery recorderQuery;

        protected override void OnCreate()
        {
            recorderQuery = GetEntityQuery(
                ComponentType.ReadWrite<WallLedgerEntry>(),
                ComponentType.ReadOnly<WallPointRecorderCD>());
        }

        protected override void OnUpdate()
        {
            if (!WallPointLedger.IsCreated)
                return;
            if (recorderQuery.IsEmpty || recorderQuery.CalculateEntityCount() != 1)
                return;

            Entity entity = recorderQuery.GetSingletonEntity();
            DynamicBuffer<WallLedgerEntry> buffer = EntityManager.GetBuffer<WallLedgerEntry>(entity);

            bool dirty = WallPointLedger.Dirty;
            if (dirty)
            {
                // DropLootPointSystem 的 Burst job 还在写 NativeHashMap
                EntityManager.CompleteAllTrackedJobs();
                WallPointLedger.Dirty = false;
            }

            // 读档：实体上的 buffer 有存档数据，但内存台账还是空的
            if (WallPointLedger.Chunks.Count == 0 && buffer.Length > 0)
            {
                for (int i = 0; i < buffer.Length; i++)
                {
                    WallLedgerEntry entry = buffer[i];
                    WallPointLedger.Chunks[entry.Chunk] = entry.Bits;
                }
                return;
            }

            if (!dirty)
                return;

            buffer.Clear();
            foreach (var pair in WallPointLedger.Chunks)
            {
                buffer.Add(new WallLedgerEntry
                {
                    Chunk = pair.Key,
                    Bits = pair.Value,
                });
            }
        }
    }

    // 读档/建图完成后确保世界里有一个台账载体；已有（读档恢复）则不重复创建。
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class WallPointRecorderEnsureSystem : SystemBase
    {
        private EntityQuery recorderQuery;
        private bool attempted;

        protected override void OnCreate()
        {
            RequireForUpdate<WorldHasBeenDeserializedCD>();
            recorderQuery = GetEntityQuery(ComponentType.ReadOnly<WallPointRecorderCD>());
        }

        protected override void OnUpdate()
        {
            if (attempted)
                return;
            if (!recorderQuery.IsEmpty)
            {
                attempted = true;
                return;
            }
            if (API.Server == null || API.Server.World == null)
                return;
            if (PointShop.WallPointRecorder == ObjectID.None)
                return;

            attempted = true;
            API.Server.InstantiateObject((int)PointShop.WallPointRecorder, 0, float3.zero);
        }
    }
}
