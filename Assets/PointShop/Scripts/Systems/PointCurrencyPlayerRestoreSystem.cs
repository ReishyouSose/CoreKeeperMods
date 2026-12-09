using Assets.PointShop.Scripts.Core;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;

namespace Assets.PointShop.Scripts.Systems
{
    // 读档时，禁用的玩家实体不会走 DeserializeComponentsSystem 的通用重建流程，
    // 而是被 SerializeWorldSystem 直接 CopyEntitiesFrom 复制到主世界。
    // 这条路径不会填充 ModDeserializeTarget，所以基类的
    // ModBufferDeserializationSystem 不会把 PointCurrencyBuffer 还原回来。
    // 这里直接在玩家实体上读取随实体一起复制过来的 ModRecord/ModData，
    // 手动还原积分，然后移除这条记录，避免下次保存时写回旧数据。
    //
    // 同一角色的旧实体和新实体可能同时存在（例如重连/重复生成），
    // 因此还原后会把积分同步给所有相同 playerGuid 的玩家实体。
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(InitializationSystemGroup))]
    public partial class PointCurrencyPlayerRestoreSystem : SystemBase
    {
        private EntityQuery playerQuery;
        private EntityQuery recordQuery;

        protected override void OnCreate()
        {
            playerQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<PlayerGhost>(),
                },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            recordQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new[]
                {
                    ComponentType.ReadOnly<PlayerGhost>(),
                    ComponentType.ReadOnly<ModRecordSerializedBuffer>(),
                    ComponentType.ReadOnly<ModDataSerializedBuffer>(),
                },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            });
            RequireForUpdate(recordQuery);
        }

        protected override void OnUpdate()
        {
            var entityManager = EntityManager;
            using var recordsEntities = recordQuery.ToEntityArray(Allocator.Temp);
            using var allPlayers = playerQuery.ToEntityArray(Allocator.Temp);
            using var savedRows = new NativeList<PointCurrencySaved>(Allocator.Temp);

            for (int e = 0; e < recordsEntities.Length; e++)
            {
                var entity = recordsEntities[e];
                var records = entityManager.GetBuffer<ModRecordSerializedBuffer>(entity);
                var data = entityManager.GetBuffer<ModDataSerializedBuffer>(entity);

                int recordIndex = -1;
                ModRecordSerializedBuffer record = default;
                for (int i = 0; i < records.Length; i++)
                {
                    if (records[i].TypeHash != PointCurrencySaved.SavedTypeHash)
                        continue;
                    record = records[i];
                    recordIndex = i;
                    break;
                }
                if (recordIndex < 0)
                    continue;

                var version = default(PointCurrencyBuffer).SaveVersion;
                int elementSize = UnsafeUtility.SizeOf<PointCurrencySaved>();
                if (record.Version != version || !record.IsValid(data.Length) || record.Length % elementSize != 0)
                    continue;

                savedRows.Clear();
                int count = record.Length / elementSize;
                for (int i = 0; i < count; i++)
                    savedRows.Add(ModSavedRecords.Read<PointCurrencySaved>(data, record, i));

                var guid = entityManager.GetComponentData<PlayerGhost>(entity).playerGuid;

                if (guid == default)
                {
                    // 没有 GUID 的旧数据无法安全匹配角色，只在实体本身已启用时还原。
                    if (entityManager.HasComponent<Disabled>(entity))
                        continue;
                    RemoveRecord(records, data, recordIndex);
                    Apply(entityManager, entity, savedRows);
                }
                else
                {
                    // 还没进入世界的角色先不处理：等玩家真正被启用（或被同 GUID 的新实体替代）后
                    // 再还原，避免角色实体稍后被重建时丢掉积分。
                    bool hasEnabledPlayer = false;
                    for (int i = 0; i < allPlayers.Length; i++)
                    {
                        var player = allPlayers[i];
                        if (entityManager.GetComponentData<PlayerGhost>(player).playerGuid != guid)
                            continue;
                        if (entityManager.HasComponent<Disabled>(player))
                            continue;
                        hasEnabledPlayer = true;
                        break;
                    }
                    if (!hasEnabledPlayer)
                        continue;

                    RemoveRecord(records, data, recordIndex);
                    for (int i = 0; i < allPlayers.Length; i++)
                    {
                        var player = allPlayers[i];
                        if (entityManager.GetComponentData<PlayerGhost>(player).playerGuid != guid)
                            continue;
                        Apply(entityManager, player, savedRows);
                    }
                }

                UnityEngine.Debug.Log(
                    $"[PointShop] Restored {savedRows.Length} zone(s) of player points from the world save (guid {guid}).");
            }
        }

        private static void Apply(EntityManager entityManager, Entity entity, NativeList<PointCurrencySaved> savedRows)
        {
            var buffer = EnsureBuffer(entityManager, entity);
            for (int i = 0; i < savedRows.Length; i++)
            {
                var saved = savedRows[i];
                int slot = -1;
                for (int j = 0; j < buffer.Length; j++)
                {
                    if (buffer[j].Zone != saved.Zone)
                        continue;
                    slot = j;
                    break;
                }
                if (slot < 0)
                {
                    buffer.Add(new PointCurrencyBuffer
                    {
                        Zone = saved.Zone,
                        BossID = saved.BossID,
                        Explore = saved.Explore,
                        Chest = saved.Chest,
                        Enemy = saved.Enemy,
                        Boss = saved.Boss,
                    });
                    continue;
                }
                var row = buffer[slot];
                row.BossID = saved.BossID;
                row.Explore = saved.Explore;
                row.Chest = saved.Chest;
                row.Enemy = saved.Enemy;
                row.Boss = saved.Boss;
                buffer[slot] = row;
            }
        }

        private static DynamicBuffer<PointCurrencyBuffer> EnsureBuffer(EntityManager entityManager, Entity entity)
        {
            if (entityManager.HasBuffer<PointCurrencyBuffer>(entity))
                return entityManager.GetBuffer<PointCurrencyBuffer>(entity);

            var buffer = entityManager.AddBuffer<PointCurrencyBuffer>(entity);
            if (ScriptableData.TryGetDataBlocks<ShopZoneDataBlock>(out var zones))
            {
                foreach (var zone in zones)
                    buffer.Add(new PointCurrencyBuffer { Zone = zone.name, BossID = zone.Boss });
            }
            return buffer;
        }

        private static void RemoveRecord(
            DynamicBuffer<ModRecordSerializedBuffer> records,
            DynamicBuffer<ModDataSerializedBuffer> data,
            int index)
        {
            var removed = records[index];
            var bytes = data.Reinterpret<byte>();
            bytes.RemoveRange(removed.Offset, removed.Length);
            records.RemoveAt(index);
            for (int i = 0; i < records.Length; i++)
            {
                var other = records[i];
                if (other.Offset <= removed.Offset)
                    continue;
                other.Offset -= removed.Length;
                records[i] = other;
            }
        }
    }
}
