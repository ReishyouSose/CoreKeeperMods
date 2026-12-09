using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.UI;
using PlayerEquipment;
using Pug.UnityExtensions;
using PugTilemap;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Systems
{
    // 客户端交互：拖动预览本地扫 ghost；松手本地乐观应用一份显示快照，
    // 服务器回显示增量后由 BoxSelector 收敛到可靠快照。
    [UpdateInGroup(typeof(EquipmentUpdateSystemGroup))]
    [UpdateBefore(typeof(BlockInputSystem))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class BuildingSelectClient : PugSimulationSystemBase
    {
        internal static BuildingSelectClient Ins { get; private set; }

        // 系统 state 已销毁时 Ins 可能还是旧的托管实例（OnCreate 失败等），
        // 直接访问 Enabled 会抛 "system state is not initialized..."。
        internal static bool IsAlive => Ins != null && Ins.World != null && Ins.World.IsCreated;

        internal static void SetEnabled(bool enabled)
        {
            if (!IsAlive)
                return;
            Ins.Enabled = enabled;
        }

        private const int MaxBoxSide = 512;

        private BlueprintUI ui;
        private ComponentLookup<SelectionOptionCD> optionLookup;
        private ComponentLookup<ClientInput> inputLookup;
        private BufferLookup<TileTargetStateBuffer> stateLookup;
        private BufferLookup<EntityTargetStateBuffer> entityStateLookup;
        private EntityQuery query;
        private NativeQueue<SelectOperateRPC> requests;
        private EntityArchetype actionArchetype;
        private float2? startPos;
        private float2 currentPos;
        private static int requestId;
        private Entity tileTargetEntity;
        private Entity entityTargetEntity;
        private readonly Dictionary<(ObjectID, int), bool> wallDecorCache = new();

        private struct EntityCaptureFlags
        {
            public bool WallDecor;
            public bool Painted;
            public bool Filtered;
            public bool Crop;
            public bool ContainerItems;
        }

        private readonly List<SelectedEntity> scanEntities = new();
        private readonly List<SelectedTiles> scanTiles = new();
        // click hover 缓存：鼠标格/实体数量和上次一样就直接复用，不再每帧全量扫描
        private readonly List<SelectedEntity> hoverEntities = new();
        private SerializeEntities hoverMerged;
        private int2 hoverCell;
        private int hoverCount = -1;
        private bool hoverSuppressed;
        private bool hoverHit;
        private bool hoverValid;
        private static readonly List<SelectedTiles> emptyTiles = new();
        private static readonly List<SelectedEntity> emptyEntities = new();

        private ComponentLookup<PaintableObjectCD> paintLookup;
        private ComponentLookup<ObjectFilteringCD> filterLookup;
        private ComponentLookup<InventoryAutoTransferEnabledCD> decorLookup;
        private ComponentLookup<GhostInstance> ghostLookup;
        private BufferLookup<ContainedObjectsBuffer> containerLookup;
        private BufferLookup<InventoryBuffer> invLookup;
        private TileAccessor tileAccessor;

        protected override void OnCreate()
        {
            ui = BlueprintUI.Ins;
            optionLookup = SystemAPI.GetComponentLookup<SelectionOptionCD>();
            inputLookup = SystemAPI.GetComponentLookup<ClientInput>();
            stateLookup = SystemAPI.GetBufferLookup<TileTargetStateBuffer>();
            entityStateLookup = SystemAPI.GetBufferLookup<EntityTargetStateBuffer>();
            query = EntityManager.CreateEntityQuery(typeof(PlaceableCD));
            requests = new(Allocator.Persistent);
            actionArchetype = EntityManager.CreateArchetype(typeof(SelectOperateRPC), typeof(SendRpcCommandRequest));
            paintLookup = SystemAPI.GetComponentLookup<PaintableObjectCD>(true);
            filterLookup = SystemAPI.GetComponentLookup<ObjectFilteringCD>(true);
            decorLookup = SystemAPI.GetComponentLookup<InventoryAutoTransferEnabledCD>(true);
            ghostLookup = SystemAPI.GetComponentLookup<GhostInstance>(true);
            containerLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>(true);
            invLookup = SystemAPI.GetBufferLookup<InventoryBuffer>(true);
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
            var entityTarget = EntityManager.CreateSingletonBuffer<EntityTargetBuffer>("EntityTargetBuffer");
            entityTargetEntity = entityTarget;
            var entityTargetBuffer = EntityManager.GetBuffer<EntityTargetBuffer>(entityTarget);
            foreach (EntityTargetType target in System.Enum.GetValues(typeof(EntityTargetType)))
                entityTargetBuffer.Add(new() { Type = target });
            RequireForUpdate<EntityTargetBuffer>();
            NeedDatabase();
            base.OnCreate();
            // OnCreate 全部成功后再发布实例：创建中途抛异常时 state 会被销毁，
            // 但 OnDestroy 不一定会再跑，提前赋值会留下一个 m_StatePtr == null 的僵尸实例。
            Ins = this;
            // 换世界/换角色时客户端 world 会重建，而 UI 是常驻的：通知它清掉旧世界的显示/乐观状态
            BlueprintUI.Ins?.OnClientWorldStarted();
        }

        protected override void OnDestroy()
        {
            if (requests.IsCreated)
                requests.Dispose();
            if (Ins == this)
                Ins = null;
            base.OnDestroy();
        }

        protected override void OnStartRunning()
        {
            tileAccessor = CreateTileAccessor();
            base.OnStartRunning();
        }

        private static int NextRequestId() => ++requestId;

        internal static void RequestDisplaySync() => SendDisplaySync();

        public static int SendCommit(int id, SelectionLayer layer, SelectionOperator op, int2 start, int2 end)
        {
            Enqueue(SelectOperateRPC.Commit(Entity.Null, id, layer, (int)op, start, end));
            return id;
        }

        public static int SendUndo(bool redo)
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.UndoOp(Entity.Null, id, redo));
            return id;
        }

        public static int SendClear(SelectionLayer layer, bool all)
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.ClearOp(Entity.Null, id, layer, all));
            return id;
        }

        public static int SendTile(int2 pos, TileCD tile)
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.TileOp(Entity.Null, id, pos, tile.tileset, (int)tile.tileType));
            return id;
        }

        public static int SendClick(SelectionLayer layer, SelectionOperator op, int2 cell)
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.Click(Entity.Null, id, layer, (int)op, cell));
            return id;
        }

        public static int SendSave()
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.SaveOp(Entity.Null, id));
            return id;
        }

        public static int SendDestroy()
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.DestroyOp(Entity.Null, id));
            return id;
        }

        public static int SendEntityState(SelectedEntity entity, bool include)
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.EntityStateOp(Entity.Null, id, entity.Position, entity.Direction,
                (int)entity.ObjectID, entity.Variation, entity.GhostID, entity.GhostSpawnTick, include));
            return id;
        }

        public static int SendDisplaySync()
        {
            var id = NextRequestId();
            Enqueue(SelectOperateRPC.DisplaySyncOp(Entity.Null, id));
            return id;
        }

        private static void Enqueue(in SelectOperateRPC rpc)
        {
            // world 重建后旧系统实例可能已经被销毁（queue 已释放），别往里面写
            if (Ins != null && Ins.requests.IsCreated)
                Ins.requests.Enqueue(rpc);
        }

        protected override void OnUpdate()
        {
            if (ui == null)
                ui = BlueprintUI.Ins;
            FlushRequests();
            UpdateInput();
            base.OnUpdate();
        }

        private void FlushRequests()
        {
            if (requests.IsEmpty())
                return;
            if (!Manager.main.player)
                return;
            var player = Manager.main.player.entity;
            var ecb = CreateCommandBuffer();
            while (requests.TryDequeue(out var rpc))
            {
                // Player 在入队时还不知道（UI 可能在玩家实体就绪前调用），出队时补上
                rpc.Player = player;
                var e = ecb.CreateEntity(actionArchetype);
                ecb.SetComponent(e, rpc);
            }
        }

        // 取消拖动（关 UI 等）：丢弃预选，恢复快照显示
        public void CancelDrag()
        {
            startPos = null;
            if (ui?.Box != null)
            {
                ui.Box.EndNewPreview();
                ui.Box.FinishDrag();
            }
        }

        private void UpdateInput()
        {
            if (ui == null || !Manager.main.player)
                return;
            var player = Manager.main.player.entity;
            var option = optionLookup[player];
            var tileState = stateLookup[player];
            var entityState = entityStateLookup[player];
            ui.SelectHandler.Option = option;
            ui.SelectHandler.RefreshTileTarget(tileState);
            ui.SelectHandler.RefreshEntityTarget(entityState);
            if (ui.SavePending)
                return;
            if (!option.Open)
                return;
            if (option.Place)
                return;

            // 筛选面板打开时，客户端不处理选择输入，避免点筛选器时同时框选世界
            if (ui.SelectHandler.FilterContainer != null && ui.SelectHandler.FilterContainer.activeSelf)
                return;

            bool entities = option.EntityEnabled;
            bool tiles = option.TileEnabled;
            if (!entities && !tiles)
                return;
            var entityFlags = GetEntityFlags(player);

            var input = inputLookup[player];
            bool click = input.IsButtonStateSet(CommandInputButtonStateNames.Interact_Pressed);
            var layer = option.Layer;
            var tileTarget = EntityManager.GetBuffer<TileTargetBuffer>(tileTargetEntity);
            var selectOp = (SelectionOperator)option.Operator;
            switch (selectOp)
            {
                case SelectionOperator.ClickAdd:
                case SelectionOperator.ClickRemove:
                    {
                        var mouse = input.mouseOrJoystickWorldPoint.RoundToInt2();
                        ClickOperator op = selectOp.ToClick();
                        SelectedTiles tileInfo = default;
                        bool hasTileInfo = false;
                        bool entityHover = false;

                        if (entities)
                            entityHover = RefreshEntityHover(mouse, entityFlags);

                        if (tiles)
                        {
                            tileInfo = new SelectedTiles { Position = mouse, Tiles = new() };
                            using var targets = BuildTargets(tileTarget, tileState);
                            using var queryT = tileAccessor.Get(mouse, Allocator.Temp);
                            foreach (var tile in queryT)
                            {
                                tileInfo.Tiles.Add(tile, targets.Contains((int)tile.tileType));
                                hasTileInfo = true;
                            }
                        }

                        // 先清空 hover，再只显示当前鼠标下的实体/瓦片；
                        // 否则从实体移到瓦片或空地后，旧实体的 hover 会残留到下一次命中。
                        ui.Marks.HideHover();
                        if (entityHover)
                            ui.ClickOperate(true, hoverMerged, op);
                        if (hasTileInfo)
                            ui.ClickOperate(true, tileInfo, false, op);

                        bool hover = entityHover || hasTileInfo;

                        if (click && hover)
                        {
                            var tileList = hasTileInfo ? new List<SelectedTiles> { tileInfo } : emptyTiles;
                            var entityList = entities ? hoverEntities : emptyEntities;
                            ui.Box.ApplyOptimisticClick(entities, tiles, op, mouse, entityList, tileList);
                            SendClick(layer, selectOp, mouse);
                        }
                    }
                    break;
                case SelectionOperator.Check:
                    break;
                default:
                    if (!selectOp.IsBox())
                        break;
                    {
                        BoxOperator op = selectOp.ToBox();
                        var mouse = input.mouseOrJoystickWorldPoint;
                        if (click)
                        {
                            startPos = mouse;
                            currentPos = mouse;
                            ui.StartSelect();
                            if (op == BoxOperator.New)
                                ui.Box.BeginNewPreview(entities, tiles);
                            ShowPreview(entities, tiles, entityFlags, mouse, mouse, op, tileTarget, tileState);
                        }
                        else if (startPos != null &&
                            !Manager.input.singleplayerInputModule.IsButtonCurrentlyDown(PlayerInput.InputType.INTERACT, false))
                        {
                            var start = startPos.Value;
                            startPos = null;
                            currentPos = mouse;
                            int2 startCell = start.RoundToInt2();
                            int2 endCell = mouse.RoundToInt2();
                            int dx = math.abs(endCell.x - startCell.x);
                            int dy = math.abs(endCell.y - startCell.y);
                            ui.Box.EndNewPreview();
                            if (dx <= MaxBoxSide && dy <= MaxBoxSide)
                            {
                                GetVisibleBounds(out var wmin, out var wmax);
                                ScanBox(entities, tiles, entityFlags, startCell, endCell, wmin, wmax, tileTarget, tileState);
                                ui.Box.ApplyOptimisticBox(entities, tiles, op, startCell, endCell, scanEntities, scanTiles);
                                SendCommit(NextRequestId(), layer, selectOp, startCell, endCell);
                            }
                            else
                            {
                                // 超出服务端接受的最大框选范围：别静默丢掉
                                BuildingBlueprint.ShowTip("BuildingBlueprint/SelectionTooLarge");
                            }
                            ui.Box.FinishDrag();
                            return;
                        }
                        if (startPos == null)
                            return;
                        if (!currentPos.Equals(mouse))
                        {
                            currentPos = mouse;
                            ShowPreview(entities, tiles, entityFlags, startPos.Value, mouse, op, tileTarget, tileState);
                        }
                    }
                    break;
            }
        }

        private void ShowPreview(bool entities, bool tiles, in EntityCaptureFlags flags,
            float2 start, float2 mouse, BoxOperator op,
            DynamicBuffer<TileTargetBuffer> tileTarget, DynamicBuffer<TileTargetStateBuffer> tileState)
        {
            GetVisibleBounds(out var wmin, out var wmax);
            ScanBox(entities, tiles, flags, start.RoundToInt2(), mouse.RoundToInt2(), wmin, wmax, tileTarget, tileState);
            float2 min = math.min(start, mouse);
            float2 max = math.max(start, mouse);
            Rect area = new(min.x, min.y, max.x - min.x, max.y - min.y);
            if (entities)
                ui.BoxOperate(area, scanEntities, op);
            if (tiles)
                ui.BoxOperate(area, scanTiles, op);
        }

        private void ScanBox(bool entities, bool tiles, in EntityCaptureFlags flags,
            int2 start, int2 end, int2 wmin, int2 wmax,
            DynamicBuffer<TileTargetBuffer> tileTarget, DynamicBuffer<TileTargetStateBuffer> tileState)
        {
            scanEntities.Clear();
            scanTiles.Clear();
            int2 min = math.min(start, end);
            int2 max = math.max(start, end);
            Rect rect = new(min.x, min.y, max.x - min.x, max.y - min.y);
            Rect win = new(wmin.x, wmin.y, wmax.x - wmin.x, wmax.y - wmin.y);
            if (entities)
                ScanEntities(rect, win, default, false, scanEntities, flags);
            if (!tiles)
                return;

            int2 bmin = math.max(min, wmin);
            int2 bmax = math.min(max, wmax);
            if (bmin.x > bmax.x || bmin.y > bmax.y)
                return;
            using var targets = BuildTargets(tileTarget, tileState);
            for (int x = bmin.x; x <= bmax.x; x++)
            {
                for (int y = bmin.y; y <= bmax.y; y++)
                {
                    var cell = CaptureTileCell(new int2(x, y), targets);
                    if (cell.Tiles.Count > 0)
                        scanTiles.Add(cell);
                }
            }
        }

        // 单格 hover 扫描（缓存）。世界里的实体增删会改 EntityCount，用它当失效条件。
        private bool RefreshEntityHover(int2 mouse, in EntityCaptureFlags flags)
        {
            bool suppressed = Manager.ui.currentSelectedUIElement;
            int count = query.CalculateEntityCount();
            if (hoverValid && hoverCell.Equals(mouse) && hoverCount == count
                && hoverSuppressed == suppressed)
                return hoverHit;

            hoverValid = true;
            hoverCell = mouse;
            hoverCount = count;
            hoverSuppressed = suppressed;
            hoverEntities.Clear();
            ScanEntities(default, default, mouse, true, hoverEntities, flags);
            hoverHit = hoverEntities.Count > 0;
            if (hoverHit)
            {
                hoverMerged = new SerializeEntities
                {
                    Position = hoverEntities[0].Position,
                    Entities = new HashSet<SelectedEntity>(hoverEntities),
                };
            }
            return hoverHit;
        }

        // 按 chunk 直接拿数组：省掉 ToEntityArray 的复制和每实体 3 次 ComponentLookup。
        // contain=true 时只判断点是否落在实体矩形内（单击 hover 用），否则按框 + 可见窗口筛选。
        private void ScanEntities(Rect rect, Rect win, int2 point, bool contain, List<SelectedEntity> output,
            in EntityCaptureFlags flags)
        {
            // 注意：不能用 SystemAPI.Get*(TypeHandle)——mod 程序集里这些是“代码替换”桩，
            // 放在普通 helper 里生成不出替换代码，运行时直接抛 InvalidOperationException。
            // EntityManager 的版本是普通运行时 API，不受代码生成影响。
            var entityHandle = EntityManager.GetEntityTypeHandle();
            var objHandle = EntityManager.GetComponentTypeHandle<ObjectDataCD>(true);
            var transHandle = EntityManager.GetComponentTypeHandle<LocalTransform>(true);
            var dirHandle = EntityManager.GetComponentTypeHandle<DirectionCD>(true);
            // 框选范围按格子：Rect 的 min/max 都是整数格坐标（宽度 = max - min）
            int2 rectMin = new((int)rect.xMin, (int)rect.yMin);
            int2 rectMax = new((int)rect.xMax, (int)rect.yMax);
            using var chunks = query.ToArchetypeChunkArray(Allocator.Temp);
            foreach (var chunk in chunks)
            {
                // 组件按 archetype 整块有；缺基础组件的 chunk 一个也选不中
                if (!chunk.Has(ref objHandle) || !chunk.Has(ref transHandle))
                    continue;
                var objs = chunk.GetNativeArray(ref objHandle);
                var trans = chunk.GetNativeArray(ref transHandle);
                var ents = chunk.GetNativeArray(entityHandle);
                bool hasDir = chunk.Has(ref dirHandle);
                var dirs = hasDir ? chunk.GetNativeArray(ref dirHandle) : default;
                for (int i = 0; i < chunk.Count; i++)
                {
                    if (!flags.Crop && EntityManager.HasComponent<PlantCD>(ents[i]))
                        continue;
                    if (!flags.WallDecor && EntityFilter.IsWallDecor(EntityManager, database, wallDecorCache,
                            objs[i].objectID, objs[i].variation))
                        continue;
                    MakeSelected(ents[i], objs[i], trans[i], hasDir ? dirs[i] : default, flags.Painted,
                        out var cd, out var r);
                    if (contain)
                    {
                        // 点选：鼠标格落在实体占的任意一格上
                        if (!MiscHelper.ContainsCell(cd, point))
                            continue;
                    }
                    else if (!MiscHelper.IntersectsCells(cd, rectMin, rectMax) || !win.Intersects(r))
                    {
                        continue;
                    }
                    output.Add(cd);
                }
            }
        }

        private SelectedTiles CaptureTileCell(int2 pos, NativeHashSet<int> targets)
        {
            var cell = new SelectedTiles { Position = pos, Tiles = new() };
            // Count 不分配 NativeArray；空格直接构造 Get 的默认层（Get 对空格返回的正是 [DefaultTile]）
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

        private void GetVisibleBounds(out int2 wmin, out int2 wmax)
        {
            var cam = Manager.camera.gameCamera;
            var center = Manager.camera.smoothedCameraPosition;
            float halfH = (cam ? cam.orthographicSize : 12f) + 2f;
            float halfW = halfH * (cam ? cam.aspect : 1.8f);
            wmin = new(Mathf.CeilToInt(center.x - halfW), Mathf.CeilToInt(center.z - halfH));
            wmax = new(Mathf.FloorToInt(center.x + halfW), Mathf.FloorToInt(center.z + halfH));
        }

        private static NativeHashSet<int> BuildTargets(DynamicBuffer<TileTargetBuffer> tileTarget,
            DynamicBuffer<TileTargetStateBuffer> tileState)
        {
            NativeHashSet<int> targets = new(16, Allocator.Temp);
            int n = math.min(tileTarget.Length, tileState.Length);
            for (int i = 0; i < n; i++)
            {
                if (tileState[i].State)
                    targets.Add((int)tileTarget[i].TileType);
            }
            return targets;
        }

        private EntityCaptureFlags GetEntityFlags(Entity player)
        {
            var flags = default(EntityCaptureFlags);
            if (!entityStateLookup.TryGetBuffer(player, out var states) || states.Length == 0)
            {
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

        private void MakeSelected(Entity entity, in ObjectDataCD obj, in LocalTransform trans,
            in DirectionCD direction, bool capturePaint, out SelectedEntity cd, out Rect rect)
        {
            ref var info = ref PugDatabase.GetEntityObjectInfo(obj.objectID, database, obj.variation);
            var size = direction.GetPrefabTileSize(info.prefabTileSize);
            cd = new SelectedEntity
            {
                ObjectID = obj.objectID,
                X = size.x,
                Y = size.y,
                Variation = obj.variation,
                Position = trans.Position.RoundToInt2(),
                Direction = direction.direction.RoundToInt2(),
                Include = true,
            };
            if (capturePaint)
            {
                if (paintLookup.TryGetComponent(entity, out var paint))
                    cd.Color = paint.color;
                else if (EntityManager.HasComponent<PaintableObjectCD>(entity))
                    cd.Color = EntityManager.GetComponentData<PaintableObjectCD>(entity).color;
            }
            if (ghostLookup.TryGetComponent(entity, out var ghost) && ghost.spawnTick.IsValid)
            {
                cd.GhostID = ghost.ghostId;
                cd.GhostSpawnTick = ghost.spawnTick.TickIndexForValidTick;
            }
            // 和服务器同一套“庄稼退化成种子”的规则：
            // 否则本地乐观显示/撤销用的 key（苗）和服务器回包（种子）对不上，框选后会残留旧条目。
            if (EntityManager.HasComponent<PlantCD>(entity))
            {
                cd.ObjectID = (ObjectID)((int)obj.objectID - 1);
                cd.Variation = 0;
                cd.X = 1;
                cd.Y = 1;
                cd.Direction = default;
            }
            // 用刚查到的 blob 数据算矩形，不再走 GetEntityOffset 的托管字典查询
            rect = MiscHelper.GetEntityRect(cd, info.prefabCornerOffset);
        }
    }
}
