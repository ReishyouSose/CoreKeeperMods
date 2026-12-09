using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using PugTilemap;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    // 存档详情里的小地图预览。
    // 按 mask 的可见区域逐格渲染，对象数量最多等于可见格数，不随蓝图尺寸增长。
    public class UIBuildingMiniMap : ButtonUIElement
    {
        public List<PugText> HorizonText;
        public List<PugText> VerticalText;
        public List<SpriteRenderer> Icons = new();
        public Transform SlotContainer;
        public Transform IconMask;
        public Transform HorizonMask;
        public Transform VerticalMask;

        public SpriteRenderer SlotTemplate => Icons.Count > 0 ? Icons[0] : null;

        private readonly Dictionary<int2, Color> map = new();
        private readonly Dictionary<TileCD, Color> tileColors = new();
        private bool colorsLoaded;

        private BuildingInfo info;
        // 拖动后的地图偏移（UI 本地单位），图标和坐标轴一起移动
        private Vector2 pan;
        private bool dragging;
        private Vector3 lastMouse;

        // 模板自身的基础偏移，实例化后必须保留，否则完美像素会对不齐
        private bool basesCached;
        private Vector3 iconBase;
        private Vector3 horizonBase;
        private Vector3 verticalBase;
        // 每个刻度对象固定绑定一个坐标值，拖动时只移动，不反复改文本
        private readonly Dictionary<int, PugText> horizonLabels = new();
        private readonly Dictionary<int, PugText> verticalLabels = new();

        // 拖动过、且当前有预览内容时才需要“复位坐标”
        public bool IsPanned => info != null && pan != Vector2.zero;

        public void ResetToZero()
        {
            pan = Vector2.zero;
            dragging = false;
            if (info != null)
            {
                Redraw();
                return;
            }
            HideIconsFrom(0);
            RedrawCoordinates();
        }

        // 没有选中蓝图时：保留小地图和坐标轴，只清空图标并回到 0,0
        public void ClearSelection()
        {
            info = null;
            pan = Vector2.zero;
            dragging = false;
            CacheBases();
            if (SlotContainer != null)
                SlotContainer.localPosition = Vector3.zero;
            HideIconsFrom(0);
            RedrawCoordinates();
        }

        protected override void Awake()
        {
            base.Awake();
            EnsureColors();
            CacheBases();
            ClearSelection();
        }
        protected override void OnDisable()
        {
            base.OnDisable();
            dragging = false;
        }

        private void Update()
        {
            if (info == null || IconMask == null || SlotContainer == null)
                return;
            if (Manager.ui == null || Manager.ui.mouse == null)
                return;

            Vector3 mouse = Manager.ui.mouse.GetMouseUIViewPosition();
            if (Input.GetMouseButtonDown(0))
            {
                dragging = IsInsideMask(mouse);
                lastMouse = mouse;
            }

            if (!Input.GetMouseButton(0))
            {
                dragging = false;
                return;
            }
            if (!dragging)
                return;

            Vector3 delta = transform.InverseTransformVector(mouse - lastMouse);
            lastMouse = mouse;
            if (delta.sqrMagnitude <= 0f)
                return;

            pan += new Vector2(delta.x, delta.y);
            ClampPan();
            Redraw();
        }
        public override List<TextAndFormatFields> GetHoverDescription()
        {
            if (dragging)
                return null;
            return base.GetHoverDescription();
        }
        private void CacheBases()
        {
            if (basesCached)
                return;
            if (IconMask == null || SlotContainer == null)
                return;
            if (Icons.Count > 0 && Icons[0] != null)
                iconBase = Icons[0].transform.localPosition;
            if (HorizonText.Count > 0 && HorizonText[0] != null)
                horizonBase = HorizonText[0].transform.localPosition;
            if (VerticalText.Count > 0 && VerticalText[0] != null)
                verticalBase = VerticalText[0].transform.localPosition;
            basesCached = true;
        }

        private bool IsInsideMask(Vector3 uiMouse)
        {
            Vector3 local = IconMask.InverseTransformPoint(uiMouse);
            return Mathf.Abs(local.x) <= 0.5f && Mathf.Abs(local.y) <= 0.5f;
        }

        private void EnsureColors()
        {
            if (colorsLoaded)
                return;
            colorsLoaded = true;
            var table = Resources.Load<TileTypeColorTable>("TileTypeColorTable");
            if (table == null)
                return;
            foreach (var tileSetColors in table.tileSetColors)
            {
                foreach (var tileColor in tileSetColors.tileColors)
                {
                    tileColors[new TileCD
                    {
                        tileset = (int)tileSetColors.pugMapTileset,
                        tileType = tileColor.tileType
                    }] = tileColor.color;
                }
            }
        }

        public void Clear()
        {
            dragging = false;
            horizonLabels.Clear();
            verticalLabels.Clear();
            for (int i = 0; i < Icons.Count; i++)
            {
                if (Icons[i] != null)
                    Icons[i].gameObject.SetActive(false);
            }
            HideTexts(HorizonText);
            HideTexts(VerticalText);
        }

        public void Refresh(BuildingInfo info)
        {
            this.info = info;
            dragging = false;
            pan = Vector2.zero;
            CacheBases();
            Clear();
            EnsureColors();
            BuildMap(info);

            if (SlotContainer != null)
                SlotContainer.localPosition = Vector3.zero;
            Redraw();
        }

        private void Redraw()
        {
            var template = SlotTemplate;
            if (info == null || template == null || SlotContainer == null || IconMask == null)
                return;

            float cellX = template.size.x > 0f ? template.size.x : 0.0625f;
            float cellY = template.size.y > 0f ? template.size.y : 0.0625f;
            float halfW = Mathf.Abs(IconMask.localScale.x) * 0.5f;
            float halfH = Mathf.Abs(IconMask.localScale.y) * 0.5f;
            float maskCenterX = IconMask.localPosition.x;
            float maskCenterY = IconMask.localPosition.y;

            int minX = Mathf.FloorToInt((maskCenterX - halfW - iconBase.x - pan.x) / cellX);
            int maxX = Mathf.CeilToInt((maskCenterX + halfW - iconBase.x - pan.x) / cellX) - 1;
            int minY = Mathf.FloorToInt((maskCenterY - halfH - iconBase.y - pan.y) / cellY);
            int maxY = Mathf.CeilToInt((maskCenterY + halfH - iconBase.y - pan.y) / cellY) - 1;

            int index = 0;
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    if (!map.TryGetValue(new int2(x, y), out var color))
                        continue;
                    var slot = GetOrCreateSlot(index++);
                    if (slot == null)
                        continue;
                    slot.color = color;
                    slot.transform.localPosition = new Vector3(
                        iconBase.x + x * cellX + pan.x,
                        iconBase.y + y * cellY + pan.y,
                        iconBase.z);
                }
            }

            HideIconsFrom(index);
            RedrawCoordinates();
        }

        private void RedrawCoordinates()
        {
            // 1 格 = 1 / cellX 个 cell；坐标轴每 1 个 UI 单位画一个刻度。
            // 模板自身已经带有基础偏移，刻度位置必须加回该偏移。
            const float unit = 1f;
            if (SlotTemplate == null)
                return;

            if (HorizonMask != null && HorizonText.Count > 0 && HorizonText[0] != null)
            {
                float center = HorizonMask.localPosition.x;
                float half = Mathf.Abs(HorizonMask.localScale.x) * 0.5f;
                int min = Mathf.CeilToInt((center - half - horizonBase.x - pan.x) / unit);
                int max = Mathf.FloorToInt((center + half - horizonBase.x - pan.x) / unit);
                if (min <= max)
                    // 可见范围左右各多留 1 个单位，超出后才回收文本对象
                    DrawAxisLabels(HorizonText, horizonLabels, min - 1, max + 1, true, horizonBase, pan.x);
            }

            if (VerticalMask != null && VerticalText.Count > 0 && VerticalText[0] != null)
            {
                float center = VerticalMask.localPosition.y;
                float half = Mathf.Abs(VerticalMask.localScale.y) * 0.5f;
                int min = Mathf.CeilToInt((center - half - verticalBase.y - pan.y) / unit);
                int max = Mathf.FloorToInt((center + half - verticalBase.y - pan.y) / unit);
                if (min <= max)
                    // 可见范围上下各多留 1 个单位，超出后才回收文本对象
                    DrawAxisLabels(VerticalText, verticalLabels, min - 1, max + 1, false, verticalBase, pan.y);
            }
        }

        // 同一个坐标值始终复用同一个文本对象，避免拖动时可见文本被重新赋值而跳变
        private static void DrawAxisLabels(List<PugText> pool, Dictionary<int, PugText> labels,
            int min, int max, bool horizontal, Vector3 origin, float pan)
        {
            if (pool.Count == 0 || pool[0] == null)
                return;

            List<int> remove = null;
            foreach (var pair in labels)
            {
                if (pair.Key < min || pair.Key > max)
                    (remove ??= new List<int>()).Add(pair.Key);
            }
            if (remove != null)
            {
                for (int i = 0; i < remove.Count; i++)
                {
                    int n = remove[i];
                    if (labels.TryGetValue(n, out var old) && old != null)
                        old.gameObject.SetActive(false);
                    labels.Remove(n);
                }
            }

            for (int n = min; n <= max; n++)
            {
                if (!labels.TryGetValue(n, out var text) || text == null)
                {
                    text = TakeFreeText(pool);
                    if (text == null)
                        continue;
                    // 只 SetText 不会立刻重绘；坐标刻度必须强制 Render
                    text.Render(n.ToString(), false, true, true);
                    labels[n] = text;
                }

                text.gameObject.SetActive(true);
                text.transform.localPosition = horizontal
                    ? new Vector3(origin.x + n + pan, origin.y, origin.z)
                    : new Vector3(origin.x, origin.y + n + pan, origin.z);
            }
        }

        private static PugText TakeFreeText(List<PugText> pool)
        {
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i] != null && !pool[i].gameObject.activeSelf)
                    return pool[i];
            }

            var template = pool[0];
            if (template == null)
                return null;
            var clone = Instantiate(template, template.transform.parent);
            pool.Add(clone);
            return clone;
        }

        private void ClampPan()
        {
            var template = SlotTemplate;
            if (info == null || template == null || IconMask == null)
                return;

            float cellX = template.size.x > 0f ? template.size.x : 0.0625f;
            float cellY = template.size.y > 0f ? template.size.y : 0.0625f;
            float halfW = Mathf.Abs(IconMask.localScale.x) * 0.5f;
            float halfH = Mathf.Abs(IconMask.localScale.y) * 0.5f;
            float mapHalfW = info.Size.x * cellX * 0.5f;
            float mapHalfH = info.Size.y * cellY * 0.5f;

            float maxX = Mathf.Max(0f, mapHalfW - halfW + cellX * 2f);
            float maxY = Mathf.Max(0f, mapHalfH - halfH + cellY * 2f);
            pan.x = Mathf.Clamp(pan.x, -maxX, maxX);
            pan.y = Mathf.Clamp(pan.y, -maxY, maxY);
        }

        private void BuildMap(BuildingInfo info)
        {
            map.Clear();
            if (info == null || info.Commands == null)
                return;
            var origin = -info.Size / 2;
            EntityCommand entity = default;
            int2 pos = default;

            foreach (var command in info.Commands)
            {
                switch (command.Op)
                {
                    case PlaceOperator.Tile:
                        var tile = command.ReadAs<TileCommand>();
                        pos = tile.Pos + origin;
                        var tileCD = tile.TileCD;
                        if (!tiles.TryGetValue(pos, out var t) || t.tileType.GetSurfacePriority() < tileCD.tileType.GetSurfacePriority())
                            tiles[pos] = tileCD;
                        break;
                    case PlaceOperator.Entity:
                        entity = command.ReadAs<EntityCommand>();
                        pos = entity.Pos + origin;
                        break;
                    case PlaceOperator.Size:
                        var size = command.ReadAs<SizeCommand>();
                        var color = PugDatabase.GetObjectInfo(entity.ObjectID, entity.Variation).mapColor;
                        for (int x = 0; x < size.X; x++)
                        {
                            for (int y = 0; y < size.Y; y++)
                                map[new int2(pos.x + x, pos.y + y)] = color;
                        }
                        break;
                }
            }

            foreach (var (p, tile) in tiles)
            {
                if (!map.ContainsKey(p))
                {
                    tileColors.TryGetValue(tile, out var color);
                    map[p] = color;
                }
            }
            tiles.Clear();
        }

        private SpriteRenderer GetOrCreateSlot(int index)
        {
            var template = SlotTemplate;
            if (template == null)
                return null;
            if (index >= Icons.Count)
                Icons.Add(Instantiate(template, SlotContainer));
            var slot = Icons[index];
            slot.gameObject.SetActive(true);
            return slot;
        }

        private void HideIconsFrom(int index)
        {
            for (int i = index; i < Icons.Count; i++)
            {
                if (Icons[i] != null)
                    Icons[i].gameObject.SetActive(false);
            }
        }

        private static void HideTexts(List<PugText> texts)
        {
            for (int i = 0; i < texts.Count; i++)
            {
                if (texts[i] != null)
                    texts[i].gameObject.SetActive(false);
            }
        }

        private readonly Dictionary<int2, TileCD> tiles = new();
    }
}
