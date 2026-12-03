using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Inventory;
using Pug.Automation;
using Pug.Properties;
using Pug.UnityExtensions;
using PugTilemap;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial class BuildingPlaceServer : PugSimulationSystemBase
    {
        // 只是防御畸形/恶意包的上限，不是功能限制（目前见过最大的蓝图约 2.4 万条命令）
        private const int MaxCommands = 250_000;
        private ComponentLookup<AlwaysDropSpecificVariationCD> dropSpecificVariationLookup;
        private ComponentLookup<HealthCD> healthLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private ComponentLookup<DurabilityCD> durabilityLookup;
        private ComponentLookup<GodModeCD> godLookup;
        private ComponentLookup<EntityDestroyedCD> destroyedLookup;
        private BufferLookup<ContainedObjectsBuffer> containedLookup;
        // 出金率：原版种植用玩家条件 ChanceToGainRarePlant(126) + 基础 3%
        private ComponentLookup<RandomCD> randomLookup;
        private BufferLookup<SummarizedConditionsBuffer> conditionsLookup;
        private ComponentLookup<ObjectPropertiesCD> propertiesLookup;
        private TileAccessor tileAccessor;
        private NativeParallelHashMap<BuildingCache.Key, BuildingCache> caches;
        // 服务端按“连接 + 命令缓存 ID + 朝向”缓存变换后的命令（原样朝向直接用本体，不占额外内存）
        private NativeParallelHashMap<BuildingCache.TransformKey, NativeList<PlaceCommand>> transformed;
        private EntityQuery placeQuery;
        private readonly Dictionary<(ObjectID, int), BlueprintEntityMeta> metaCache = new();
        private readonly List<PlaceCommand> transformScratch = new();
        // 变换缓存只存“这次放置真正用到的朝向”，按命令条数设上限（约 6 MB），超了就整体清掉重算
        private const int TransformCacheBudget = 300_000;
        private int transformedCommands;

        // 保存时服务端直接生成命令并 pin 到这里：放置时复用，不需要客户端再上传
        private struct ServerCacheRequest
        {
            public Entity Connection;
            public int ID;
            public List<PlaceCommand> Commands;
        }
        private static readonly Queue<ServerCacheRequest> serverCacheRequests = new();

        internal static void EnqueueServerCache(Entity connection, int id, List<PlaceCommand> commands)
        {
            serverCacheRequests.Enqueue(new ServerCacheRequest
            {
                Connection = connection,
                ID = id,
                Commands = commands,
            });
        }

        protected override void OnCreate()
        {
            NeedDatabase();
            RequireForUpdate<PugDatabase.DatabaseBankCD>();
            RequireForUpdate<TileUpdateBuffer>();
            RequireForUpdate<InventoryChangeBuffer>();
            RequireForUpdate<TileWithTilesetToObjectDataMapCD>();
            RequireForUpdate<SpawnedGhostEntityMap>();
            dropSpecificVariationLookup = SystemAPI.GetComponentLookup<AlwaysDropSpecificVariationCD>();
            healthLookup = SystemAPI.GetComponentLookup<HealthCD>();
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>();
            durabilityLookup = SystemAPI.GetComponentLookup<DurabilityCD>();
            godLookup = SystemAPI.GetComponentLookup<GodModeCD>();
            destroyedLookup = SystemAPI.GetComponentLookup<EntityDestroyedCD>();
            containedLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>();
            randomLookup = SystemAPI.GetComponentLookup<RandomCD>();
            conditionsLookup = SystemAPI.GetBufferLookup<SummarizedConditionsBuffer>(true);
            propertiesLookup = SystemAPI.GetComponentLookup<ObjectPropertiesCD>(true);
            caches = new(16, Allocator.Persistent);
            transformed = new(16, Allocator.Persistent);
            placeQuery = EntityManager.CreateEntityQuery(typeof(PlaceCommandRPC), typeof(ReceiveRpcCommandRequest));
            base.OnCreate();
        }
        protected override void OnStartRunning()
        {
            tileAccessor = CreateTileAccessor();
            base.OnStartRunning();
        }

        private void DrainServerCaches()
        {
            while (serverCacheRequests.Count > 0)
            {
                var request = serverCacheRequests.Dequeue();
                var key = new BuildingCache.Key { Connect = request.Connection, ID = request.ID };
                if (caches.TryGetValue(key, out var old))
                {
                    old.Dispose();
                    DropTransforms(request.Connection, request.ID);
                }
                int count = request.Commands?.Count ?? 0;
                var cache = new BuildingCache
                {
                    ID = request.ID,
                    TotalChunks = 1,
                    TotalCommands = count,
                    Completed = true,
                    Count = 1,
                    Commands = new NativeList<PlaceCommand>(count, Allocator.Persistent),
                };
                if (request.Commands != null)
                {
                    foreach (var command in request.Commands)
                        cache.Commands.Add(command);
                }
                caches[key] = cache;
            }
        }
        protected override void OnUpdate()
        {
            DrainServerCaches();

            var dropSpecificVariationLookup = this.dropSpecificVariationLookup;
            var healthLookup = this.healthLookup;
            var playerLookup = this.playerLookup;
            var durabilityLookup = this.durabilityLookup;
            var godLookup = this.godLookup;
            var destroyedLookup = this.destroyedLookup;
            var containedLookup = this.containedLookup;
            var randomLookup = this.randomLookup;
            var conditionsLookup = this.conditionsLookup;
            var propertiesLookup = this.propertiesLookup;
            var tileAccessor = this.tileAccessor;
            var database = this.database;
            var ecb = CreateCommandBuffer();
            var invChange = SystemAPI.GetSingletonBuffer<InventoryChangeBuffer>();
            var tileChange = SystemAPI.GetSingletonBuffer<TileUpdateBuffer>();
            var ghostMap = SystemAPI.GetSingleton<SpawnedGhostEntityMap>();
            var worldInfo = WorldInfo;
            bool creative = worldInfo.IsWorldModeEnabled(WorldMode.Creative);
            bool guest = worldInfo.guestMode;
            var tileSetMap = SystemAPI.GetSingleton<TileWithTilesetToObjectDataMapCD>();
            bool adminOnly = BuildingBlueprint.DestoryPrivileges.Value;
            var caches = this.caches;
            int commandSize = PlaceCommand.EncodedSize;
            int chunkSize = PlaceCommandChunkRPC.ChunkSize;
            // 空格占位层的 tileset（Burst 里不直接读静态字段，主线程取好传进去）
            int defaultTileset = TileAccessor.DefaultTile.tileset;
            Entities.ForEach((Entity e, in PlaceCommandChunkRPC rpc, in ReceiveRpcCommandRequest req) =>
            {
                ecb.DestroyEntity(e);
                var key = (req.SourceConnection, rpc.ID);
                int bytes = rpc.Data.Length;
                int totalCommands = rpc.Total;
                if (totalCommands <= 0 || totalCommands > MaxCommands)
                {
                    //Debug.LogWarning($"[BB] ChunkRPC id={rpc.ID}: bad total commands {totalCommands}");
                    return;
                }
                int totalChunks = (totalCommands + chunkSize - 1) / chunkSize;
                if (rpc.Chunks != totalChunks || rpc.Index < 0 || rpc.Index >= totalChunks)
                {
                    //Debug.LogWarning($"[BB] ChunkRPC id={rpc.ID}: bad chunk {rpc.Index}/{rpc.Chunks}, expected {totalChunks}");
                    return;
                }
                int start = rpc.Index * chunkSize;
                int expected = math.min(chunkSize, totalCommands - start);
                if (bytes % commandSize != 0 || bytes / commandSize != expected)
                {
                    //Debug.LogWarning($"[BB] ChunkRPC id={rpc.ID} index={rpc.Index}: bad payload bytes={bytes} expected={expected * commandSize}");
                    return;
                }
                int count = bytes / commandSize;
                if (!caches.TryGetValue(key, out var cache))
                {
                    cache = new()
                    {
                        ID = rpc.ID,
                        TotalChunks = totalChunks,
                        TotalCommands = totalCommands,
                        Commands = new(totalCommands, Allocator.Persistent),
                        Received = new(BuildingCache.BitWords(totalChunks), Allocator.Persistent, NativeArrayOptions.ClearMemory),
                    };
                    cache.Commands.Length = totalCommands;
                    caches.Add(key, cache);
                    //Debug.Log($"[BB] ChunkRPC created cache id={rpc.ID} commands={totalCommands} chunks={totalChunks}");
                }
                else if (cache.TotalCommands != totalCommands || cache.TotalChunks != totalChunks)
                {
                    //Debug.LogWarning($"[BB] ChunkRPC id={rpc.ID}: cache size mismatch {cache.TotalCommands}/{cache.TotalChunks} vs {totalCommands}/{totalChunks}");
                    return;
                }
                if (!cache.TryMarkReceived(rpc.Index))
                {
                    //Debug.LogWarning($"[BB] ChunkRPC id={rpc.ID} index={rpc.Index}: duplicate, ignored");
                    return;
                }
                var list = cache.Commands;
                for (int i = 0; i < count; i++)
                {
                    list[start + i] = PlaceCommand.ReadFrom(in rpc.Data, i * commandSize);
                }
                cache.Check();
                caches[key] = cache;
                //Debug.Log($"[BB] ChunkRPC stored id={rpc.ID} index={rpc.Index} count={cache.Count}/{cache.TotalChunks} completed={cache.Completed}");
            })
                .WithName("CollectCommandChunk")
                .WithBurst()
                .Schedule();

            // 放置要用“按朝向变换后的命令”：先把本帧收到的命令块落进缓存（只是拷贝），
            // 再在主线程按朝向变换一次并缓存，最后交给 Burst 的放置循环执行。
            if (!placeQuery.IsEmpty)
            {
                // 这套 Entities 的 ForEach().Schedule() 不返回 handle，完成依赖走 Dependency
                Dependency.Complete();
                PrepareTransforms();
            }
            var transformedCaches = this.transformed;

            Entities.ForEach((Entity e, in PlaceCommandRPC rpc, in ReceiveRpcCommandRequest req) =>
            {
                ecb.DestroyEntity(e);
                var playerE = rpc.Player;
                //Debug.Log($"[BB] PlaceRPC op={rpc.Op} player={playerE} conn={req.SourceConnection}");
                if (!playerLookup.TryGetComponent(playerE, out var player))
                {
                    //Debug.LogWarning($"[BB] PlaceRPC player {playerE} not found");
                    return;
                }
                // 只允许玩家本人（按连接校验）执行放置/销毁；服务端内部注入的命令也用同一个连接
                if (player.connection != req.SourceConnection)
                {
                    //Debug.LogWarning($"[BB] PlaceRPC rejected: connection mismatch");
                    return;
                }
                bool admin = player.adminPrivileges > 0;
                if (!admin && guest)
                {
                    //Debug.LogWarning("[BB] PlaceRPC rejected: guest without admin");
                    return;
                }
                bool god = godLookup.IsComponentEnabled(playerE);
                //Debug.Log($"[BB] PlaceRPC admin={admin} god={god} guest={guest}");
                Entity entity = Entity.Null;
                TileCD tile;
                int tileset;
                TileType tileType;
                int2 pos;
                ObjectID objectID;
                int variation;
                DynamicBuffer<ContainedObjectsBuffer> containers = default;
                switch (rpc.Op)
                {
                    case PlaceOperator.Place:
                        rpc.Place(out int id, out int2 origin, out int orientation);
                        //Debug.Log($"[BB] Place start id={id} origin={origin} orientation={orientation}");
                        if (!caches.TryGetValue((req.SourceConnection, id), out var cache))
                        {
                            //Debug.LogWarning($"[BB] Place id={id}: cache NOT FOUND");
                            break;
                        }
                        if (!cache.Completed)
                        {
                            //Debug.LogWarning($"[BB] Place id={id}: cache incomplete {cache.Count}/{cache.TotalChunks}");
                            break;
                        }
                        // 原样朝向直接用本体；其它朝向用主线程预先变换好的缓存
                        NativeList<PlaceCommand> activeCommands;
                        if (orientation == 0)
                        {
                            activeCommands = cache.Commands;
                        }
                        else if (orientation > 0 && orientation <= 7
                            && transformedCaches.TryGetValue(new BuildingCache.TransformKey
                            {
                                Connect = req.SourceConnection,
                                ID = id,
                                Orientation = (byte)orientation,
                            }, out activeCommands))
                        {
                            // 主线程已准备好
                        }
                        else
                        {
                            //Debug.LogWarning($"[BB] Place id={id}: transform for orientation {orientation} missing");
                            break;
                        }
                        //Debug.Log($"[BB] Place id={id}: executing {activeCommands.Length} commands");
                        int commandIndex = 0;
                        // 非 god 模式：先把背包按"可消耗单位"缓存在 native 字典里，
                        // 后续每条命令只做一次哈希查找，不用每次线性扫背包；
                        // 也避免同一帧内 invChange 还没生效导致重复扣同一种材料。
                        var pool = default(NativeParallelMultiHashMap<long, int>);
                        var tools = default(NativeParallelHashSet<long>);
                        var consume = default(NativeParallelHashMap<int, int>);
                        bool hasHoe = false;
                        if (!god && containedLookup.TryGetBuffer(playerE, out var bag))
                        {
                            int capacity = math.max(16, bag.Length * 2);
                            pool = new NativeParallelMultiHashMap<long, int>(capacity, Allocator.TempJob);
                            tools = new NativeParallelHashSet<long>(capacity, Allocator.TempJob);
                            consume = new NativeParallelHashMap<int, int>(capacity, Allocator.TempJob);
                            for (int i = 0; i < bag.Length; i++)
                            {
                                var slot = bag[i];
                                if (slot.objectID == ObjectID.None || slot.amount <= 0)
                                    continue;
                                if (PugDatabase.GetEntityObjectInfo(slot.objectID, database, slot.variation).objectType == ObjectType.Hoe)
                                    hasHoe = true;
                                var slotPrimary = PugDatabase.GetPrimaryPrefabEntity(slot.objectID, database);
                                int slotVariation = dropSpecificVariationLookup.HasComponent(slotPrimary) ? 0 : slot.variation;
                                long key = TakeKey(slot.objectID, slotVariation);
                                // 工具类（有耐久、不可堆叠）只要求"背包里有"，不消耗耐久
                                if (durabilityLookup.HasComponent(slotPrimary))
                                {
                                    tools.Add(key);
                                    continue;
                                }
                                for (int n = 0; n < slot.amount; n++)
                                    pool.Add(key, i);
                            }
                        }
                        // 出金率：原版种植 = 3% + 玩家 ChanceToGainRarePlant 条件(126)
                        float rareChance = 3f;
                        if (conditionsLookup.TryGetBuffer(playerE, out var playerConditions)
                            && playerConditions.Length > 126)
                            rareChance += playerConditions[126].value;
                        bool hasRandom = randomLookup.TryGetComponent(playerE, out _);
                        foreach (var command in activeCommands)
                        {
                            //Debug.Log($"[BB] cmd[{commandIndex}] op={command.Op} nums=({command.Num1},{command.Num2},{command.Num3},{command.Num4})");
                            switch (command.Op)
                            {
                                case PlaceOperator.Tile:
                                    var tileCommand = IPlaceCommand.ReadCommand<TileCommand>(command);
                                    tile = tileCommand.TileCD;
                                    tileset = tile.tileset;
                                    tileType = tile.tileType;
                                    pos = tileCommand.Pos + origin;
                                    // 空格占位层（tileset=2）：AddTile 在非创造模式直接丢弃，也不需要材料
                                    if (tileset == defaultTileset)
                                        break;
                                    // 已经是同类型同 tileset 的地面：不重复放，也不白扣材料
                                    if (tileType == TileType.ground
                                        && tileAccessor.HasTypeAndTileset(pos, TileType.ground, tileset))
                                        break;
                                    var objData = MiscHelper.TileToObject(tile, tileSetMap);
                                    objectID = objData.objectID;
                                    //Debug.Log($"[BB]  Tile {tileType}(set={tileset}) pos={pos} -> item={objectID} var={objData.variation}");
                                    if ((objectID is ObjectID.None or ObjectID.Bucket) && !tileAccessor.HasType(pos, TileType.ground))
                                    {
                                        //Debug.Log($"[BB]  Tile free place (no ground) {tileType} @ {pos}");
                                        EntityUtility.AddTile(tileset, tileType, pos, creative, tileChange);
                                        break;
                                    }
                                    // 找不到材料就不放置；返回 true 时才执行实际放置
                                    bool canPlaceTile = TryTakeForPlace(objectID, objData.variation, god, hasHoe, dropSpecificVariationLookup,
                                        database, pool, tools, consume);
                                    //Debug.Log($"[BB]  Tile take({objectID}) = {canPlaceTile}");
                                    if (!canPlaceTile)
                                        break;
                                    EntityUtility.AddTile(tileset, tileType, pos, creative, tileChange);
                                    //Debug.Log($"[BB]  Tile placed {tileType} @ {pos}");
                                    break;
                                case PlaceOperator.Entity:
                                    entity = Entity.Null;
                                    containers = default;
                                    var entityCommand = IPlaceCommand.ReadCommand<EntityCommand>(command);
                                    objectID = entityCommand.ObjectID;
                                    variation = entityCommand.Variation;
                                    // 种子：和原版种植一样按出金率掷一次，命中就把种子 variation 改成稀有
                                    if (hasRandom && rareChance > 0f)
                                    {
                                        int rareSeedVariation = 0;
                                        var seedPrefab = PugDatabase.GetPrimaryPrefabEntity(objectID, database, variation);
                                        if (seedPrefab != Entity.Null && propertiesLookup.HasComponent(seedPrefab))
                                            propertiesLookup[seedPrefab].TryGet(1273594437, out rareSeedVariation);
                                        if (rareSeedVariation > 0
                                            && randomLookup.GetRefRW(playerE).ValueRW.Value.NextFloat() < rareChance * 0.01f)
                                            variation = rareSeedVariation;
                                    }
                                    //Debug.Log($"[BB]  Entity {objectID} var={variation} pos={entityCommand.Pos}");
                                    // 找不到材料就不放置；返回 true 时才执行实际放置
                                    bool canPlaceEntity = TryTakeForPlace(objectID, entityCommand.Variation, god, hasHoe, dropSpecificVariationLookup,
                                        database, pool, tools, consume);
                                    //Debug.Log($"[BB]  Entity take({objectID}) = {canPlaceEntity}");
                                    if (!canPlaceEntity)
                                        break;
                                    entity = EntityUtility.CreateEntity(ecb, (entityCommand.Pos + origin).ToFloat3(), objectID, 1,
                                        database, out var prefab, variation);
                                    //Debug.Log($"[BB]  Entity created={entity} prefab={prefab}");
                                    if (entity != Entity.Null && containedLookup.TryGetBuffer(prefab, out var prefabContainers))
                                    {
                                        containers = ecb.SetBuffer<ContainedObjectsBuffer>(entity);
                                        for (int i = 0; i < prefabContainers.Length; i++)
                                            containers.Add(default);
                                        //Debug.Log($"[BB]  Entity container buffer len={prefabContainers.Length}");
                                    }
                                    else
                                    {
                                        //Debug.Log("[BB]  Entity has no container");
                                    }
                                    break;
                                case PlaceOperator.Direction:
                                    if (entity == Entity.Null)
                                    {
                                        //Debug.LogWarning("[BB]  Direction skipped: entity is Null");
                                        break;
                                    }
                                    var dir = IPlaceCommand.ReadCommand<DirectionCommand>(command);
                                    //Debug.Log($"[BB]  Direction {dir.Direction} entity={entity}");
                                    if (!dir.Direction.Equals(int2.zero))
                                    {
                                        ecb.SetComponent(entity, new DirectionCD() { direction = dir.Direction.ToFloat3() });
                                    }
                                    break;
                                case PlaceOperator.Paint:
                                    if (entity == Entity.Null)
                                    {
                                        //Debug.LogWarning("[BB]  Paint skipped: entity is Null");
                                        break;
                                    }
                                    var paint = IPlaceCommand.ReadCommand<PaintCommand>(command);
                                    //Debug.Log($"[BB]  Paint {paint.Color} entity={entity}");
                                    if (paint.Color != PaintableColor.Unpainted)
                                    {
                                        ecb.SetComponent(entity, new PaintableObjectCD() { color = paint.Color });
                                    }
                                    break;
                                case PlaceOperator.ObjFilter:
                                    if (entity == Entity.Null)
                                    {
                                        //Debug.LogWarning("[BB]  ObjFilter skipped: entity is Null");
                                        break;
                                    }
                                    var filter = IPlaceCommand.ReadCommand<ObjFilterCommand>(command);
                                    //Debug.Log($"[BB]  ObjFilter {filter.Type} {filter.Object} var={filter.Variation} entity={entity}");
                                    // Only what the game itself sets (InventoryUtility.AddFilter): a whitelist of one item.
                                    // SetComponent does nothing on an object without a filter, so a filter in the file
                                    // never adds one to, say, a chest. (AddComponent would, and it would not set the value
                                    // on objects that already have one, like robot arms.)
                                    if (filter.Type == FilterType.Whitelist && filter.Object != ObjectID.None)
                                    {
                                        ecb.SetComponent(entity, new ObjectFilteringCD()
                                        {
                                            filterType = FilterType.Whitelist,
                                            filterObject = filter.Object,
                                            filterVariation = filter.Variation
                                        });
                                    }
                                    break;
                                case PlaceOperator.Container:
                                    if (entity == Entity.Null || !containers.IsCreated)
                                    {
                                        //Debug.LogWarning($"[BB]  Container skipped: entity={entity} bufferCreated={containers.IsCreated}");
                                        break;
                                    }
                                    var container = command.ReadAs<ContainerCommand>();
                                    objectID = container.ObjectID;
                                    var index = container.Index;
                                    //Debug.Log($"[BB]  Container idx={index} item={objectID} var={container.Variation} bufLen={containers.Length}");
                                    if (objectID != ObjectID.None && index >= 0 && index < containers.Length)
                                    {
                                        variation = container.Variation;
                                        bool canPlaceContainer = TryTakeForPlace(objectID, variation, god, hasHoe, dropSpecificVariationLookup,
                                            database, pool, tools, consume);
                                        //Debug.Log($"[BB]  Container take({objectID}) = {canPlaceContainer}");
                                        if (!canPlaceContainer)
                                            break;
                                        ref var info = ref PugDatabase.GetEntityObjectInfo(objectID, database, variation);
                                        containers[index] = new()
                                        {
                                            objectData = new()
                                            {
                                                objectID = container.ObjectID,
                                                variation = variation,
                                                amount = info.isStackable ? 1 : info.initialAmount,
                                            }
                                        };
                                        //Debug.Log($"[BB]  Container placed idx={index} item={objectID}");
                                    }
                                    else
                                    {
                                        //Debug.LogWarning($"[BB]  Container skipped idx={index} item={objectID}");
                                    }
                                    break;
                            }
                            commandIndex++;
                        }
                        if (consume.IsCreated)
                        {
                            // 需要扣的一次算好，按槽位合并成一条 inventoryChange，避免每条命令都排一次
                            foreach (var pair in consume)
                            {
                                invChange.Add(new()
                                {
                                    inventoryChangeData = Create.ConsumeEntityAt(playerE, pair.Key, pair.Value, true, false)
                                });
                            }
                        }
                        if (pool.IsCreated)
                            pool.Dispose();
                        if (tools.IsCreated)
                            tools.Dispose();
                        if (consume.IsCreated)
                            consume.Dispose();
                        // 注意：放置模式里可以连续点多次，复用同一个 id，所以缓存不能在用完后释放，
                        // 只在连接断开（见 OnUpdate 末尾）和系统销毁时回收。
                        break;
                    case PlaceOperator.DestroyEntity:
                        rpc.DestroyEntity(out int ghostID, out var tick);
                        entity = ghostMap.Value[new SpawnedGhost(ghostID, tick)];
                        //Debug.Log($"[BB] DestroyEntity ghost={ghostID} tick={tick} entity={entity}");
                        if (entity != Entity.Null)
                        {
                            if (adminOnly && !admin)
                            {
                                //Debug.LogWarning("[BB] DestroyEntity rejected: admin required");
                                break;
                            }
                            if (healthLookup.TryGetComponent(entity, out var health))
                            {
                                var h = health;
                                h.health = 0;
                                ecb.SetComponent(entity, h);
                                //Debug.Log($"[BB] DestroyEntity set health=0 on {entity}");
                            }
                            else
                            {
                                destroyedLookup.SetComponentEnabled(entity, true);
                                //Debug.Log($"[BB] DestroyEntity destroyed flag on {entity}");
                            }
                            break;
                        }
                        //Debug.LogWarning($"[BB] DestroyEntity ghost={ghostID} not found");
                        break;
                    case PlaceOperator.DestroyTile:
                        rpc.DestroyTile(out tile, out pos);
                        tileType = tile.tileType;
                        tileset = tile.tileset;
                        //Debug.Log($"[BB] DestroyTile {tileType}(set={tileset}) @ {pos}");
                        if (adminOnly && !admin)
                        {
                            //Debug.LogWarning("[BB] DestroyTile rejected: admin required");
                            break;
                        }
                        EntityUtility.RemoveTile(tileset, tileType, pos, tileChange, tileAccessor);
                        switch (tileType)
                        {
                            case TileType.roofHole:
                            case TileType.dugUpGround:
                                break;
                            case TileType.water:
                                tileChange.Add(new TileUpdateBuffer
                                {
                                    command = TileUpdateBuffer.Command.Add,
                                    position = pos,
                                    tile = new TileCD
                                    {
                                        tileType = TileType.pit
                                    }
                                });
                                break;
                        }
                        var obj = MiscHelper.TileToObject(tile, tileSetMap);
                        if (PugDatabase.GetEntityObjectInfo(obj.objectID, database, obj.variation).isStackable)
                        {
                            obj.amount = 1;
                            EntityUtility.DropNewEntity(ecb, new() { objectData = obj }, pos.ToFloat3(), database, playerE, true);
                        }
                        //Debug.Log($"[BB] DestroyTile dropped {obj.objectID} @ {pos}");
                        break;
                }
            })
                .WithName("PlaceBuildingSystem")
                .WithBurst()
                .Schedule();

            // 连接断开后清掉它没消费掉的缓存，否则 NativeList 会一直挂着
            if (!caches.IsEmpty)
            {
                var stale = new NativeList<BuildingCache.Key>(Allocator.Temp);
                foreach (var pair in caches)
                {
                    if (!EntityManager.Exists(pair.Key.Connect))
                        stale.Add(pair.Key);
                }
                for (int i = 0; i < stale.Length; i++)
                {
                    var cache = caches[stale[i]];
                    cache.Dispose();
                    caches.Remove(stale[i]);
                    //Debug.Log($"[BB] Cache dropped for closed connection {stale[i].Connect}");
                }
                stale.Dispose();
            }
            if (!transformed.IsEmpty)
            {
                var stale = new NativeList<BuildingCache.TransformKey>(Allocator.Temp);
                foreach (var pair in transformed)
                {
                    if (!EntityManager.Exists(pair.Key.Connect))
                        stale.Add(pair.Key);
                }
                for (int i = 0; i < stale.Length; i++)
                    RemoveTransform(stale[i]);
                stale.Dispose();
            }
            base.OnUpdate();
        }
        protected override void OnDestroy()
        {
            foreach (var entry in caches)
            {
                entry.Value.Dispose();
            }
            caches.Dispose();
            if (transformed.IsCreated)
            {
                ClearTransforms();
                transformed.Dispose();
            }
        }

        // 主线程：把本帧需要放置的“非原样朝向”命令从本体变换出来并缓存。
        // 只拷一次命令 + 每种朝向变换一次；同一个 (连接, 缓存 ID, 朝向) 不会重复算。
        private void PrepareTransforms()
        {
            using var rpcs = placeQuery.ToEntityArray(Allocator.Temp);
            // 先算清楚这一帧到底要补哪些朝向：不够预算就整体清一次，
            // 绝不能在添加过程中清 —— 那会把同一帧先算好的条目也扔掉。
            pendingTransforms.Clear();
            int needed = 0;
            for (int i = 0; i < rpcs.Length; i++)
            {
                var e = rpcs[i];
                var rpc = EntityManager.GetComponentData<PlaceCommandRPC>(e);
                if (rpc.Op != PlaceOperator.Place)
                    continue;
                rpc.Place(out int id, out _, out int orientation);
                if (orientation <= 0 || orientation > 7)
                    continue;
                var req = EntityManager.GetComponentData<ReceiveRpcCommandRequest>(e);
                var key = new BuildingCache.Key { Connect = req.SourceConnection, ID = id };
                if (!caches.TryGetValue(key, out var cache) || !cache.Completed)
                    continue;
                var tkey = new BuildingCache.TransformKey
                {
                    Connect = req.SourceConnection,
                    ID = id,
                    Orientation = (byte)orientation,
                };
                if (transformed.ContainsKey(tkey))
                    continue;
                pendingTransforms.Add(new PendingTransform
                {
                    Key = tkey,
                    ID = id,
                    Orientation = orientation,
                });
                needed += cache.Commands.Length;
            }
            if (needed > 0 && transformedCommands + needed > TransformCacheBudget)
                ClearTransforms();

            for (int i = 0; i < pendingTransforms.Count; i++)
            {
                var pending = pendingTransforms[i];
                if (!caches.TryGetValue(new BuildingCache.Key { Connect = pending.Key.Connect, ID = pending.ID }, out var cache))
                    continue;
                transformScratch.Clear();
                for (int c = 0; c < cache.Commands.Length; c++)
                    transformScratch.Add(cache.Commands[c]);
                BlueprintTransform.OrientationFromKey(pending.Orientation, out int rot, out bool flipX, out bool flipY);
                // 和客户端同一个方法、同一份本体：客户端预览用的就是这张表里的结果
                var result = BlueprintTransform.Apply(transformScratch, rot, flipX, flipY,
                    TryResolveEntityMeta, out _);
                var list = new NativeList<PlaceCommand>(result.Count, Allocator.Persistent);
                for (int c = 0; c < result.Count; c++)
                    list.Add(result[c]);
                transformed.Add(pending.Key, list);
                transformedCommands += list.Length;
                //Debug.Log($"[BB] transform id={pending.ID} orientation={pending.Orientation}: {result.Count} commands");
            }
        }

        private struct PendingTransform
        {
            public BuildingCache.TransformKey Key;
            public int ID;
            public int Orientation;
        }
        private readonly List<PendingTransform> pendingTransforms = new();

        private void ClearTransforms()
        {
            if (!transformed.IsCreated)
                return;
            foreach (var pair in transformed)
                pair.Value.Dispose();
            transformed.Clear();
            transformedCommands = 0;
        }

        private void RemoveTransform(BuildingCache.TransformKey key)
        {
            if (!transformed.TryGetValue(key, out var list))
                return;
            transformedCommands -= list.Length;
            list.Dispose();
            transformed.Remove(key);
        }

        private bool TryResolveEntityMeta(ObjectID id, int variation, out BlueprintEntityMeta meta)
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

        private void DropTransforms(Entity connect, int id)
        {
            if (transformed.IsEmpty)
                return;
            var keys = new NativeList<BuildingCache.TransformKey>(Allocator.Temp);
            foreach (var pair in transformed)
            {
                if (pair.Key.Connect == connect && pair.Key.ID == id)
                    keys.Add(pair.Key);
            }
            for (int i = 0; i < keys.Length; i++)
                RemoveTransform(keys[i]);
            keys.Dispose();
        }
        // 材料缓存 key：(objectID, variation) 打包成 long。
        public static long TakeKey(ObjectID objectID, int variation) => ((long)(int)objectID << 32) | (uint)variation;

        public static bool TryTakeForPlace(ObjectID objectID, int variation, bool free, bool hasHoe,
            in ComponentLookup<AlwaysDropSpecificVariationCD> dropSpecificVariationLookup,
            BlobAssetReference<PugDatabase.PugDatabaseBank> database,
            NativeParallelMultiHashMap<long, int> pool, NativeParallelHashSet<long> tools,
            NativeParallelHashMap<int, int> consume)
        {
            if (free)
                return true;
            // 铺土：背包里有任意锄头即可，且不消耗（hasHoe 在放置开始时算好）
            if (objectID == ObjectID.WoodHoe && hasHoe)
                return true;

            Entity primary = PugDatabase.GetPrimaryPrefabEntity(objectID, database);
            int findVariation = dropSpecificVariationLookup.HasComponent(primary) ? 0 : variation;
            long key = TakeKey(objectID, findVariation);
            // 工具类（有耐久）只要背包里有就不消耗
            if (tools.IsCreated && tools.Contains(key))
                return true;
            // pool 里每个可消耗单位一条记录，取出即删除，所以同一帧内不会重复扣同一种材料
            if (!pool.IsCreated || !pool.TryGetFirstValue(key, out int slot, out var it))
            {
                //Debug.LogWarning($"[BB]  Take({objectID}) NOT FOUND (variation={findVariation})");
                return false;
            }
            pool.Remove(it);
            consume.TryGetValue(slot, out int count);
            consume[slot] = count + 1;
            return true;
        }
    }
}
