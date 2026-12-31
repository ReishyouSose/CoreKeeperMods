using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using PlayerEquipment;
using Pug.UnityExtensions;
using PugTilemap;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Systems
{

    // 服务端权威的框选/单击/撤销/清空 + 拖动预览。
    // 选择集合、布尔运算、历史、命令缓存都在这里；客户端只保留显示投影和命令组。
    [UpdateInGroup(typeof(EquipmentUpdateSystemGroup))]
    [UpdateBefore(typeof(BlockInputSystem))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial class BuildingSelectServer : PugSimulationSystemBase
    {
        private const int MaxBoxSide = 512;

        private EntityQuery query;
        private EntityQuery actionQuery;
        private EntityArchetype saveArchetype;
        private EntityArchetype displayArchetype;
        private EntityArchetype placeReceiveArchetype;
        // 保存时 pin 的服务端蓝图 ID：负数，和客户端上传的正数 ID 分开
        private int pinId;
        private ComponentLookup<PaintableObjectCD> paintLookup;
        private ComponentLookup<ObjectFilteringCD> filterLookup;
        private ComponentLookup<GhostInstance> ghostLookup;
        private ComponentLookup<InventoryAutoTransferEnabledCD> decorLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private ComponentLookup<SelectionOptionCD> optionLookup;
        private ComponentLookup<ClientInput> inputLookup;
        private ComponentLookup<ReceiveRpcCommandRequest> rpcRequestLookup;
        private ComponentLookup<PlantCD> plantLookup;
        private BufferLookup<ContainedObjectsBuffer> containerLookup;
        private BufferLookup<InventoryBuffer> invLookup;
        private BufferLookup<TileTargetStateBuffer> stateLookup;
        private BufferLookup<EntityTargetStateBuffer> entityStateLookup;
        private TileAccessor tileAccessor;
        // 自己创建的 TileTargetBuffer 单例实体：用 EntityManager 取 buffer，避免 helper 里调 SystemAPI
        private Entity tileTargetEntity;
        // 自己创建的 EntityTargetBuffer 单例实体
        private Entity entityTargetEntity;
        // 墙饰判定缓存：(ObjectID, Variation) -> 是否墙挂形态
        private readonly Dictionary<(ObjectID, int), bool> wallDecorCache = new();

        // 实体侧当前开关：墙饰是否包含；其余是附加数据/庄稼采集开关。
        private struct EntityCaptureFlags
        {
            public bool WallDecor;
            public bool Painted;
            public bool Filtered;
            public bool Crop;
            public bool ContainerItems;
        }

        private readonly Dictionary<Entity, PlayerSelection> selections = new();
        // 支持的目标物块类型（来自 TileTargetDataBlock 数据块）：保存/销毁只放行这些类型
        private readonly HashSet<int> supportedTileTypes = new();
        // 复用扫描/编码缓冲，减少每次提交的 GC
        private readonly List<SelectedEntity> captureEntities = new();
        private readonly List<SelectedTiles> captureTiles = new();
        private readonly List<SelectedEntity> clickEntities = new();
        private readonly List<SelectedTiles> clickTiles = new();
        private readonly List<byte> displayBuffer = new();
        // 保存后通知服务端清空选择（BlueprintStateChangeServer 入队）
        private static readonly Queue<Entity> clearRequests = new();
        private EntityCommandBuffer ecb;

        protected override void OnCreate()
        {
            EntityQueryDesc desc = new()
            {
                All = new ComponentType[] { typeof(PlaceableCD) },
                Options = EntityQueryOptions.IncludeDisabledEntities,
            };
            query = EntityManager.CreateEntityQuery(desc);
            // 所有客户端选择操作共用一个 RPC + 一个查询
            actionQuery = EntityManager.CreateEntityQuery(typeof(SelectOperateRPC), typeof(ReceiveRpcCommandRequest));
            saveArchetype = EntityManager.CreateArchetype(typeof(SelectionSaveChunkRPC), typeof(SendRpcCommandRequest));
            displayArchetype = EntityManager.CreateArchetype(typeof(SelectionDisplayChunkRPC), typeof(SendRpcCommandRequest));
            placeReceiveArchetype = EntityManager.CreateArchetype(typeof(PlaceCommandRPC), typeof(ReceiveRpcCommandRequest));

            paintLookup = SystemAPI.GetComponentLookup<PaintableObjectCD>(true);
            filterLookup = SystemAPI.GetComponentLookup<ObjectFilteringCD>(true);
            ghostLookup = SystemAPI.GetComponentLookup<GhostInstance>(true);
            decorLookup = SystemAPI.GetComponentLookup<InventoryAutoTransferEnabledCD>(true);
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>(true);
            optionLookup = SystemAPI.GetComponentLookup<SelectionOptionCD>();
            inputLookup = SystemAPI.GetComponentLookup<ClientInput>(true);
            rpcRequestLookup = SystemAPI.GetComponentLookup<ReceiveRpcCommandRequest>(true);
            plantLookup = SystemAPI.GetComponentLookup<PlantCD>(true);
            containerLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>(true);
            invLookup = SystemAPI.GetBufferLookup<InventoryBuffer>(true);
            stateLookup = SystemAPI.GetBufferLookup<TileTargetStateBuffer>(true);
            entityStateLookup = SystemAPI.GetBufferLookup<EntityTargetStateBuffer>(true);

            NeedDatabase();
            var e = EntityManager.CreateSingletonBuffer<TileTargetBuffer>("TileTargetBuffer");
            tileTargetEntity = e;
            var buffer = EntityManager.GetBuffer<TileTargetBuffer>(e);
            if (ScriptableData.TryGetDataBlocks<TileTargetDataBlock>(out var dataBlocks))
            {
                var datas = TileTargetDataBlock.GetSortedArray(dataBlocks);
                foreach (var dataBlock in datas)
                {
                    var t = dataBlock.TileType;
                    buffer.Add(new() { TileType = t });
                }
            }
            RequireForUpdate<TileTargetBuffer>();
            var ee = EntityManager.CreateSingletonBuffer<EntityTargetBuffer>("EntityTargetBuffer");
            entityTargetEntity = ee;
            var entityBuffer = EntityManager.GetBuffer<EntityTargetBuffer>(ee);
            foreach (EntityTargetType target in System.Enum.GetValues(typeof(EntityTargetType)))
                entityBuffer.Add(new() { Type = target });
            RequireForUpdate<EntityTargetBuffer>();
            supportedTileTypes.Clear();
            foreach (var item in buffer)
                supportedTileTypes.Add((int)item.TileType);
            base.OnCreate();
        }

        protected override void OnStartRunning()
        {
            tileAccessor = CreateTileAccessor();
            base.OnStartRunning();
        }

        protected override void OnUpdate()
        {
            ecb = CreateCommandBuffer();
            DrainClearRequests();
            HandleActions();
            PruneSelections();
            base.OnUpdate();
        }

        // 一个 RPC 入口：按 Action 分发。处理顺序 = RPC 创建（发送）顺序。
        private void HandleActions()
        {
            if (actionQuery.IsEmpty)
                return;
            using var rpcs = actionQuery.ToEntityArray(Allocator.Temp);
            foreach (var rpcEntity in rpcs)
            {
                var rpc = EntityManager.GetComponentData<SelectOperateRPC>(rpcEntity);
                ecb.DestroyEntity(rpcEntity);
                if (!TryPlayer(rpcEntity, rpc.Player, out var connection))
                    continue;
                switch (rpc.Op)
                {
                    case SelectOperate.Commit:
                        HandleCommit(rpc);
                        break;
                    case SelectOperate.Undo:
                        HandleUndo(rpc);
                        break;
                    case SelectOperate.Clear:
                        HandleClear(rpc);
                        break;
                    case SelectOperate.Tile:
                        HandleTile(rpc);
                        break;
                    case SelectOperate.EntityState:
                        HandleEntityState(rpc);
                        break;
                    case SelectOperate.Click:
                        HandleClick(rpc);
                        break;
                    case SelectOperate.Save:
                        HandleSave(rpc, connection);
                        break;
                    case SelectOperate.Destroy:
                        HandleDestroy(rpc, connection);
                        break;
                    case SelectOperate.DisplaySync:
                        HandleDisplaySync(rpc);
                        break;
                }
            }
        }



        // 松手提交：按框扫描世界 -> 应用到权威选区 -> 记历史。客户端本地已经算过显示，不需要回包。
        private void HandleCommit(in SelectOperateRPC rpc)
        {
            var option = optionLookup[rpc.Player];
            if (!option.Open || option.Place || (!option.EntityEnabled && !option.TileEnabled))
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            int dx = math.abs(rpc.B.x - rpc.A.x);
            int dy = math.abs(rpc.B.y - rpc.A.y);
            if (dx > MaxBoxSide || dy > MaxBoxSide)
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }

            var sel = GetSelection(rpc.Player);
            var selectOp = (SelectionOperator)rpc.Operator;
            if (!selectOp.IsBox())
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            var entityFlags = GetEntityFlags(rpc.Player);
            CaptureBox(rpc.Player, rpc.A, rpc.B, option.EntityEnabled, option.TileEnabled, entityFlags,
                out var boxEntities, out var boxTiles);
            var change = SelectionOps.ApplyOp(sel, option.EntityEnabled, option.TileEnabled,
                selectOp.ToBox(), boxEntities, boxTiles);
            if (change.IsEmpty)
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            SelectionOps.PushHistory(sel, change);
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }

        // 按框扫描世界（服务端唯一一次全量查询；客户端只拉附近数据用于显示）
        private void CaptureBox(Entity player, int2 start, int2 end,
            bool entities, bool tiles, in EntityCaptureFlags flags,
            out List<SelectedEntity> entitiesOut, out List<SelectedTiles> tilesOut)
        {
            int2 min = math.min(start, end);
            int2 max = math.max(start, end);
            Rect rect = new(min.x, min.y, max.x - min.x, max.y - min.y);
            captureEntities.Clear();
            captureTiles.Clear();
            if (entities)
            {
            // 按 chunk 直接拿数组：省掉 ToEntityArray 的复制，也省掉每实体 3 次 ComponentLookup
            // 同上：普通 helper 里用 EntityManager 的 type handle，避免 SystemAPI 的代码替换桩
            var entityHandle = EntityManager.GetEntityTypeHandle();
            var objHandle = EntityManager.GetComponentTypeHandle<ObjectDataCD>(true);
            var transHandle = EntityManager.GetComponentTypeHandle<LocalTransform>(true);
            var dirHandle = EntityManager.GetComponentTypeHandle<DirectionCD>(true);
            using (var chunks = query.ToArchetypeChunkArray(Allocator.Temp))
            {
                foreach (var chunk in chunks)
                {
                    // 组件是按 archetype 整块有的：缺基础组件的 chunk 里所有实体都会被过滤掉
                    if (!chunk.Has(ref objHandle) || !chunk.Has(ref transHandle))
                        continue;
                    var objs = chunk.GetNativeArray(ref objHandle);
                    var trans = chunk.GetNativeArray(ref transHandle);
                    var ents = chunk.GetNativeArray(entityHandle);
                    // chunk 级粗筛：整块实体的位置都不在框附近就跳过，省掉逐实体的数据库查询
                    float wxMin = float.MaxValue, wxMax = float.MinValue;
                    float wzMin = float.MaxValue, wzMax = float.MinValue;
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        var p = trans[i].Position;
                        wxMin = math.min(wxMin, p.x);
                        wxMax = math.max(wxMax, p.x);
                        wzMin = math.min(wzMin, p.z);
                        wzMax = math.max(wzMax, p.z);
                    }
                    const float chunkMargin = 8f;
                    if (wxMax < min.x - chunkMargin || wxMin > max.x + chunkMargin
                        || wzMax < min.y - chunkMargin || wzMin > max.y + chunkMargin)
                        continue;
                    bool hasDir = chunk.Has(ref dirHandle);
                    var dirs = hasDir ? chunk.GetNativeArray(ref dirHandle) : default;
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        // 附加数据/庄稼开关：庄稼关掉时完全不抓
                        if (!flags.Crop && plantLookup.HasComponent(ents[i]))
                            continue;
                        if (!flags.WallDecor && EntityFilter.IsWallDecor(EntityManager, database, wallDecorCache,
                                objs[i].objectID, objs[i].variation))
                            continue;
                        // 基础字段直接用，命中后才补容器/颜色/ghost
                        MakeBasic(ents[i], objs[i], trans[i], hasDir ? dirs[i] : default,
                            out var basic, out var basicRect);
                        if (!MiscHelper.IntersectsCells(basic, min, max))
                            continue;
                        CaptureDetails(ents[i], ref basic, flags);
                        captureEntities.Add(basic);
                    }
                }
            }
            }
            if (tiles)
            {
                using var targets = BuildTargets(player);
                for (int x = min.x; x <= max.x; x++)
                {
                    for (int y = min.y; y <= max.y; y++)
                    {
                        var cell = CaptureTileCell(player, new int2(x, y), targets);
                        if (cell.Tiles.Count > 0)
                            captureTiles.Add(cell);
                    }
                }
            }
            entitiesOut = captureEntities;
            tilesOut = captureTiles;
        }

        // 撤销/重做：历史在服务端，客户端本地重放自己的 op 列表。
        private void HandleUndo(in SelectOperateRPC rpc)
        {
            var sel = GetSelection(rpc.Player);
            SelectionChange change;
            if (rpc.Flag)
            {
                if (sel.Redo.Count == 0)
                    return;
                change = sel.Redo[^1];
                sel.Redo.RemoveAt(sel.Redo.Count - 1);
                SelectionOps.ApplyChange(sel, change);
                sel.Undo.Add(change);
                if (sel.Undo.Count > PlayerSelection.MaxHistory)
                    sel.Undo.RemoveAt(0);
            }
            else
            {
                if (sel.Undo.Count == 0)
                    return;
                var original = sel.Undo[^1];
                sel.Undo.RemoveAt(sel.Undo.Count - 1);
                change = SelectionOps.Invert(original);
                SelectionOps.ApplyChange(sel, change);
                sel.Redo.Add(original);
            }
            // 撤销/重做后把受影响的顶层开关打开，客户端 UI/显示层跟随 SelectionOptionCD
            SwitchLayers(rpc.Player, change);
            // 把变化同步给客户端，否则选择框/高亮不会刷新（看起来就像撤销没反应）
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }

        // 清空：单层或全部，客户端只收 Reset 增量。
        private void HandleClear(in SelectOperateRPC rpc)
        {
            var sel = GetSelection(rpc.Player);
            var option = optionLookup[rpc.Player];
            bool entities = rpc.Flag || option.EntityEnabled;
            bool tiles = rpc.Flag || option.TileEnabled;
            var change = new SelectionChange
            {
                Layer = rpc.Layer,
                HasEntities = entities,
                HasTiles = tiles,
            };
            if (entities && sel.Entities.Count > 0)
            {
                change.ResetEntities = true;
                change.RemovedEntities.AddRange(sel.Entities.Values);
                sel.Entities.Clear();
            }
            if (tiles && sel.Tiles.Count > 0)
            {
                change.ResetTiles = true;
                change.RemovedTiles.AddRange(CloneTiles(sel.Tiles.Values));
                sel.Tiles.Clear();
            }
            SelectionOps.PushHistory(sel, change);
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }

        // 详情面板里切换某个物块层：服务端权威。
        private void HandleTile(in SelectOperateRPC rpc)
        {
            var sel = GetSelection(rpc.Player);
            if (!sel.Tiles.TryGetValue(rpc.A, out var cell) || cell.Tiles == null)
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            var tile = new TileCD { tileset = rpc.Tileset, tileType = (TileType)rpc.TileType };
            // 只接受支持的目标类型，避免伪造 RPC 把不支持的层写进权威选区
            if (!supportedTileTypes.Contains((int)tile.tileType)
                || !cell.Tiles.TryGetValue(tile, out var state))
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            var before = cell.Copy();
            cell.Tiles[tile] = !state;
            sel.Tiles[rpc.A] = cell;
            var change = new SelectionChange { Layer = SelectionLayer.Tile, HasTiles = true };
            change.RemovedTiles.Add(before);
            change.AddedTiles.Add(cell.Copy());
            SelectionOps.PushHistory(sel, change);
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }

        // 详情面板里切换单个实体的 Include（是否参与保存/销毁）
        private void HandleEntityState(in SelectOperateRPC rpc)
        {
            var sel = GetSelection(rpc.Player);
            var key = new SelectedEntity
            {
                ObjectID = (ObjectID)rpc.ObjectID,
                Variation = rpc.Variation,
                Position = rpc.A,
                Direction = rpc.Direction,
                GhostID = rpc.GhostID,
                GhostSpawnTick = rpc.GhostSpawnTick,
            };
            if (!sel.Entities.TryGetValue(key, out var group) || group.Entity.Include == rpc.Include)
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            var before = group;
            var after = new EntityGroup
            {
                Entity = group.Entity,
            };
            after.Entity.Include = rpc.Include;
            sel.Entities[key] = after;
            var change = new SelectionChange { Layer = SelectionLayer.Entity, HasEntities = true };
            change.RemovedEntities.Add(before);
            change.AddedEntities.Add(after);
            SelectionOps.PushHistory(sel, change);
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }

        // 单击选择：服务端按格子查实体/物块，按顶层开关同时应用 Add/Remove。
        private void HandleClick(in SelectOperateRPC rpc)
        {
            var option = optionLookup[rpc.Player];
            if (!option.Open || option.Place || (!option.EntityEnabled && !option.TileEnabled))
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }

            var sel = GetSelection(rpc.Player);
            var selectOp = (SelectionOperator)rpc.Operator;
            if (!selectOp.IsClick())
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            var flags = GetEntityFlags(rpc.Player);
            clickEntities.Clear();
            clickTiles.Clear();
            int2 point = rpc.A;

            if (option.EntityEnabled)
            {
                var entityHandle = EntityManager.GetEntityTypeHandle();
                var objHandle = EntityManager.GetComponentTypeHandle<ObjectDataCD>(true);
                var transHandle = EntityManager.GetComponentTypeHandle<LocalTransform>(true);
                var dirHandle = EntityManager.GetComponentTypeHandle<DirectionCD>(true);
                using (var chunks = query.ToArchetypeChunkArray(Allocator.Temp))
                {
                    foreach (var chunk in chunks)
                    {
                        if (!chunk.Has(ref objHandle) || !chunk.Has(ref transHandle))
                            continue;
                        var objs = chunk.GetNativeArray(ref objHandle);
                        var trans = chunk.GetNativeArray(ref transHandle);
                        var ents = chunk.GetNativeArray(entityHandle);
                        bool hasDir = chunk.Has(ref dirHandle);
                        var dirs = hasDir ? chunk.GetNativeArray(ref dirHandle) : default;
                        for (int i = 0; i < chunk.Count; i++)
                        {
                            if (!flags.Crop && plantLookup.HasComponent(ents[i]))
                                continue;
                            if (!flags.WallDecor && EntityFilter.IsWallDecor(EntityManager, database, wallDecorCache,
                                    objs[i].objectID, objs[i].variation))
                                continue;
                            MakeBasic(ents[i], objs[i], trans[i], hasDir ? dirs[i] : default,
                                out var basic, out var basicRect);
                            if (!MiscHelper.ContainsCell(basic, point))
                                continue;
                            CaptureDetails(ents[i], ref basic, flags);
                            clickEntities.Add(basic);
                        }
                    }
                }
            }

            if (option.TileEnabled)
            {
                var cell = CaptureTileCell(rpc.Player, point);
                if (cell.Tiles.Count > 0)
                    clickTiles.Add(cell);
            }

            var boxOp = selectOp.ToClick() == ClickOperator.Add
                ? BoxOperator.Add : BoxOperator.Subtract;
            var change = SelectionOps.ApplyOp(sel, option.EntityEnabled, option.TileEnabled,
                boxOp, clickEntities, clickTiles);
            if (change.IsEmpty)
            {
                SendDisplayDelta(rpc.Player, new SelectionDisplayDelta());
                return;
            }
            SelectionOps.PushHistory(sel, change);
            SendDisplayDelta(rpc.Player, SelectionOps.ToDisplay(change));
        }


        // 保存：服务器按“操作时快照”的选区生成命令 -> pin 到放置缓存 -> 回传命令 -> 清空选区
        private void HandleSave(in SelectOperateRPC rpc, Entity connection)
        {
            var sel = GetSelection(rpc.Player);
            // 只保存“支持的目标类型”，但不再看玩家的层开关：具体哪一层由每格 state 决定
            var commands = SelectionOps.BuildCommands(sel, supportedTileTypes, out _, out var size);
            if (commands.Count == 0)
            {
                SendSaveResult(rpc.Player, rpc.ID, 0, default, null);
                return;
            }
            int blueprintID = --pinId;
            BuildingPlaceServer.EnqueueServerCache(connection, blueprintID, commands);
            ClearAuthoritative(sel);
            SendDisplayReset(rpc.Player);
            SendSaveResult(rpc.Player, rpc.ID, blueprintID, size, commands);
        }

        private void ClearAuthoritative(PlayerSelection sel)
        {
            sel.Entities.Clear();
            sel.Tiles.Clear();
            sel.Undo.Clear();
            sel.Redo.Clear();
        }

        private void SendSaveResult(Entity player, int id, int blueprintID, int2 size, List<PlaceCommand> commands)
        {
            if (!TryPlayerConnection(player, out var connection))
                return;
            int total = commands?.Count ?? 0;
            int chunkSize = PlaceCommandChunkRPC.ChunkSize;
            int chunks = math.max(1, (total + chunkSize - 1) / chunkSize);
            for (int i = 0; i < chunks; i++)
            {
                int start = i * chunkSize;
                int end = math.min(total, start + chunkSize);
                var payload = new SelectionSaveChunkRPC
                {
                    ID = id,
                    BlueprintID = blueprintID,
                    Index = i,
                    Chunks = chunks,
                    Total = total,
                    Size = size,
                };
                for (int j = start; j < end; j++)
                    commands[j].WriteTo(ref payload.Data);
                var e = ecb.CreateEntity(saveArchetype);
                ecb.SetComponent(e, payload);
                ecb.SetComponent(e, new SendRpcCommandRequest { TargetConnection = connection });
            }
        }

        // 销毁：服务端按权威选区解析，转成和客户端一样的 DestroyEntity/DestroyTile 命令，
        // 交给 BuildingPlaceServer 统一走权限/掉落流程。
        private void HandleDestroy(in SelectOperateRPC rpc, Entity connection)
        {
            if (!playerLookup.TryGetComponent(rpc.Player, out var playerGhost))
                return;
            bool admin = playerGhost.adminPrivileges > 0;
            // 和 BuildingPlaceServer 的拒绝条件一致：没权限就不动选区、也不发 Reset（客户端会把选区留着）
            if (!admin && WorldInfo.guestMode)
                return;
            if (BBConfig.DestoryPrivileges.Value && !admin)
                return;
            var sel = GetSelection(rpc.Player);
            foreach (var group in sel.Entities.Values)
            {
                var e = group.Entity;
                if (!e.Include)
                    continue;
                if (e.GhostID == 0 || e.GhostSpawnTick == 0)
                    continue;
                var ghost = new GhostInstance
                {
                    ghostId = e.GhostID,
                    spawnTick = new NetworkTick(e.GhostSpawnTick),
                };
                CreatePlaceCommand(PlaceCommandRPC.DestroyEntity(rpc.Player, ghost), connection);
            }
            foreach (var (pos, cell) in sel.Tiles)
            {
                if (cell.Tiles == null)
                    continue;
                foreach (var (tile, state) in cell.Tiles)
                {
                    // 只看每格自己的 state；同时限定在“支持的目标类型”内，
                    // 防止异常/伪造 RPC 把不支持的层打开后混进销毁
                    if (!state || !supportedTileTypes.Contains((int)tile.tileType))
                        continue;
                    CreatePlaceCommand(PlaceCommandRPC.DestroyTile(rpc.Player, tile, pos), connection);
                }
            }
            ClearAuthoritative(sel);
            SendDisplayReset(rpc.Player);
        }

        private void CreatePlaceCommand(PlaceCommandRPC command, Entity connection)
        {
            var e = ecb.CreateEntity(placeReceiveArchetype);
            ecb.SetComponent(e, command);
            ecb.SetComponent(e, new ReceiveRpcCommandRequest { SourceConnection = connection });
        }

        // 把这次操作的结果作为“显示增量”回传；空操作也要回（客户端靠修订号清乐观标志）
        private void SendDisplayDelta(Entity player, SelectionDisplayDelta data)
        {
            if (!TryPlayerConnection(player, out var connection))
                return;
            var sel = GetSelection(player);
            int revision = ++sel.Revision;
            try
            {
                SelectionDisplayCodec.Encode(data, displayBuffer);
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"[BuildingBlueprint] display delta encode failed: {ex}");
                return;
            }
            int total = displayBuffer.Count;
            int payload = SelectionDisplayChunkRPC.MaxPayloadBytes;
            int chunks = math.max(1, (total + payload - 1) / payload);
            for (int i = 0; i < chunks; i++)
            {
                int start = i * payload;
                int end = math.min(total, start + payload);
                var rpc = new SelectionDisplayChunkRPC
                {
                    Revision = revision,
                    Index = i,
                    Chunks = chunks,
                    TotalBytes = total,
                };
                for (int j = start; j < end; j++)
                    rpc.Data.Add(displayBuffer[j]);
                var e = ecb.CreateEntity(displayArchetype);
                ecb.SetComponent(e, rpc);
                ecb.SetComponent(e, new SendRpcCommandRequest { TargetConnection = connection });
            }
        }

        private void SendDisplayReset(Entity player)
        {
            SendDisplayDelta(player, new SelectionDisplayDelta { ResetAll = true });
        }

        // 客户端发现修订号不连续：回一次完整显示快照
        private void HandleDisplaySync(in SelectOperateRPC rpc)
        {
            var sel = GetSelection(rpc.Player);
            SendDisplayDelta(rpc.Player, SelectionOps.FullDisplay(sel));
        }

        // 保存后由 BlueprintStateChangeServer 通知清空选择（当前保存/销毁由 RPC 直接清，这里保留给旧入口）
        internal static void RequestClear(Entity player)
        {
            clearRequests.Enqueue(player);
        }

        private void DrainClearRequests()
        {
            while (clearRequests.Count > 0)
            {
                var player = clearRequests.Dequeue();
                if (!EntityManager.Exists(player) || !EntityManager.HasComponent<SelectionOptionCD>(player))
                    continue;
                var sel = GetSelection(player);
                sel.Entities.Clear();
                sel.Tiles.Clear();
                sel.Undo.Clear();
                sel.Redo.Clear();
                SendDisplayReset(player);
            }
        }

        private bool TryPlayer(Entity rpcEntity, Entity player, out Entity connection)
        {
            connection = Entity.Null;
            if (!playerLookup.TryGetComponent(player, out var ghost) || ghost.connection == Entity.Null)
                return false;
            // 选择组件只加在玩家上；不是玩家（或没挂上）的实体一律拒绝，避免后面查 lookup 抛异常
            if (!optionLookup.HasComponent(player))
                return false;
            var request = rpcRequestLookup[rpcEntity];
            if (request.SourceConnection != ghost.connection)
                return false;
            connection = ghost.connection;
            return true;
        }

        private bool TryPlayerConnection(Entity player, out Entity connection)
        {
            connection = Entity.Null;
            if (!playerLookup.TryGetComponent(player, out var ghost) || ghost.connection == Entity.Null)
                return false;
            connection = ghost.connection;
            return true;
        }

        private PlayerSelection GetSelection(Entity player)
        {
            if (!selections.TryGetValue(player, out var sel))
            {
                sel = new PlayerSelection();
                selections[player] = sel;
            }
            return sel;
        }

        private void PruneSelections()
        {
            if (selections.Count == 0)
                return;
            List<Entity> stale = null;
            foreach (var (player, _) in selections)
            {
                if (!EntityManager.Exists(player) || !EntityManager.HasComponent<SelectionOptionCD>(player))
                    (stale ??= new()).Add(player);
            }
            if (stale == null)
                return;
            foreach (var player in stale)
                selections.Remove(player);
        }



        // 只抓显示/筛选必需的字段（预览扫描用，不读容器）。
        // 基础字段已知（chunk 数组里直接取）时直接算：省掉每实体 3 次 lookup 和第二次数据库查询
        //（GetEntityRect 原来还会再查一次托管字典拿 prefabCornerOffset）。
        private void MakeBasic(Entity entity, in ObjectDataCD obj, in LocalTransform trans,
            in DirectionCD direction, out SelectedEntity entityData, out Rect rect)
        {
            ref var info = ref PugDatabase.GetEntityObjectInfo(obj.objectID, database, obj.variation);
            var size = direction.GetPrefabTileSize(info.prefabTileSize);
            entityData = new SelectedEntity
            {
                ObjectID = obj.objectID,
                X = size.x,
                Y = size.y,
                Variation = obj.variation,
                Position = trans.Position.RoundToInt2(),
                Direction = direction.direction.RoundToInt2(),
                Include = true,
                Entity = entity,
            };
            // 庄稼：存种子，不存苗。用蓝图直接复制成熟作物会破坏平衡，
            // 种子放下去会自己长成苗（金作物也一样，本来就得靠概率种出来）。
            if (plantLookup.HasComponent(entity))
            {
                entityData.ObjectID = (ObjectID)((int)obj.objectID - 1);   // Seed = Plant - 1
                entityData.Variation = 0;
                entityData.X = 1;
                entityData.Y = 1;
                entityData.Direction = default;
            }
            rect = MiscHelper.GetEntityRect(entityData, info.prefabCornerOffset);
        }

        // 完整捕获（颜色/过滤/容器/ghost），提交和单击时用。
        private void CaptureDetails(Entity entity, ref SelectedEntity entityData, in EntityCaptureFlags flags)
        {
            if (flags.Painted)
            {
                if (paintLookup.TryGetComponent(entity, out var paint))
                    entityData.Color = paint.color;
                else if (EntityManager.HasComponent<PaintableObjectCD>(entity))
                    entityData.Color = EntityManager.GetComponentData<PaintableObjectCD>(entity).color;
            }
            if (flags.Filtered && filterLookup.TryGetComponent(entity, out var filter)
                && filter.filterType == FilterType.Whitelist && filter.filterObject != ObjectID.None)
            {
                entityData.FilterType = filter.filterType;
                entityData.FilterObject = filter.filterObject;
                entityData.FilterVariation = filter.filterVariation;
            }
            if (flags.ContainerItems
                && !decorLookup.HasComponent(entity)
                && containerLookup.TryGetBuffer(entity, out var container)
                && invLookup.TryGetBuffer(entity, out var invs))
            {
                List<ContainerSlot> slots = null;
                foreach (var inv in invs)
                {
                    int start = inv.startIndex;
                    int end = start + inv.size;
                    for (int i = start; i < end && i < container.Length; i++)
                    {
                        var slot = container[i];
                        if (slot.objectID == ObjectID.None)
                            continue;
                        (slots ??= new()).Add(new ContainerSlot
                        {
                            Index = i,
                            ObjectID = slot.objectID,
                            Variation = slot.variation,
                        });
                    }
                }
                entityData.Containers = slots;
            }
            if (ghostLookup.TryGetComponent(entity, out var ghost) && ghost.spawnTick.IsValid)
            {
                entityData.GhostID = ghost.ghostId;
                entityData.GhostSpawnTick = ghost.spawnTick.TickIndexForValidTick;
            }
        }

        private SelectedTiles CaptureTileCell(Entity player, int2 pos)
        {
            using var targets = BuildTargets(player);
            return CaptureTileCell(player, pos, targets);
        }

        private SelectedTiles CaptureTileCell(Entity player, int2 pos, NativeHashSet<int> targets)
        {
            var cell = new SelectedTiles { Position = pos, Tiles = new() };
            // Count 不分配 NativeArray；空格直接构造 Get 的默认层，避免每个空格一次临时分配
            if (tileAccessor.Count(pos) == 0)
            {
                var fallback = TileAccessor.DefaultTile;
                cell.Tiles[fallback] = targets.Contains((int)fallback.tileType);
                return cell;
            }
            using var q = tileAccessor.Get(pos, Allocator.Temp);
            foreach (var tile in q)
                cell.Tiles[tile] = targets.Contains((int)tile.tileType);
            return cell;
        }

        // 撤销/重做后打开受影响的顶层开关：客户端 UI/显示层都跟 SelectionOptionCD 走。
        private void SwitchLayers(Entity player, SelectionChange change)
        {
            if (!optionLookup.HasComponent(player))
                return;
            var option = optionLookup[player];
            bool changed = false;
            if (change.HasEntities && !option.EntityEnabled)
            {
                option.EntityEnabled = true;
                changed = true;
            }
            if (change.HasTiles && !option.TileEnabled)
            {
                option.TileEnabled = true;
                changed = true;
            }
            if (!changed)
                return;
            option.Layer = option.EntityEnabled && !option.TileEnabled
                ? SelectionLayer.Entity : SelectionLayer.Tile;
            optionLookup[player] = option;
        }

        private NativeHashSet<int> BuildTargets(Entity player)
        {
            NativeHashSet<int> targets = new(16, Allocator.Temp);
            if (stateLookup.TryGetBuffer(player, out var tileState))
            {
                var tileTarget = EntityManager.GetBuffer<TileTargetBuffer>(tileTargetEntity);
                int n = math.min(tileTarget.Length, tileState.Length);
                for (int i = 0; i < n; i++)
                {
                    if (tileState[i].State)
                        targets.Add((int)tileTarget[i].TileType);
                }
            }
            return targets;
        }

        private EntityCaptureFlags GetEntityFlags(Entity player)
        {
            var flags = default(EntityCaptureFlags);
            if (!entityStateLookup.TryGetBuffer(player, out var states) || states.Length == 0)
            {
                // 旧玩家/异常情况：保持原来的“全都抓”行为
                flags.WallDecor = true;
                flags.Painted = true;
                flags.Filtered = true;
                flags.Crop = true;
                flags.ContainerItems = true;
                return flags;
            }

            var targets = EntityManager.GetBuffer<EntityTargetBuffer>(entityTargetEntity);
            int n = math.min(targets.Length, states.Length);
            for (int i = 0; i < n; i++)
            {
                if (!states[i].State)
                    continue;
                switch (targets[i].Type)
                {
                    case EntityTargetType.WallDecor: flags.WallDecor = true; break;
                    case EntityTargetType.Painted: flags.Painted = true; break;
                    case EntityTargetType.Filtered: flags.Filtered = true; break;
                    case EntityTargetType.Crop: flags.Crop = true; break;
                    case EntityTargetType.ContainerItems: flags.ContainerItems = true; break;
                }
            }
            return flags;
        }

        private static List<SelectedTiles> CloneTiles(IEnumerable<SelectedTiles> cells)
        {
            var list = new List<SelectedTiles>();
            foreach (var cell in cells)
                list.Add(cell.Copy());
            return list;
        }

        internal static void MarkPlaceable(Entity entity, GameObject authoringData, EntityManager entityManager)
        {
            if (authoringData.TryGetComponent<TileAuthoring>(out _))
                return;
            // 庄稼苗：虽然是可铲的（Diggable），但它不是物品、没有 icon，
            // 会被下面的 icon 检查挡掉。它本身是实体，放行。
            // authoring 可能挂在子物体上，用 InChildren 查。
            if (authoringData.GetComponentInChildren<PlantAuthoring>(true) != null)
            {
                entityManager.AddComponent<PlaceableCD>(entity);
                return;
            }
            // 种子和其它可挖/可铲实体：原逻辑
            if (authoringData.TryGetComponent<MineableAuthoring>(out _) || authoringData.TryGetComponent<DiggableAuthoring>(out _))
            {
                if (authoringData.TryGetComponent(out EntityMonoBehaviourData data))
                {
                    // A dedicated server build has no sprites, so icon is null for almost every prefab there.
                    // Fall back to PlaceableObjectAuthoring, which marks the objects a player can place.
                    if (data.objectInfo.icon == null && !authoringData.TryGetComponent<PlaceableObjectAuthoring>(out _))
                        return;
                    if (data.objectInfo.objectType == ObjectType.Critter)
                        return;
                }
                else if (!authoringData.TryGetComponent(out InventoryItemAuthoring _))
                    return;
                entityManager.AddComponent<PlaceableCD>(entity);
            }
        }

        internal static void AddSelectComponent(Entity entity, GameObject authoringData, EntityManager entityManager)
        {
            if (authoringData.TryGetComponent(out PlayerAuthoring _))
            {
                entityManager.AddComponent<SelectionOptionCD>(entity);
                var option = entityManager.GetComponentData<SelectionOptionCD>(entity);
                option.EntityEnabled = true;
                option.TileEnabled = true;
                entityManager.SetComponentData(entity, option);
                var target = entityManager.AddBuffer<TileTargetStateBuffer>(entity);
                if (ScriptableData.TryGetDataBlocks<TileTargetDataBlock>(out var dataBlocks))
                    target.Capacity = target.Length = dataBlocks.Count;
                var entityTarget = entityManager.AddBuffer<EntityTargetStateBuffer>(entity);
                int entityTargetCount = System.Enum.GetValues(typeof(EntityTargetType)).Length;
                entityTarget.Capacity = entityTarget.Length = entityTargetCount;
                for (int i = 0; i < entityTarget.Length; i++)
                    entityTarget[i] = new() { State = true };
                Debug.Log("Add select component by blueprint");
            }
        }
    }
}
