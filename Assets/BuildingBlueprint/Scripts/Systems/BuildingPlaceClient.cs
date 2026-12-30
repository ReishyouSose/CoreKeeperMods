using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.UI;
using Pug.UnityExtensions;
using Pug.Automation;
using Pug.Properties;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class BuildingPlaceClient : PugSimulationSystemBase
    {
        internal static BuildingPlaceClient Ins { get; private set; }
        private NativeQueue<PlaceCommandRPC> commands;
        private NativeQueue<PlaceCommandChunkRPC> chunks;
        private EntityArchetype placeArchetype;
        private EntityArchetype commandArchetype;
        private TileWithTilesetToObjectDataMapCD tileSetMap;
        private ComponentLookup<AlwaysDropSpecificVariationCD> dropSpecificVariationLookup;
        private BufferLookup<ContainedObjectsBuffer> containerLookup;
        private int id = 0;
        private float placeCD;
        // 当前客户端 world 里“服务端已有这份蓝图命令”的集合（刚保存的 pin，或本 world 上传过的）。
        // 本体只上传一次；旋转/翻转由服务端按朝向自己变换（只多传 1 字节的朝向 key）。
        private readonly HashSet<BuildingInfo> cached = new();
        // 旋转/翻转用的预制体信息缓存（ObjectID+variation -> 尺寸/角偏移/是否方向化）
        private readonly Dictionary<(ObjectID, int), BlueprintEntityMeta> metaCache = new();
        // 8 向缓存：本体只上传一次，客户端和服务端用同一个 Apply、同一份本体算出同一张表。
        // 这里供预览用；服务端放置时用 RPC 里的 1 字节朝向 key 去查它自己那张同样的表。
        private sealed class OrientationTable
        {
            public readonly IReadOnlyList<PlaceCommand>[] Commands = new IReadOnlyList<PlaceCommand>[8];
            public readonly int2[] Sizes = new int2[8];
        }
        // 只保留当前选中蓝图的那张表：切蓝图就整张丢掉，内存不会越积越多
        private readonly Dictionary<BuildingInfo, OrientationTable> orientationTables = new();

        // 预览/放置共用：某朝向下“本体变换后的命令 + 尺寸”。
        public static IReadOnlyList<PlaceCommand> GetOrientation(BuildingInfo info, int key, out int2 size)
        {
            var ins = Ins;
            if (ins == null || info?.Commands == null)
            {
                size = info?.Size ?? default;
                return info?.Commands;
            }
            return ins.GetOrientationInternal(info, ((key % 8) + 8) % 8, out size);
        }

        private IReadOnlyList<PlaceCommand> GetOrientationInternal(BuildingInfo info, int key, out int2 size)
        {
            if (!orientationTables.TryGetValue(info, out var table))
            {
                if (orientationTables.Count > 0)
                    orientationTables.Clear();
                table = new OrientationTable();
                orientationTables[info] = table;
            }
            // 本体上传和朝向无关：这份蓝图第一次用到时传一次
            Prepare(info);
            if (table.Commands[key] == null)
            {
                BlueprintTransform.OrientationFromKey(key, out int rot, out bool flipX, out bool flipY);
                table.Commands[key] = BlueprintTransform.Apply(info.Commands, rot, flipX, flipY,
                    TryResolveEntityMeta, out table.Sizes[key]);
            }
            size = table.Sizes[key];
            return table.Commands[key];
        }
        const float PlaceCooldownBase = 1f;
        const float PlaceCooldownPerRequest = 0.01f;
        protected override void OnCreate()
        {
            Ins = this;
            commands = new(Allocator.Persistent);
            chunks = new(Allocator.Persistent);
            placeArchetype = EntityManager.CreateArchetype(typeof(PlaceCommandRPC), typeof(SendRpcCommandRequest));
            commandArchetype = EntityManager.CreateArchetype(typeof(PlaceCommandChunkRPC), typeof(SendRpcCommandRequest));
            dropSpecificVariationLookup = SystemAPI.GetComponentLookup<AlwaysDropSpecificVariationCD>();
            // Read only: a read-write lookup marks the inventory as changed on every read
            containerLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>(true);
            RequireForUpdate<TileWithTilesetToObjectDataMapCD>();
            NeedDatabase();
            base.OnCreate();
        }

        protected override void OnDestroy()
        {
            // 半路重连会销毁/重建客户端 world，队列是 Persistent 分配，必须显式释放。
            if (commands.IsCreated)
                commands.Dispose();
            if (chunks.IsCreated)
                chunks.Dispose();
            if (Ins == this)
                Ins = null;
            base.OnDestroy();
        }
        protected override void OnUpdate()
        {
            placeCD = math.max(0, placeCD - World.Time.DeltaTime);
            var commands = this.commands;
            var placeArchetype = this.placeArchetype;
            var ecb = CreateCommandBuffer();
            tileSetMap = SystemAPI.GetSingleton<TileWithTilesetToObjectDataMapCD>();

            var chunks = this.chunks;
            var commandArchetype = this.commandArchetype;
            // 先发“命令块上传”，再发放置请求：同一帧内两边都有东西时，服务端必须先收到本体
            while (chunks.TryDequeue(out var command))
            {
                var e = ecb.CreateEntity(commandArchetype);
                ecb.SetComponent(e, command);
            }
            while (commands.TryDequeue(out var placeCommand))
            {
                var e = ecb.CreateEntity(placeArchetype);
                ecb.SetComponent(e, placeCommand);
            }
            base.OnUpdate();
        }

        // ---- 材料统计用的背包变更检测 ----

        // 背包（含附近箱子）内容每次变化就 +1，材料只在它变了以后重算。
        public uint InventoryVersion { get; private set; }
        private uint inventoryHash;
        private List<Entity> chestCache;
        private int chestCacheFrame = -1;
        // 只有在“需要显示材料”时（BuildingInfo.GetMaterails 被调用）才扫描背包，
        // 并且最多 1 次/秒。GetNearbyChests() 内部是
        // CollisionWorld.OverlapSphere(玩家, 10 米) + 排序，原版只在打开合成界面时调；
        // 以前这里是每帧扫一次，基地越密越贵，而且不打开界面也照跑。
        private const float InventoryScanInterval = 1f;
        private float nextInventoryScan;

        // 界面打开时调用：下一次取材料时立刻扫描，不等节流间隔
        public void InvalidateInventory()
        {
            nextInventoryScan = 0f;
            inventoryHash = 0u; // 强制判定为“变了”，让已缓存的材料数立刻刷新
        }

        // 由 BuildingInfo.GetMaterails 调用（真正要显示材料时）。
        // 1 秒内重复调用只比较版本号，不会重复扫描；force=true 时跳过节流（点击放置前强制核对）。
        public void RefreshInventoryIfDue(bool force = false)
        {
            if (!force && UnityEngine.Time.unscaledTime < nextInventoryScan)
                return;
            nextInventoryScan = UnityEngine.Time.unscaledTime + InventoryScanInterval;
            var player = Manager.main.player;
            if (player == null)
                return;
            uint hash = 2166136261u;
            if (containerLookup.TryGetBuffer(player.entity, out var inv))
            {
                hash = Mix(hash, inv.Length);
                for (int i = 0; i < inv.Length; i++)
                {
                    var slot = inv[i];
                    if (slot.objectID == ObjectID.None)
                        continue;
                    hash = Mix(hash, (int)slot.objectID);
                    hash = Mix(hash, slot.variation);
                    hash = Mix(hash, slot.amount);
                }
            }
            var chests = GetNearbyChests();
            if (chests != null)
            {
                hash = Mix(hash, chests.Count);
                for (int c = 0; c < chests.Count; c++)
                {
                    if (!containerLookup.TryGetBuffer(chests[c], out var chest))
                        continue;
                    hash = Mix(hash, chest.Length);
                    for (int i = 0; i < chest.Length; i++)
                    {
                        var slot = chest[i];
                        if (slot.objectID == ObjectID.None)
                            continue;
                        hash = Mix(hash, (int)slot.objectID);
                        hash = Mix(hash, slot.variation);
                        hash = Mix(hash, slot.amount);
                    }
                }
            }
            if (hash == inventoryHash)
                return;
            inventoryHash = hash;
            InventoryVersion++;
        }

        private static uint Mix(uint hash, int value) => (hash ^ (uint)value) * 16777619u;

        // 原版合成用的"附近箱子"列表（按距离排序，每帧/每次位移缓存一次）。
        public List<Entity> GetNearbyChests()
        {
            int frame = UnityEngine.Time.frameCount;
            if (chestCacheFrame == frame && chestCache != null)
                return chestCache;
            chestCacheFrame = frame;
            var player = Manager.main.player;
            var handler = player != null ? player.playerCraftingHandler : null;
            chestCache = handler != null ? handler.GetNearbyChests() : null;
            return chestCache;
        }

        // 某个容器里某物品（精确 variation）的数量。
        public int GetAmountIn(Entity container, ObjectID id, int variation)
        {
            if (container == Entity.Null || !containerLookup.TryGetBuffer(container, out var inv))
                return 0;
            int amount = 0;
            for (int i = 0; i < inv.Length; i++)
            {
                if (inv[i].objectID == id && inv[i].variation == variation)
                    amount += inv[i].amount;
            }
            return amount;
        }
        public void SendCache(BuildingInfo info) => Prepare(info);

        // 选中一份蓝图准备放置：命令未上传过就上传（刚保存的已经在 Save 时缓存过，直接复用）。
        // 朝向不在这里处理：服务端放置时按 RPC 里的 key 自己变换。
        public void Prepare(BuildingInfo info)
        {
            if (info == null || info.Commands == null)
                return;
            if (cached.Add(info))
            {
                info.ID = ++id;
                UploadCache(info.ID, info.Commands);
            }
        }

        private void UploadCache(int cacheId, IReadOnlyList<PlaceCommand> commands)
        {
            var chunks = this.chunks;
            int commandCount = commands.Count;
            int perChunk = PlaceCommandChunkRPC.ChunkSize;
            int count = (commandCount + perChunk - 1) / perChunk;
            for (int i = 0; i < count; i++)
            {
                int start = i * perChunk;
                int end = math.min(commandCount, start + perChunk);
                PlaceCommandChunkRPC chunk = new()
                {
                    ID = cacheId,
                    Index = i,
                    Chunks = count,
                    Total = commandCount,
                };
                var payload = chunk.Data;
                while (start < end)
                {
                    commands[start].WriteTo(ref payload);
                    start++;
                }
                chunk.Data = payload;
                chunks.Enqueue(chunk);
            }
        }

        // 服务端刚把这份蓝图 pin 进缓存（保存结果）：本 world 内放置时不用再上传。
        internal static void MarkPinned(BuildingInfo info)
        {
            if (info != null && Ins != null)
                Ins.cached.Add(info);
        }

        // 蓝图被删除/整个文件夹被删除：把登记清掉，别让集合一直挂着已删除的数据
        internal static void Forget(BuildingInfo info)
        {
            if (info == null || Ins == null)
                return;
            var ins = Ins;
            ins.cached.Remove(info);
            ins.orientationTables.Remove(info);
        }

        // ---- 旋转/翻转用的预制体信息 ----
        internal static Entity GetPrefab(ObjectID id, int variation)
        {
            var ins = Ins;
            if (ins == null)
                return Entity.Null;
            return PugDatabase.GetPrimaryPrefabEntity(id, ins.database, variation);
        }

        internal static bool TryResolveEntityMeta(ObjectID id, int variation, out BlueprintEntityMeta meta)
        {
            var ins = Ins;
            if (ins == null)
            {
                meta = default;
                return false;
            }
            return ins.TryResolveEntityMetaInternal(id, variation, out meta);
        }

        private bool TryResolveEntityMetaInternal(ObjectID id, int variation, out BlueprintEntityMeta meta)
        {
            var key = (id, variation);
            if (metaCache.TryGetValue(key, out meta))
                return meta.Valid;
            meta = default;
            var info = PugDatabase.GetObjectInfo(id, variation);
            if (info == null)
            {
                metaCache[key] = meta;
                return false;
            }
            meta.PrefabSize = info.prefabTileSize.ToInt2();
            meta.Corner = info.prefabCornerOffset.ToInt2();
            var prefab = PugDatabase.GetPrimaryPrefabEntity(id, database, variation);
            if (prefab != Entity.Null && EntityManager.Exists(prefab))
            {
                meta.DirectionBased = EntityManager.HasComponent<DirectionBasedOnVariationCD>(prefab);
                // 原版墙挂物：PlaceableObject/canPlaceOnSideOfWall + wallSideVariationStartsOnIndex1
                if (EntityManager.HasComponent<ObjectPropertiesCD>(prefab))
                {
                    var props = EntityManager.GetComponentData<ObjectPropertiesCD>(prefab);
                    if (props.IsValid && props.Has(PropertyID.PlaceableObject.canPlaceOnSideOfWall))
                    {
                        meta.Wall = true;
                        meta.WallStartAtOne = props.Has(PropertyID.PlaceableObject.wallSideVariationStartsOnIndex1);
                    }
                }
                if (!meta.Wall && EntityManager.HasComponent<ElectricityCD>(prefab))
                {
                    var electricity = EntityManager.GetComponentData<ElectricityCD>(prefab);
                    meta.VariationKind = BlueprintTransform.CircuitVariationKind(
                        (int)electricity.circuitConnectionMode, electricity.hasDirection);
                }
            }
            meta.Valid = true;
            metaCache[key] = meta;
            return true;
        }

        // 进入放置模式时挡一下“点按钮”的那次左键（复用放置冷却）
        public void BlockPlace(float seconds) => placeCD = math.max(placeCD, seconds);

        public void Place(BuildingInfo info, int2 origin, int orientation)
        {
            if (placeCD > 0)
            {
                //Debug.Log($"[BB] Client Place skipped: cooldown {placeCD:F2}s");
                return;
            }
            // 材料不足就直接不发送，否则服务端会按现有材料只放一部分
            if (BBConfig.BlockIfNotEnough.Value && !info.HasEnoughMaterials(true))
            {
                //Debug.Log("[BB] Client Place skipped: not enough materials");
                BuildingBlueprint.ShowTip("BuildingBlueprint/NotEnoughMaterials");
                return;
            }
            var player = Manager.main.player.entity;
            //Debug.Log($"[BB] Client Place id={info.ID} origin={origin} commands={info.Commands.Count}");
            commands.Enqueue(PlaceCommandRPC.Place(player, info.ID, origin, orientation));
            placeCD = math.min(3, PlaceCooldownBase + info.Commands.Count * PlaceCooldownPerRequest);
            //Debug.Log($"[BB] Client Place cooldown set to {placeCD:F2}s");
        }
        public void Destory(SelectedEntity entity, Entity player)
        {
            // 记录里自带 ghostId + spawnTick，远处框选（客户端没有实体引用）也能销毁
            if (entity.GhostID == 0 || entity.GhostSpawnTick == 0)
                return;
            var ghost = new GhostInstance
            {
                ghostId = entity.GhostID,
                spawnTick = new NetworkTick(entity.GhostSpawnTick),
            };
            commands.Enqueue(PlaceCommandRPC.DestroyEntity(player, ghost));
        }
        public void Destory(TileCD t, int2 pos, Entity player)
        {
            //Debug.Log($"[BB] Client DestroyTile {t.tileType}(set={t.tileset}) @ {pos}");
            commands.Enqueue(PlaceCommandRPC.DestroyTile(player, t, pos));
        }
        public ObjectDataCD TileToObject(TileCD tile) => MiscHelper.TileToObject(tile, tileSetMap, out _);
        public ObjectDataCD TileToObject(TileCD tile, out bool notRequire) => MiscHelper.TileToObject(tile, tileSetMap, out notRequire);
        public bool AlwaysDropZero(ObjectID id, int variation)
        {
            return dropSpecificVariationLookup.HasComponent(PugDatabase.GetPrimaryPrefabEntity(id, database, variation));
        }
        public int GetExistObjectAmount(Entity player, ObjectID id, int variation)
        {
            int amount = 0;
            if (!containerLookup.TryGetBuffer(player, out var inv))
            {
                return 0;
            }
            for (int i = 0; i < inv.Length; i++)
            {
                if (inv[i].objectID == id && inv[i].variation == variation)
                {
                    amount += inv[i].amount;
                }
            }

            return amount;
        }
        // Same test as BuildingPlaceServer uses for tilled soil: any hoe in the inventory will do
        public bool HasAnyHoe(Entity player)
        {
            if (!containerLookup.TryGetBuffer(player, out var inv))
            {
                return false;
            }
            for (int i = 0; i < inv.Length; i++)
            {
                var slot = inv[i];
                if (slot.objectID != ObjectID.None && PugDatabase.GetEntityObjectInfo(slot.objectID, database, slot.variation).objectType == ObjectType.Hoe)
                {
                    return true;
                }
            }
            return false;
        }
    }
}
