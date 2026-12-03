using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using System.Collections.Generic;
using Pug.UnityExtensions;
using PugTilemap;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 客户端显示层：可靠快照（服务器同步）+ 乐观快照（本地操作）。
    // 镜头钳制直接裁快照，不再重放 op 列表。
    public class BoxSelector : MonoBehaviour
    {
        public SpriteRenderer SelectBorder;

        [HideInInspector] public MarkRenderer Marks;
        [HideInInspector] public SelectHandler SelectHandler;
        [HideInInspector] public InfoPanelHandler Info;

        // 显示用记录（Marks / 检查面板直接读）
        public Dictionary<int2, SerializeEntities> EntityRecord { get; } = new();
        public Dictionary<int2, SelectedTiles> TileRecord { get; } = new();
        public Dictionary<int2, SerializeEntities> EntityOverlay { get; } = new();
        public Dictionary<int2, SelectedTiles> TileOverlay { get; } = new();
        public Dictionary<int2, MarkColor> OverlayStates { get; } = new();

        // 可靠快照：服务器每次操作的显示增量同步到这里
        private PlayerSelection reliable = new();
        // 乐观快照：本地操作先应用到这里；同步到 0 个在途操作后切回可靠快照
        private PlayerSelection display = new();

        public int ReliableRevision { get; private set; }
        public int OptimisticPending { get; private set; }
        public bool Optimistic => OptimisticPending > 0;
        // 乐观操作发出后超过这个时间还没收到服务端确认，就放弃本地乐观并拉一次权威快照
        private const float OptimisticTimeout = 3f;
        private float optimisticSince;

        // New 拖动形成预选时视觉上隐藏当前层（不写历史）
        public bool SuppressNewLayer { get; private set; }
        public SelectionLayer SuppressLayer { get; private set; }
        private bool SuppressNewEntity;
        private bool SuppressNewTile;

        private readonly Dictionary<int2, SerializeEntities> boxEntities = new();
        private readonly Dictionary<int2, SelectedTiles> boxTiles = new();
        private bool dragActive;

        public bool DragActive => dragActive;

        private const float BorderAlpha = 50f / 255f;
        private static readonly Color BorderBlue = new(0f, 1f, 1f, BorderAlpha);
        private static readonly Color BorderRed = new(1f, 0f, 0f, BorderAlpha);

        public void Init()
        {
            if (Marks)
            {
                Marks.EntityRecord = EntityRecord;
                Marks.TileRecord = TileRecord;
                Marks.EntityOverlay = EntityOverlay;
                Marks.TileOverlay = TileOverlay;
                Marks.OverlayStates = OverlayStates;
                if (SelectBorder)
                    SelectBorder.sortingOrder = Marks.BaseSortingOrder + (int)MarkSortOrder.SelectingTile + 1;
            }
            if (SelectBorder)
                SelectBorder.gameObject.SetActive(false);
        }

        // ---- 快照 -> 显示 ----

        private void Project()
        {
            EntityRecord.Clear();
            TileRecord.Clear();
            bool suppressEntities = SuppressNewEntity || (SuppressNewLayer && SuppressLayer == SelectionLayer.Entity);
            bool suppressTiles = SuppressNewTile || (SuppressNewLayer && SuppressLayer == SelectionLayer.Tile);
            if (!suppressEntities)
            {
                foreach (var group in display.Entities.Values)
                {
                    var e = group.Entity;
                    if (!EntityRecord.TryGetValue(e.Position, out var info))
                        info = EntityRecord[e.Position] = new() { Position = e.Position, Entities = new() };
                    info.Entities.Add(e);
                }
            }
            if (!suppressTiles)
            {
                foreach (var (pos, cell) in display.Tiles)
                    TileRecord[pos] = cell.Copy();
            }
            if (Info)
                Info.RefreshTileState();
            Marks.MarkBaseDirty();
            Marks.RebuildNow();
        }

        // ---- 服务端显示增量 ----

        public bool ApplyDisplayDelta(SelectionDisplayDelta data, int revision)
        {
            if (data.ResetAll)
            {
                reliable = new PlayerSelection();
                SelectionOps.ApplyDisplay(reliable, data);
                ReliableRevision = revision;
                OptimisticPending = 0;
                optimisticSince = 0f;
                display = SelectionOps.CloneDisplay(reliable);
                Project();
                return true;
            }
            if (revision != ReliableRevision + 1)
            {
                BuildingSelectClient.RequestDisplaySync();
                return false;
            }
            SelectionOps.ApplyDisplay(reliable, data);
            ReliableRevision = revision;
            if (OptimisticPending > 0)
                OptimisticPending--;
            if (OptimisticPending == 0)
            {
                optimisticSince = 0f;
                display = SelectionOps.CloneDisplay(reliable);
            }
            Project();
            return true;
        }

        // 客户端 world 重建（换世界/换角色）时，UI 是常驻的：清掉旧世界的显示和乐观状态。
        // 之后 ShowUI / OnClientWorldStarted 会再拉一次服务端快照。
        public void ResetClientState() => ClearAll();

        // 乐观操作长时间没回包（丢包/跨世界残留）时自救：放弃本地乐观 + 请求全量快照
        public void TickWatchdog(float now)
        {
            if (OptimisticPending <= 0)
            {
                optimisticSince = 0f;
                return;
            }
            if (optimisticSince <= 0f)
            {
                optimisticSince = now;
                return;
            }
            if (now - optimisticSince <= OptimisticTimeout)
                return;
            optimisticSince = 0f;
            OptimisticPending = 0;
            display = SelectionOps.CloneDisplay(reliable);
            Project();
            BuildingSelectClient.RequestDisplaySync();
        }

        public void RequestDisplaySync()
        {
            BuildingSelectClient.SendDisplaySync();
        }

        // ---- 本地乐观应用 ----

        public void ApplyOptimisticBox(bool entities, bool tiles, BoxOperator op, int2 start, int2 end,
            List<SelectedEntity> nearEntities, List<SelectedTiles> nearTiles)
        {
            SyncLayer();
            int2 min = math.min(start, end);
            int2 max = math.max(start, end);
            Rect rect = new(min.x, min.y, max.x - min.x, max.y - min.y);
            if (entities)
            {
                if (op == BoxOperator.New)
                {
                    display.Entities.Clear();
                }
                else if (op == BoxOperator.Exclude)
                {
                    // XOR：框内已选中的取消，框内其它实体新增
                    var hit = new HashSet<SelectedEntity>();
                    foreach (var key in display.Entities.Keys)
                    {
                        if (MiscHelper.IntersectsCells(key, min, max))
                            hit.Add(key);
                    }
                    foreach (var key in hit)
                        display.Entities.Remove(key);
                    foreach (var e in nearEntities)
                    {
                        if (hit.Contains(e) || display.Entities.ContainsKey(e))
                            continue;
                        display.Entities[e] = new EntityGroup { Entity = e };
                    }
                }
                else if (op == BoxOperator.Subtract || op == BoxOperator.Intersect)
                {
                    var drop = new List<SelectedEntity>();
                    foreach (var key in display.Entities.Keys)
                    {
                        bool hit = MiscHelper.IntersectsCells(key, min, max);
                        if (op == BoxOperator.Subtract ? hit : !hit)
                            drop.Add(key);
                    }
                    foreach (var key in drop)
                        display.Entities.Remove(key);
                }
                if (op == BoxOperator.New || op == BoxOperator.Add)
                {
                    foreach (var e in nearEntities)
                    {
                        if (display.Entities.ContainsKey(e))
                            continue;
                        display.Entities[e] = new EntityGroup { Entity = e };
                    }
                }
            }
            if (tiles)
            {
                if (op == BoxOperator.New)
                {
                    display.Tiles.Clear();
                }
                else if (op == BoxOperator.Exclude)
                {
                    var hitPos = new HashSet<int2>();
                    foreach (var pos in display.Tiles.Keys)
                    {
                        if (pos.x >= min.x && pos.x <= max.x && pos.y >= min.y && pos.y <= max.y)
                            hitPos.Add(pos);
                    }
                    foreach (var pos in hitPos)
                        display.Tiles.Remove(pos);
                    foreach (var cell in nearTiles)
                    {
                        if (hitPos.Contains(cell.Position) || display.Tiles.ContainsKey(cell.Position))
                            continue;
                        display.Tiles[cell.Position] = cell.Copy();
                    }
                }
                else if (op == BoxOperator.Subtract || op == BoxOperator.Intersect)
                {
                    var drop = new List<int2>();
                    foreach (var pos in display.Tiles.Keys)
                    {
                        bool hit = pos.x >= min.x && pos.x <= max.x && pos.y >= min.y && pos.y <= max.y;
                        if (op == BoxOperator.Subtract ? hit : !hit)
                            drop.Add(pos);
                    }
                    foreach (var pos in drop)
                        display.Tiles.Remove(pos);
                }
                if (op == BoxOperator.New || op == BoxOperator.Add)
                {
                    foreach (var cell in nearTiles)
                    {
                        if (display.Tiles.TryGetValue(cell.Position, out var existing))
                        {
                            existing.MergeFrom(cell);
                            display.Tiles[cell.Position] = existing;
                        }
                        else
                        {
                            display.Tiles[cell.Position] = cell.Copy();
                        }
                    }
                }
            }
            OptimisticPending++;
            Project();
        }

        public void ApplyOptimisticClick(bool entities, bool tiles, ClickOperator op, int2 cell,
            List<SelectedEntity> nearEntities, List<SelectedTiles> nearTiles)
        {
            SyncLayer();
            bool add = op == ClickOperator.Add;
            if (entities)
            {
                if (add)
                {
                    foreach (var e in nearEntities)
                    {
                        if (display.Entities.ContainsKey(e))
                            continue;
                        display.Entities[e] = new EntityGroup { Entity = e };
                    }
                }
                else
                {
                    var drop = new List<SelectedEntity>();
                    foreach (var key in display.Entities.Keys)
                    {
                        if (MiscHelper.ContainsCell(key, cell))
                            drop.Add(key);
                    }
                    foreach (var key in drop)
                        display.Entities.Remove(key);
                }
            }
            if (tiles)
            {
                if (add)
                {
                    foreach (var c in nearTiles)
                    {
                        if (display.Tiles.TryGetValue(c.Position, out var existing))
                        {
                            existing.MergeFrom(c);
                            display.Tiles[c.Position] = existing;
                        }
                        else
                        {
                            display.Tiles[c.Position] = c.Copy();
                        }
                    }
                }
                else
                {
                    display.Tiles.Remove(cell);
                }
            }
            OptimisticPending++;
            Project();
        }

        // ---- 框选预览 ----

        public void Begin()
        {
            SyncLayer();
            SuppressNewLayer = false;
            SuppressNewEntity = false;
            SuppressNewTile = false;
            Marks.OverlayActive = false;
            dragActive = false;
            Marks.OverlayReplace = false;
            Marks.OverlayBaseColor = MarkColor.Green;
            Marks.MarkOverlayDirty();
            Marks.MarkBaseDirty();
            if (SelectBorder)
            {
                SelectBorder.gameObject.SetActive(true);
                SelectBorder.transform.localPosition = Vector3.zero;
                SelectBorder.size = Vector2.zero;
                SelectBorder.color = BorderBlue;
            }
        }

        public void BeginNewPreview(bool entities, bool tiles)
        {
            SuppressNewEntity = entities;
            SuppressNewTile = tiles;
            SuppressNewLayer = entities ^ tiles;
            SuppressLayer = entities ? SelectionLayer.Entity : SelectionLayer.Tile;
            Project();
        }

        public void EndNewPreview()
        {
            if (!SuppressNewLayer && !SuppressNewEntity && !SuppressNewTile)
                return;
            SuppressNewLayer = false;
            SuppressNewEntity = false;
            SuppressNewTile = false;
            Project();
        }

        public void FinishDrag()
        {
            dragActive = false;
            ClearOverlay();
            Marks.RebuildNow();
        }

        public void End()
        {
            if (SelectBorder)
                SelectBorder.gameObject.SetActive(false);
            if (!dragActive)
                return;
            dragActive = false;
            ClearOverlay();
            Marks.RebuildNow();
        }

        public void Box(Rect rect, List<SelectedEntity> selected, BoxOperator op)
        {
            boxEntities.Clear();
            var visible = GetVisibleRect();
            foreach (var select in selected)
            {
                if (!visible.Intersects(MiscHelper.GetEntityRect(select)))
                    continue;
                if (!boxEntities.TryGetValue(select.Position, out var info))
                    info = boxEntities[select.Position] = new() { Position = select.Position, Entities = new() };
                info.Entities.Add(select);
            }
            Box(rect, op, boxEntities, EntityRecord, EntityOverlay, false);
        }

        public void Box(Rect rect, List<SelectedTiles> selected, BoxOperator op)
        {
            boxTiles.Clear();
            var visible = GetVisibleRect();
            int left = Mathf.FloorToInt(visible.xMin);
            int right = Mathf.CeilToInt(visible.xMax);
            int bottom = Mathf.FloorToInt(visible.yMin);
            int top = Mathf.CeilToInt(visible.yMax);
            foreach (var tile in selected)
            {
                var pos = tile.Position;
                if (pos.x < left || pos.x > right || pos.y < bottom || pos.y > top)
                    continue;
                boxTiles[pos] = tile;
            }
            Box(rect, op, boxTiles, TileRecord, TileOverlay, true);
        }

        private static Rect GetVisibleRect()
        {
            var cam = Manager.camera.gameCamera;
            if (cam == null)
                return new Rect(-1e6f, -1e6f, 2e6f, 2e6f);
            float halfH = cam.orthographicSize + 2f;
            float halfW = halfH * cam.aspect;
            var center = Manager.camera.smoothedCameraPosition;
            return new Rect(center.x - halfW, center.z - halfH, halfW * 2f, halfH * 2f);
        }

        private void Box<T>(Rect rect, BoxOperator op,
            Dictionary<int2, T> box, Dictionary<int2, T> record, Dictionary<int2, T> overlay, bool tile)
            where T : struct, ISelectionEntry<T>
        {
            SyncLayer();
            dragActive = true;
            Marks.OverlayActive = true;
            overlay.Clear();
            OverlayStates.Clear();

            bool replace = op == BoxOperator.New;
            var baseColor = op == BoxOperator.Intersect ? MarkColor.Red : MarkColor.Green;
            if (replace != Marks.OverlayReplace || baseColor != Marks.OverlayBaseColor)
                Marks.MarkBaseDirty();
            Marks.OverlayReplace = replace;
            Marks.OverlayBaseColor = baseColor;

            switch (op)
            {
                case BoxOperator.New:
                    foreach (var (key, value) in box)
                    {
                        overlay[key] = value;
                        OverlayStates[key] = MarkColor.Blue;
                    }
                    break;
                case BoxOperator.Add:
                    foreach (var (key, value) in box)
                    {
                        T merged;
                        if (record.TryGetValue(key, out var old))
                        {
                            merged = old.Copy();
                            merged.MergeFrom(value);
                        }
                        else
                        {
                            merged = value;
                        }
                        overlay[key] = merged;
                        OverlayStates[key] = MarkColor.Blue;
                    }
                    break;
                case BoxOperator.Subtract:
                    foreach (var (key, value) in box)
                    {
                        if (record.TryGetValue(key, out var old))
                            overlay[key] = old;
                        OverlayStates[key] = MarkColor.Red;
                    }
                    break;
                case BoxOperator.Exclude:
                    // 重叠的显示为红（将被取消），框内其它显示为蓝（将被新增）
                    foreach (var (key, value) in box)
                    {
                        if (record.TryGetValue(key, out var old))
                        {
                            overlay[key] = old;
                            OverlayStates[key] = MarkColor.Red;
                        }
                        else
                        {
                            overlay[key] = value;
                            OverlayStates[key] = MarkColor.Blue;
                        }
                    }
                    break;
                default:
                    foreach (var (key, value) in box)
                    {
                        if (record.TryGetValue(key, out var old))
                        {
                            overlay[key] = old;
                            OverlayStates[key] = MarkColor.Blue;
                        }
                    }
                    break;
            }
            Marks.MarkOverlayDirty();
            if (SelectBorder)
            {
                SelectBorder.color = op == BoxOperator.Subtract ? BorderRed : BorderBlue;
                SelectBorder.transform.localPosition = new(rect.x, rect.y, 0);
                SelectBorder.size = rect.size;
            }
        }

        // ---- 单选 hover ----

        private static MarkColor HoverColor(ClickOperator op) =>
            op == ClickOperator.Remove ? MarkColor.Red : MarkColor.Blue;

        public void Click(bool hover, List<SerializeEntities> infos, bool click, ClickOperator op)
        {
            if (Manager.ui.currentSelectedUIElement || !hover || infos == null || infos.Count == 0)
            {
                Marks.HideHover();
                return;
            }
            var merged = new SerializeEntities { Position = infos[0].Position, Entities = new() };
            foreach (var info in infos)
                merged.Entities.UnionWith(info.Entities);
            Marks.ShowHover(merged, HoverColor(op));
        }

        // 调用方已经合并好（hover 结果缓存复用），直接显示；避免每帧重新合并分配
        public void Click(bool hover, in SerializeEntities info, ClickOperator op)
        {
            if (Manager.ui.currentSelectedUIElement || !hover || info.IsEmpty)
            {
                Marks.HideHover();
                return;
            }
            Marks.ShowHover(info, HoverColor(op));
        }

        public void Click(bool hover, SelectedTiles info, bool click, ClickOperator op)
        {
            if (Manager.ui.currentSelectedUIElement || !hover)
            {
                Marks.HideHover();
                return;
            }
            Marks.ShowHover(info, HoverColor(op));
        }

        // ---- 撤销 / 重做 / 清空 / 物块开关 / 实体开关 ----

        public void Undo()
        {
            if (OptimisticPending > 0)
                return;
            BuildingSelectClient.SendUndo(false);
        }

        public void Redo()
        {
            if (OptimisticPending > 0)
                return;
            BuildingSelectClient.SendUndo(true);
        }

        public void ClearSelection(bool single)
        {
            if (OptimisticPending > 0)
                return;
            bool all = !single;
            var option = SelectHandler.Option;
            ApplyOptimisticClear(option.EntityEnabled, option.TileEnabled, all);
            BuildingSelectClient.SendClear(SelectionLayer.Tile, all);
        }

        private void ApplyOptimisticClear(bool entities, bool tiles, bool all)
        {
            if (all || entities)
                display.Entities.Clear();
            if (all || tiles)
                display.Tiles.Clear();
            OptimisticPending++;
            Project();
        }

        public void ChangeTileState(int2 key, Dictionary<TileCD, bool> tiles, UISelectedChecker selector)
        {
            if (tiles == null || !tiles.TryGetValue(selector.TileCD, out var state))
                return;
            if (OptimisticPending > 0)
                return;
            bool target = !state;
            if (display.Tiles.TryGetValue(key, out var cell) && cell.Tiles != null)
            {
                cell.Tiles[selector.TileCD] = target;
                display.Tiles[key] = cell;
            }
            OptimisticPending++;
            Project();
            BuildingSelectClient.SendTile(key, selector.TileCD);
        }

        public void ChangeEntityState(SelectedEntity entity)
        {
            if (OptimisticPending > 0)
                return;
            if (!display.Entities.TryGetValue(entity, out var group))
                return;
            bool target = !group.Entity.Include;
            var copy = new EntityGroup { Entity = group.Entity };
            copy.Entity.Include = target;
            display.Entities[entity] = copy;
            OptimisticPending++;
            Project();
            BuildingSelectClient.SendEntityState(entity, target);
        }

        public List<SelectedEntity> GetEntitiesAt(int2 cell)
        {
            var result = new List<SelectedEntity>();
            var seen = new HashSet<SelectedEntity>();
            foreach (var group in EntityRecord.Values)
            {
                foreach (var entity in group.Entities)
                {
                    if (!MiscHelper.ContainsCell(entity, cell))
                        continue;
                    if (seen.Add(entity))
                        result.Add(entity);
                }
            }
            return result;
        }

        // 保存/销毁后清本地快照（服务器那边也会清并发 Reset）
        public void ClearAll()
        {
            reliable = new PlayerSelection();
            display = new PlayerSelection();
            ReliableRevision = 0;
            OptimisticPending = 0;
            optimisticSince = 0f;
            SuppressNewLayer = false;
            ClearOverlay();
            EntityRecord.Clear();
            TileRecord.Clear();
            if (Info)
                Info.Hide();
            Marks.ClearAll();
        }

        // 保存后清显示（保留修订号，服务端 ResetAll 会把它对齐；不清修订号可避免下一次操作多一次全量同步）
        public void ClearProjection()
        {
            reliable = new PlayerSelection();
            display = new PlayerSelection();
            OptimisticPending = 0;
            SuppressNewLayer = false;
            ClearOverlay();
            EntityRecord.Clear();
            TileRecord.Clear();
            if (Info)
                Info.Hide();
            Marks.ClearAll();
        }

        // 面板刷新用：按身份从当前显示快照里取最新实体（含 Include），不用扫整个选区
        public bool TryGetEntity(SelectedEntity key, out SelectedEntity entity)
        {
            if (display.Entities.TryGetValue(key, out var group))
            {
                entity = group.Entity;
                return true;
            }
            entity = default;
            return false;
        }

        private void ClearOverlay()
        {
            Marks.OverlayActive = false;
            Marks.OverlayReplace = false;
            Marks.OverlayBaseColor = MarkColor.Green;
            EntityOverlay.Clear();
            TileOverlay.Clear();
            OverlayStates.Clear();
            if (SelectBorder)
                SelectBorder.gameObject.SetActive(false);
            Marks.MarkOverlayDirty();
            Marks.MarkBaseDirty();
        }

        private void SyncLayer()
        {
            if (Marks && SelectHandler)
                Marks.SetDisplay(SelectHandler.Option.EntityEnabled, SelectHandler.Option.TileEnabled);
        }
    }
}
