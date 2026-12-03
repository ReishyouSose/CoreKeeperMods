using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 选区 mark 的渲染层：池化、分层（GhostHide / Selected / Checking / Selecting）。
    // 只负责"把字典里的格子画出来"，不决定选什么；数据源都是外部字典的引用（不拷贝）。
    public class MarkRenderer : MonoBehaviour
    {
        // 一次命中查询的结果：哪个 mark、属于哪一层、对应 record 的 key（多格实体是实体自身坐标）
        public struct MarkHit
        {
            public SpriteRenderer Mark;
            public bool Tile;
            public int2 RecordPos;
        }

        // 一组检查 / hover 标记。实体和物块各一组，可以同时显示。
        private sealed class MarkGroup
        {
            public bool Visible;
            public int2 Pos;
            public MarkColor Color = MarkColor.Blue;
            public readonly List<float2> Offsets = new();
            public readonly List<int2> Sizes = new();

            public void Show<T>(in T info, MarkColor color = MarkColor.Blue) where T : struct, ISelectionEntry<T>
            {
                Visible = true;
                Pos = info.Position;
                Color = color;
                FillCells(info, Offsets, Sizes);
            }

            public void Hide() => Visible = false;
        }

        // ---- Inspector 引用 ----
        // 池的模板（GhostHide / Selected / Checking / Selecting 都用它）
        public SpriteRenderer MarkTemplate;
        // 所有 mark 的父节点
        public Transform MarkContainer;
        // 绿 / 蓝 / 红 三套 tile / entity sprite
        public Sprite EntityRed;
        public Sprite EntityGreen;
        public Sprite EntityBlue;
        public Sprite TileRed;
        public Sprite TileGreen;
        public Sprite TileBlue;

        // ---- 由 BlueprintUI 在 Awake 里注入 ----
        [HideInInspector] public Transform CameraRoot;
        // hover 的模板（单独一个，sortingOrder = MarkTemplate + 3），同样是注入
        [HideInInspector] public SpriteRenderer HoverMark;

        // ---- 数据源（由 BoxSelector / BlueprintUI 设置，都是引用） ----
        public Dictionary<int2, SerializeEntities> EntityRecord { get; set; }
        public Dictionary<int2, SelectedTiles> TileRecord { get; set; }
        public Dictionary<int2, SerializeEntities> EntityOverlay { get; set; }
        public Dictionary<int2, SelectedTiles> TileOverlay { get; set; }
        public Dictionary<int2, MarkColor> OverlayStates { get; set; }

        // ---- 渲染状态 ----
        public bool OverlayActive { get; set; }
        public bool OverlayReplace { get; set; }
        public MarkColor OverlayBaseColor { get; set; } = MarkColor.Green;
        // 总开关：实体 / 物块可以同时显示
        public bool DisplayEntity { get; private set; } = true;
        public bool DisplayTile { get; private set; } = true;
        // 当前预览目标层（只决定 hover/查表的优先级，不隐藏另一层）
        public bool PrimaryTile { get; private set; }

        public int BaseSortingOrder => MarkTemplate ? MarkTemplate.sortingOrder : 0;

        // ---- 渲染池 ----
        private const int BaseLayer = 0;
        // 框选预览、点选 hover、检查 hover 共用一个层
        private const int SelectingLayer = 1;
        private const int GhostLayer = 2;
        private const int CheckLayer = 3;
        public MarkPool Pool;
        private MarkPoolLease lease;

        // 格子 → mark，只登记"当前目标层"（base + overlay）
        private readonly Dictionary<int2, MarkHit> markAtMain = new();
        private readonly Dictionary<int2, MarkHit> baseMarkAt = new();
        private readonly Dictionary<int2, MarkHit> overlayMarkAt = new();
        // 同格实体 / 物块分开登记：两个总开关都开时，check 和 hover 能同时拿到两份
        private readonly Dictionary<int2, MarkHit> baseEntityMarkAt = new();
        private readonly Dictionary<int2, MarkHit> baseTileMarkAt = new();
        private readonly Dictionary<int2, MarkHit> overlayEntityMarkAt = new();
        private readonly Dictionary<int2, MarkHit> overlayTileMarkAt = new();
        // 同格去重表（格 + 图），每趟 Layout 清一次
        private readonly HashSet<(int2, int)> emitted = new();

        private bool baseDirty = true;
        private bool overlayDirty;
        // 视窗裁剪以玩家为中心：只记录玩家所在 int2 格，格变才重新评估启用/禁用
        private int2 lastPlayerCell = new(int.MinValue, int.MinValue);
        private float ghostAlpha = -1f;

        // ---- 检查层 ----
        private readonly MarkGroup checkTile = new();
        private readonly MarkGroup checkEntity = new();

        // ---- 选择中（点选 / 检查 hover） ----
        private readonly MarkGroup hoverTile = new();
        private readonly MarkGroup hoverEntity = new();

        // BlueprintUI.Awake 调用：设好层级、藏掉模板
        public void Init()
        {
            Pool ??= new MarkPool(MarkTemplate, MarkContainer);
            lease = Pool.Rent();
            if (MarkTemplate)
                MarkTemplate.gameObject.SetActive(false);
            if (HoverMark)
            {
                HoverMark.sortingOrder = BaseSortingOrder + 3;
                HoverMark.gameObject.SetActive(false);
            }
        }

        // 切换当前预览目标：只改 hover/查表优先级，不隐藏另一层
        public void SwitchPreview(SelectionLayer layer)
        {
            bool tile = layer == SelectionLayer.Tile;
            if (PrimaryTile == tile)
                return;
            PrimaryTile = tile;
            baseDirty = true;
            HideHover();
        }

        public void SetDisplay(bool entity, bool tile)
        {
            if (DisplayEntity == entity && DisplayTile == tile)
                return;
            DisplayEntity = entity;
            DisplayTile = tile;
            baseDirty = true;
            // 关掉的层不能再留旧的检查 / hover 标记；换层后 hover 下一帧按新层重算
            if (!entity)
                checkEntity.Hide();
            if (!tile)
                checkTile.Hide();
            LayoutCheck();
            HideHover();
        }

        public void SetDisplayTile(bool tile) => SetDisplay(DisplayEntity, tile);

        // 立即重排（框选松手后调用：保证刚写进 record 的格子当场就能被查表命中）
        public void RebuildNow()
        {
            LayoutBase();
            LayoutOverlay();
        }

        public void MarkBaseDirty() => baseDirty = true;
        public void MarkOverlayDirty() => overlayDirty = true;

        // 每帧调用：镜头跟随 + 脏标记重排
        public void Refresh()
        {
            if (!isActiveAndEnabled)
                return;
            if (CameraRoot)
            {
                var cam = -Manager.camera.smoothedCameraPosition;
                CameraRoot.localPosition = new(cam.x, cam.z, 0);
            }

            var alpha = BuildingBlueprint.GhostOpacity?.Value ?? 0.5f;
            if (alpha != ghostAlpha)
            {
                ghostAlpha = alpha;
                baseDirty = true;
            }

            // 只看玩家格：镜头单独移动（比如自由镜头/瞬移）不触发重排，
            // 激活范围始终是“玩家周围”，而不是“镜头看到的所有地方”。
            // 拖动中由 overlay 的鼠标/buffer 刷新驱动，这里跳过，避免同一帧算两遍。
            bool playerCellChanged = false;
            var player = Manager.main.player;
            if (player)
            {
                var playerPos = player.GetEntityPosition();
                int2 playerCell = new(Mathf.RoundToInt(playerPos.x), Mathf.RoundToInt(playerPos.z));
                if (!playerCell.Equals(lastPlayerCell))
                {
                    lastPlayerCell = playerCell;
                    playerCellChanged = true;
                }
            }

            if (baseDirty || playerCellChanged)
                LayoutBase();
            if (overlayDirty || playerCellChanged)
                LayoutOverlay();
        }

        // 清空所有池与查表（清空选择 / 切换存档时）
        public void ClearAll()
        {
            baseMarkAt.Clear();
            overlayMarkAt.Clear();
            markAtMain.Clear();
            baseEntityMarkAt.Clear();
            baseTileMarkAt.Clear();
            overlayEntityMarkAt.Clear();
            overlayTileMarkAt.Clear();
            lease?.HideAll();
            checkTile.Hide();
            checkEntity.Hide();
            hoverTile.Hide();
            hoverEntity.Hide();
            overlayWasActive = false;
            baseDirty = true;
            overlayDirty = true;
        }

        // 查表：overlay 优先；同层里实体优先于物块
        public bool TryGetMark(int2 cell, out MarkHit hit)
        {
            if (overlayEntityMarkAt.TryGetValue(cell, out hit))
                return true;
            if (overlayTileMarkAt.TryGetValue(cell, out hit))
                return true;
            if (baseEntityMarkAt.TryGetValue(cell, out hit))
                return true;
            if (baseTileMarkAt.TryGetValue(cell, out hit))
                return true;
            return markAtMain.TryGetValue(cell, out hit);
        }

        // 实体 / 物块分别查表：两个总开关都开时，check 和 hover 要同时拿到两份
        public bool TryGetEntityMark(int2 cell, out MarkHit hit)
        {
            if (overlayEntityMarkAt.TryGetValue(cell, out hit))
                return true;
            return baseEntityMarkAt.TryGetValue(cell, out hit);
        }

        public bool TryGetTileMark(int2 cell, out MarkHit hit)
        {
            if (overlayTileMarkAt.TryGetValue(cell, out hit))
                return true;
            return baseTileMarkAt.TryGetValue(cell, out hit);
        }

        // ---- 检查层 ----

        public void ShowCheck<T>(in T info) where T : struct, ISelectionEntry<T>
        {
            if (info.IsTile)
                checkTile.Show(info);
            else
                checkEntity.Show(info);
            LayoutCheck();
        }

        // 同一格实体 + 物块一起锁定
        public void ShowCheck<TEntity, TTile>(in TEntity entity, in TTile tile)
            where TEntity : struct, ISelectionEntry<TEntity>
            where TTile : struct, ISelectionEntry<TTile>
        {
            checkEntity.Show(entity);
            checkTile.Show(tile);
            LayoutCheck();
        }

        // 只收起其中一层；另一层可能还在显示
        public void HideCheck(bool tile)
        {
            if (tile)
                checkTile.Hide();
            else
                checkEntity.Hide();
            LayoutCheck();
        }

        public void HideCheck()
        {
            checkTile.Hide();
            checkEntity.Hide();
            LayoutCheck();
        }

        private void LayoutCheck()
        {
            int used = 0;
            // 先画实体框，再把 tile 框压在上面
            used = LayoutCheckGroup(checkEntity, false, MarkSortOrder.CheckingEntity, used);
            used = LayoutCheckGroup(checkTile, true, MarkSortOrder.CheckingTile, used);
            Deactivate(CheckLayer, used);
        }

        private int LayoutCheckGroup(MarkGroup group, bool tile, MarkSortOrder order, int used)
        {
            if (!group.Visible)
                return used;
            for (int i = 0; i < group.Offsets.Count; i++)
            {
                var mark = GetSlot(CheckLayer, used++, (int)order);
                if (mark == null)
                    continue;
                SetPosition(mark, group.Pos, group.Offsets[i], group.Sizes[i]);
                mark.sprite = GetSprite(tile, MarkColor.Blue);
                mark.color = Color.white;
            }
            return used;
        }

        // ---- 选择中（点选 / 检查 hover） ----

        public void ShowHover<T>(in T info, MarkColor color = MarkColor.Blue) where T : struct, ISelectionEntry<T>
        {
            if (OverlayActive)
                return;
            if (info.IsTile)
                hoverTile.Show(info, color);
            else
                hoverEntity.Show(info, color);
            LayoutHover();
        }

        // 同一格实体 + 物块一起 hover
        public void ShowHover<TEntity, TTile>(in TEntity entity, in TTile tile, MarkColor color = MarkColor.Blue)
            where TEntity : struct, ISelectionEntry<TEntity>
            where TTile : struct, ISelectionEntry<TTile>
        {
            if (OverlayActive)
                return;
            hoverEntity.Show(entity, color);
            hoverTile.Show(tile, color);
            LayoutHover();
        }

        public void HideHover()
        {
            hoverTile.Hide();
            hoverEntity.Hide();
            if (!OverlayActive)
                LayoutHover();
        }

        private void LayoutHover()
        {
            if (OverlayActive)
                return;
            int used = 0;
            // 和 check 一样：tile 框压在实体框上面
            used = LayoutHoverGroup(hoverEntity, false, MarkSortOrder.SelectingEntity, used);
            used = LayoutHoverGroup(hoverTile, true, MarkSortOrder.SelectingTile, used);
            Deactivate(SelectingLayer, used);
        }

        private int LayoutHoverGroup(MarkGroup group, bool tile, MarkSortOrder order, int used)
        {
            if (!group.Visible)
                return used;
            for (int i = 0; i < group.Offsets.Count; i++)
            {
                var mark = GetSlot(SelectingLayer, used++, (int)order);
                if (mark == null)
                    continue;
                SetPosition(mark, group.Pos, group.Offsets[i], group.Sizes[i]);
                mark.sprite = GetSprite(tile, group.Color);
                mark.color = Color.white;
            }
            return used;
        }

        // ---- 布局 ----

        // record 层：record 变化 / 切层 / op 改基色 / 镜头跨 1 格时重排
        private void LayoutBase()
        {
            baseDirty = false;
            markAtMain.Clear();
            baseMarkAt.Clear();
            baseEntityMarkAt.Clear();
            baseTileMarkAt.Clear();
            int used = 0;
            if (!OverlayReplace)
            {
                if (DisplayEntity && DisplayTile)
                {
                    // 两层同时开：先画非主层，再画主层，让主层在查表里优先
                    if (PrimaryTile)
                    {
                        Layout(BaseLayer, baseMarkAt, markAtMain, EntityRecord,
                            MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
                        Layout(BaseLayer, baseMarkAt, markAtMain, TileRecord,
                            MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
                    }
                    else
                    {
                        Layout(BaseLayer, baseMarkAt, markAtMain, TileRecord,
                            MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
                        Layout(BaseLayer, baseMarkAt, markAtMain, EntityRecord,
                            MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
                    }
                }
                else if (DisplayTile)
                    Layout(BaseLayer, baseMarkAt, markAtMain, TileRecord,
                        MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
                else if (DisplayEntity)
                    Layout(BaseLayer, baseMarkAt, markAtMain, EntityRecord,
                        MarkSortOrder.SelectedEntity, MarkSortOrder.SelectedTile, OverlayBaseColor, ref used);
            }
            Deactivate(BaseLayer, used);

            // 只有单独显示一层时，才把另一层画成半透明残留
            int ghostUsed = 0;
            if (ghostAlpha > 0f && DisplayEntity != DisplayTile)
            {
                if (DisplayTile)
                    LayoutGhost(EntityRecord, ref ghostUsed);
                else
                    LayoutGhost(TileRecord, ref ghostUsed);
            }
            Deactivate(GhostLayer, ghostUsed);

            // overlay 在上层，同格覆盖
            foreach (var (key, hit) in overlayMarkAt)
                markAtMain[key] = hit;
        }

        // 框选预览：和点选 / 检查 hover 共用 Selecting 层
        private bool overlayWasActive;

        private void LayoutOverlay()
        {
            overlayDirty = false;
            foreach (var key in overlayMarkAt.Keys)
                markAtMain.Remove(key);
            overlayMarkAt.Clear();
            overlayEntityMarkAt.Clear();
            overlayTileMarkAt.Clear();
            if (!OverlayActive)
            {
                if (!overlayWasActive)
                    return;
                overlayWasActive = false;
                // 框选结束：清掉 SelectingLayer 上的框选预览，hover 如果在用就重画 hover
                if (hoverTile.Visible || hoverEntity.Visible)
                    LayoutHover();
                else
                    Deactivate(SelectingLayer, 0);
                return;
            }

            overlayWasActive = true;
            // 框选和 hover 共用一个层，进入框选时先收掉 hover 状态
            hoverTile.Hide();
            hoverEntity.Hide();
            int used = 0;
            if (DisplayEntity && DisplayTile)
            {
                if (PrimaryTile)
                {
                    Layout(SelectingLayer, overlayMarkAt, markAtMain, EntityOverlay,
                        MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
                    Layout(SelectingLayer, overlayMarkAt, markAtMain, TileOverlay,
                        MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
                }
                else
                {
                    Layout(SelectingLayer, overlayMarkAt, markAtMain, TileOverlay,
                        MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
                    Layout(SelectingLayer, overlayMarkAt, markAtMain, EntityOverlay,
                        MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
                }
            }
            else if (DisplayTile)
                Layout(SelectingLayer, overlayMarkAt, markAtMain, TileOverlay,
                    MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
            else if (DisplayEntity)
                Layout(SelectingLayer, overlayMarkAt, markAtMain, EntityOverlay,
                    MarkSortOrder.SelectingEntity, MarkSortOrder.SelectingTile, MarkColor.Blue, ref used);
            Deactivate(SelectingLayer, used);
        }

        // 激活范围以“玩家”为中心（x/z 平面），不是镜头；没有玩家时退回镜头
        private static Vector3 ActivationCenter()
        {
            var player = Manager.main.player;
            return player ? player.GetEntityPosition() : Manager.camera.smoothedCameraPosition;
        }

        // 只给玩家周围范围内的格子分配/更新 mark（池复用），entity / tile 共用一份
        private void Layout<T>(int layer, Dictionary<int2, MarkHit> layerMap,
            Dictionary<int2, MarkHit> at, Dictionary<int2, T> source,
            MarkSortOrder entityOrder, MarkSortOrder tileOrder,
            MarkColor fallbackColor, ref int used)
            where T : struct, ISelectionEntry<T>
        {
            var cam = Manager.camera.gameCamera;
            if (cam == null || source == null)
                return;
            var center = ActivationCenter();
            float halfH = cam.orthographicSize + 2f;
            float halfW = halfH * cam.aspect;
            emitted.Clear();
            foreach (var (pos, entry) in source)
            {
                var color = MarkColorOf(OverlayStates, pos, fallbackColor);
                var sprite = GetSprite(entry.IsTile, color);
                // 同格同图只画一次（多格实体铺开后，一格可能被多个实体/多个 key 重复覆盖）
                int spriteKey = (entry.IsTile ? 3 : 0) + (int)color;
                int marks = entry.MarkCount;
                for (int i = 0; i < marks; i++)
                {
                    entry.GetMark(i, out var offset, out var size);
                    var cell = new int2(Mathf.RoundToInt(pos.x + offset.x - (size.x - 1) * 0.5f),
                                        Mathf.RoundToInt(pos.y + offset.y - (size.y - 1) * 0.5f));
                    if (!emitted.Add((cell, spriteKey)))
                        continue;
                    var point = new float2(pos.x + offset.x, pos.y + offset.y);
                    if (math.abs(point.x - center.x) > halfW + size.x * 0.5f
                        || math.abs(point.y - center.z) > halfH + size.y * 0.5f)
                        continue;
                    var mark = GetSlot(layer, used++, (int)(entry.IsTile ? tileOrder : entityOrder));
                    if (mark == null)
                        continue;
                    SetPosition(mark, pos, offset, size);
                    mark.sprite = sprite;
                    Register(mark, pos, entry.IsTile, offset, size, layerMap, at);
                }
            }
        }

        // 非当前目标那一层：同样的排布，但固定半透明、order 压在 base 下面，且不登记查表
        private void LayoutGhost<T>(Dictionary<int2, T> source, ref int used)
            where T : struct, ISelectionEntry<T>
        {
            var cam = Manager.camera.gameCamera;
            if (cam == null || source == null)
                return;
            var center = ActivationCenter();
            float halfH = cam.orthographicSize + 2f;
            float halfW = halfH * cam.aspect;
            emitted.Clear();
            foreach (var (pos, entry) in source)
            {
                // 幽灵层不受当前框选影响：颜色固定按"正常记录"画
                var sprite = GetSprite(entry.IsTile, MarkColor.Green);
                int spriteKey = (entry.IsTile ? 3 : 0) + (int)MarkColor.Green;
                int marks = entry.MarkCount;
                for (int i = 0; i < marks; i++)
                {
                    entry.GetMark(i, out var offset, out var size);
                    var cell = new int2(Mathf.RoundToInt(pos.x + offset.x - (size.x - 1) * 0.5f),
                                        Mathf.RoundToInt(pos.y + offset.y - (size.y - 1) * 0.5f));
                    if (!emitted.Add((cell, spriteKey)))
                        continue;
                    var point = new float2(pos.x + offset.x, pos.y + offset.y);
                    if (math.abs(point.x - center.x) > halfW + size.x * 0.5f
                        || math.abs(point.y - center.z) > halfH + size.y * 0.5f)
                        continue;
                    var mark = GetSlot(GhostLayer, used++, (int)MarkSortOrder.GhostHide);
                    if (mark == null)
                        continue;
                    SetPosition(mark, pos, offset, size);
                    mark.sprite = sprite;
                    mark.color = new Color(1f, 1f, 1f, ghostAlpha);
                }
            }
        }

        private static MarkColor MarkColorOf(Dictionary<int2, MarkColor> states, int2 pos, MarkColor fallback) =>
            states != null && states.TryGetValue(pos, out var state) ? state : fallback;

        // 把 mark 覆盖到的格子登记下来，hover / 检查时一次查表就够
        private void Register(SpriteRenderer mark, int2 pos, bool tile, float2 offset, int2 size,
            Dictionary<int2, MarkHit> layer, Dictionary<int2, MarkHit> at)
        {
            var hit = new MarkHit { Mark = mark, Tile = tile, RecordPos = pos };
            bool baseLayer = ReferenceEquals(layer, baseMarkAt);
            bool overlayLayer = ReferenceEquals(layer, overlayMarkAt);
            int2 start = new(Mathf.RoundToInt(pos.x + offset.x - (size.x - 1) * 0.5f),
                             Mathf.RoundToInt(pos.y + offset.y - (size.y - 1) * 0.5f));
            for (int x = 0; x < size.x; x++)
            {
                for (int y = 0; y < size.y; y++)
                {
                    var key = start + new int2(x, y);
                    layer[key] = hit;
                    at[key] = hit;
                    if (baseLayer)
                    {
                        if (tile)
                            baseTileMarkAt[key] = hit;
                        else
                            baseEntityMarkAt[key] = hit;
                    }
                    else if (overlayLayer)
                    {
                        if (tile)
                            overlayTileMarkAt[key] = hit;
                        else
                            overlayEntityMarkAt[key] = hit;
                    }
                }
            }
        }

        private SpriteRenderer GetSlot(int layer, int index, int orderOffset)
            => lease?.Get(layer, index, orderOffset);

        private void Deactivate(int layer, int from)
            => lease?.DeactivateFrom(layer, from);

        // 进入放置模式时把选区占用的 slot 全部还给共享池
        public void ReleaseAll()
        {
            lease?.ReleaseAll();
            baseMarkAt.Clear();
            overlayMarkAt.Clear();
            markAtMain.Clear();
            baseEntityMarkAt.Clear();
            baseTileMarkAt.Clear();
            overlayEntityMarkAt.Clear();
            overlayTileMarkAt.Clear();
            checkTile.Hide();
            checkEntity.Hide();
            hoverTile.Hide();
            hoverEntity.Hide();
            overlayWasActive = false;
            baseDirty = true;
            overlayDirty = true;
        }

        // 把 entry 覆盖的所有格子取出来（多格实体 → 多个 mark）
        private static void FillCells<T>(in T entry, List<float2> offsets, List<int2> sizes)
            where T : struct, ISelectionEntry<T>
        {
            offsets.Clear();
            sizes.Clear();
            int count = entry.MarkCount;
            for (int i = 0; i < count; i++)
            {
                entry.GetMark(i, out var offset, out var size);
                offsets.Add(offset);
                sizes.Add(size);
            }
        }

        public Sprite GetSprite(bool tile, MarkColor color)
        {
            if (tile)
                return color == MarkColor.Blue ? TileBlue : color == MarkColor.Red ? TileRed : TileGreen;
            return color == MarkColor.Blue ? EntityBlue : color == MarkColor.Red ? EntityRed : EntityGreen;
        }

        private void SetPosition(SpriteRenderer mark, int2 pos, float2 offset, int2 size)
        {
            mark.GetComponent<RecordPosition>().Position = pos;
            mark.transform.localPosition = new Vector3(pos.x + offset.x, pos.y + offset.y, 0);
            mark.size = new(size.x, size.y);
        }
    }
}
