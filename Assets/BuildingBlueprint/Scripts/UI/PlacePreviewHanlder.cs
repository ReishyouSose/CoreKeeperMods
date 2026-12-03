using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using Pug.UnityExtensions;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class PlacePreviewHanlder : MonoBehaviour
    {
        private struct PreviewItem
        {
            // 世界格（底格，已含 pivot）
            public int2 Pos;
            // 占格数（图标用）
            public int2 Size;
            // null = 用 1×1 的蓝块标记
            public Sprite Sprite;
            public bool Tile;
            // true = 这个物品的图标本身按 variation 分了方向图，预览不再叠加旋转
            public bool DirectionBased;
        }

        public SpriteRenderer Template;
        public Transform Camera;
        public Transform MarkContainer;
        public PlacePivot Pivot;
        // 放置预览的蓝块也从 MarkRenderer 取，保证和选区同一套贴图
        public MarkRenderer Marks;

        [SerializeField] private float ghostAlpha = 0.55f;

        private List<PreviewItem> items = new();
        // 每个朝向摊平一次的 items 缓存（换蓝图/换 pivot 时清空）
        private readonly List<PreviewItem>[] itemCache = new List<PreviewItem>[8];
        private readonly int2[] itemCacheSize = new int2[8];
        private BuildingInfo cacheInfo;
        private PlacePivot cachePivot = (PlacePivot)(-1);
        private readonly HashSet<(int2, bool)> exist = new();
        public MarkPool Pool;
        private MarkPoolLease lease;
        // 物品图标是否随 variation 改变（4 向物件通常有 4 张方向图）。
        // 有方向图时图标本身已经表达了朝向，预览不再叠加旋转；否则按蓝图朝向旋转图标。
        private readonly Dictionary<ObjectID, bool> iconDirection = new();
        private BuildingInfo current;
        private bool layoutDirty = true;
        // 当前放置朝向：规范化的 8 种朝向 key（rotation 2 bit | 垂直镜像 1 bit）。
        // 按钮是“即时动作”，每次把 key 组合成动作之后的新 key（见 BlueprintTransform.OrientationKey）。
        private int orientationKey;
        private int2 previewSize;
        // 容器实际显示的位置：向锚点滑过去（原版是被放置图标自己 lerp，这里整份预览只动一个 Transform）。
        private Vector2 visualAnchor;
        private Vector2 anchorFrom;
        private Vector2 anchorTo;
        private float anchorRatio = 1f;
        private int2 anchor;
        private bool visualInit;
        // 换格后滑过去的时长（秒）。原版 PlacementIcon 是 0.04（一个 tick），视觉上太"啪"，这里放慢。
        [SerializeField] private float anchorLerpTime = 0.12f;
        private Vector2 lastLayoutAnchor = new(float.MinValue, float.MinValue);
        private Vector3 lastLayoutCamera = new(float.MaxValue, 0, 0);

        // 规范朝向的展开值（供预览/显示用；规范形式里 flipX 恒为 false）
        public int OrientationKey => orientationKey;
        public int Rotation => orientationKey & 3;
        public bool FlipY => (orientationKey & 4) != 0;

        private void Awake()
        {
            if (Pool != null)
                lease = Pool.Rent();
        }

        public void SetPool(MarkPool pool)
        {
            lease?.ReleaseAll();
            Pool = pool;
            lease = pool?.Rent();
            if (pool != null)
            {
                Template = pool.Template;
                MarkContainer = pool.Container;
            }
            layoutDirty = true;
            visualInit = false;
        }

        private void OnDisable()
        {
            lease?.ReleaseAll();
            // 放置模式会移动共享容器，退出时复位给选区用
            Pool?.ResetContainer();
        }

        // 只在换蓝图/换 pivot/换朝向时跑一遍命令，摊平成“要画哪些格子”；标记本身按可见范围懒创建、复用。
        public void RefreshPreview(BuildingInfo info, bool resetOrientation = false)
        {
            // 进入放置模式（或换蓝图）时回到原样朝向；
            // 旋转/翻转、换 pivot 走的是同一个方法但不复位
            if (resetOrientation)
                orientationKey = 0;
            // 换蓝图 / 换 pivot 会改变每个朝向的结果，缓存整张丢掉
            if (!ReferenceEquals(cacheInfo, info) || cachePivot != Pivot)
            {
                cacheInfo = info;
                cachePivot = Pivot;
                for (int i = 0; i < itemCache.Length; i++)
                    itemCache[i] = null;
            }
            current = info;
            if (itemCache[orientationKey] != null)
            {
                items = itemCache[orientationKey];
                previewSize = itemCacheSize[orientationKey];
                layoutDirty = true;
                visualInit = false;
                return;
            }
            var list = new List<PreviewItem>();
            items = list;
            exist.Clear();
            int2 pivot = default;
            if (info?.Commands != null && BuildingPlaceClient.Ins != null)
            {
                // 8 向表：本体只上传一次，预览按当前朝向索引取；服务端用同一份本体、同一个方法
                var commands = BuildingPlaceClient.GetOrientation(info, orientationKey, out previewSize);
                pivot = GetPivotOffset(previewSize);
                Collect(commands, pivot);
            }
            else
            {
                previewSize = info?.Size ?? default;
                pivot = GetPivotOffset(previewSize);
            }
            // 每个朝向的 items 只摊平一次（预览里旋转来回切是常态）
            itemCache[orientationKey] = list;
            itemCacheSize[orientationKey] = previewSize;
            layoutDirty = true;
            // 换蓝图/换 pivot 时直接吸附，避免从旧位置滑过来
            visualInit = false;
        }

        private void Collect(IReadOnlyList<PlaceCommand> commands, int2 pivot)
        {
            EntityCommand entity = default;
            SizeCommand size = default;
            int2 dir = default;
            bool hasEntity = false;
            foreach (var command in commands)
            {
                switch (command.Op)
                {
                    case PlaceOperator.Entity:
                        FlushEntity(entity, size, dir, pivot, ref hasEntity);
                        entity = command.ReadAs<EntityCommand>();
                        size = new SizeCommand { X = 1, Y = 1 };
                        dir = default;
                        hasEntity = true;
                        break;
                    case PlaceOperator.Size:
                        if (hasEntity)
                            size = command.ReadAs<SizeCommand>();
                        break;
                    case PlaceOperator.Direction:
                        if (hasEntity)
                            dir = command.ReadAs<DirectionCommand>().Direction;
                        break;
                    case PlaceOperator.Tile:
                        FlushEntity(entity, size, dir, pivot, ref hasEntity);
                        var tile = command.ReadAs<TileCommand>();
                        // 空格占位层（tileset=2）不会真的放下去，旧存档里可能还留着，不画
                        if (tile.TileCD.tileset != TileAccessor.DefaultTile.tileset)
                            AddCell(tile.Pos + pivot, true);
                        break;
                }
            }
            FlushEntity(entity, size, dir, pivot, ref hasEntity);
        }

        // 一个实体：优先画它“放下去之后”的世界贴图，再退回物品图标，最后退回逐格蓝块
        private void FlushEntity(in EntityCommand e, in SizeCommand s, int2 dir, int2 pivot, ref bool pending)
        {
            if (!pending)
                return;
            pending = false;
            bool hasMeta = BuildingPlaceClient.TryResolveEntityMeta(e.ObjectID, e.Variation, out var meta);
            int2 cellSize = new(math.max(1, s.X), math.max(1, s.Y));
            // 这个物件会不会跟着蓝图旋转：方向组件、墙挂变体、电路变体都算。
            // 不会旋转的（电线、椅子等）预览图标也不要转，否则预览会凭空多一个朝向。
            bool rotates = (dir.x != 0 || dir.y != 0)
                || (hasMeta && (meta.Wall || meta.DirectionBased || meta.VariationKind != EntityVariationKind.None));
            // 占格左下角 = 实体位置 - (占格-1)/2（纯整数，不查 prefab 偏移）。
            // SizeCommand 是保存时游戏按当前朝向算出的占格，比数据库里的未旋转尺寸可靠。
            int2 anchorCell = BlueprintTransform.AnchorFromPivot(e.Pos, cellSize);
            // 先把整个占格铺成蓝块，保证“范围”始终可见；图标只是叠在上面的虚影
            for (int x = 0; x < cellSize.x; x++)
            {
                for (int y = 0; y < cellSize.y; y++)
                    AddCell(new int2(anchorCell.x + x + pivot.x, anchorCell.y + y + pivot.y), false);
            }

            // 物件虚影（可选）：把物品图标缩放到占格上；蓝框始终显示
            if (!BuildingBlueprint.IconPreview.Value)
                return;
            var icon = PugDatabase.GetObjectInfo(e.ObjectID, e.Variation)?.icon;
            if (icon == null)
                return;
            items.Add(new PreviewItem
            {
                Pos = anchorCell + pivot,
                Size = cellSize,
                Sprite = icon,
                Tile = false,
                DirectionBased = !rotates || IconHasVariationSprites(e.ObjectID),
            });
        }

        // 同一个物品的 variation 0..3 是否用了不同的 icon。
        // true = 图标本身已经带方向，预览不要再转；false = 预览图标要按蓝图朝向转。
        private bool IconHasVariationSprites(ObjectID id)
        {
            if (iconDirection.TryGetValue(id, out bool cached))
                return cached;
            bool result = false;
            var first = PugDatabase.GetObjectInfo(id, 0)?.icon;
            if (first != null)
            {
                for (int v = 1; v <= 3; v++)
                {
                    var other = PugDatabase.GetObjectInfo(id, v)?.icon;
                    if (other != null && other != first)
                    {
                        result = true;
                        break;
                    }
                }
            }
            iconDirection[id] = result;
            return result;
        }

        // 按"格子 + 层"去重：同一格被多个实体覆盖时只留一个，tile 与 entity 各留一个。
        private void AddCell(int2 pos, bool tile)
        {
            if (!exist.Add((pos, tile)))
                return;
            items.Add(new PreviewItem { Pos = pos, Size = new int2(1, 1), Tile = tile });
        }

        private void LateUpdate()
        {
            // 必须放在 LateUpdate：相机的父物体位置（GetMouseGameViewPosition 用的就是它）在这一帧已经更新完，
            // 放在 Update 里可能读到上一帧的相机，玩家走动时预览就会和地形来回错一帧 —— 也就是"抖"。
            var camera = -Manager.camera.smoothedCameraPosition;
            Camera.localPosition = new(camera.x, camera.z, 0);
            UpdateAnchor();

            if (layoutDirty
                || math.abs(visualAnchor.x - lastLayoutAnchor.x) >= 1f
                || math.abs(visualAnchor.y - lastLayoutAnchor.y) >= 1f
                || math.abs(Manager.camera.smoothedCameraPosition.x - lastLayoutCamera.x) >= 1f
                || math.abs(Manager.camera.smoothedCameraPosition.z - lastLayoutCamera.z) >= 1f)
                LayoutMarks();

            if (Manager.ui.currentSelectedUIElement)
                return;
            // 旋转/翻转键位在 BuildingBlueprint.Update 里统一处理（可重绑定）
            if (Input.GetMouseButtonDown(1))
            {
                BlueprintUI.Ins.ExitPlaceMode();
                return;
            }
            if (!Input.GetMouseButtonDown(0))
                return;
            if (BuildingPlaceClient.Ins == null)
                return;
            BuildingPlaceClient.Ins.Place(current, anchor + GetPivotOffset(previewSize), orientationKey);
        }

        // 锚点逐帧跟着鼠标走，但换格时用原版 PlacementIcon 的方式 lerp 一个 tick，
        // 这样既不会因为少采样而落后相机，也不会整份预览一格一格地硬跳。
        private void UpdateAnchor()
        {
            int2 target = GetAnchor();
            anchor = target;
            var targetV = new Vector2(target.x, target.y);
            if (!visualInit)
            {
                visualAnchor = targetV;
                anchorTo = targetV;
                anchorRatio = 1f;
                visualInit = true;
            }
            else if (targetV != anchorTo)
            {
                anchorFrom = visualAnchor;
                anchorTo = targetV;
                // 统一都滑过去，不再对远距离做 8 格瞬移特判
                anchorRatio = 0f;
            }
            if (anchorRatio < 1f)
            {
                anchorRatio = math.min(1f, anchorRatio + Time.deltaTime / math.max(0.0001f, anchorLerpTime));
                // smoothstep 缓出：起步快、收尾软，纯线性在到达终点时是"啪"一下停住，很突兀
                float t = anchorRatio * anchorRatio * (3f - 2f * anchorRatio);
                visualAnchor = Vector2.Lerp(anchorFrom, anchorTo, t);
            }
            if (MarkContainer != null)
                MarkContainer.localPosition = new(visualAnchor.x, visualAnchor.y, 0);
        }

        // 和原版 SendClientInputSystem.CalculateMouseOrJoystickWorldPoint 同源：
        // 键鼠直接取逐帧的鼠标世界点（相机已经更新完，不会有延迟），
        // 手柄用 tick 采样出来的摇杆瞄准点。
        private static int2 GetAnchor()
        {
            var player = Manager.main.player;
            if (player == null || Manager.input.SystemPrefersKeyboardAndMouse())
                return EntityMonoBehaviour.ToWorldFromRender(Manager.ui.mouse.GetMouseGameViewPosition()).ToFloat2().RoundToInt2();
            var world = Manager.ecs != null ? Manager.ecs.ClientWorld : null;
            if (world != null)
            {
                var em = world.EntityManager;
                var e = player.entity;
                if (em.Exists(e) && em.HasComponent<ClientInput>(e))
                {
                    var point = em.GetComponentData<ClientInput>(e).mouseOrJoystickWorldPoint;
                    if (!math.all(point == float2.zero))
                        return point.RoundToInt2();
                }
            }
            return EntityMonoBehaviour.ToWorldFromRender(Manager.ui.mouse.GetMouseGameViewPosition()).ToFloat2().RoundToInt2();
        }

        // 只给屏幕内的格子分配/更新标记（不足才 Instantiate，多的直接回收），
        // 蓝图几千格时不用一次建几千个 SpriteRenderer。
        private void LayoutMarks()
        {
            lastLayoutAnchor = visualAnchor;
            lastLayoutCamera = Manager.camera.smoothedCameraPosition;
            layoutDirty = false;
            var cam = Manager.camera.gameCamera;
            if (cam == null)
                return;
            float halfH = cam.orthographicSize + 2f;
            float halfW = halfH * cam.aspect;
            var center = Manager.camera.smoothedCameraPosition;
            int used = 0;
            int baseOrder = Template != null ? Template.sortingOrder : 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item.Sprite != null)
                {
                    // 图标虚影：底格 + (占格-1)/2 就是图标中心（相对父节点 MarkContainer）
                    float2 localCenter = new(
                        item.Pos.x + (item.Size.x - 1) * 0.5f,
                        item.Pos.y + (item.Size.y - 1) * 0.5f);
                    // 可见性判断用世界坐标：父节点已经带着 visualAnchor
                    float2 world = new(visualAnchor.x + localCenter.x, visualAnchor.y + localCenter.y);
                    if (math.abs(world.x - center.x) > halfW + item.Size.x * 0.5f
                        || math.abs(world.y - center.z) > halfH + item.Size.y * 0.5f)
                        continue;
                    var slot = GetSlot(used++);
                    if (slot == null)
                        continue;
                    slot.sprite = item.Sprite;
                    slot.color = new Color(1f, 1f, 1f, ghostAlpha);
                    // 图标叠在蓝块上面（蓝块负责显示范围）
                    slot.sortingOrder = baseOrder + 1;
                    // 方向化变体已经把朝向画进去了；其它物体用 transform 表现旋转/翻转
                    bool extra = !item.DirectionBased;
                    float angle = extra ? -90f * Rotation : 0f;
                    slot.transform.localRotation = Quaternion.Euler(0f, 0f, angle);
                    // 图标按 sprite 自身尺寸归一化，保证虚影正好占满占格
                    var bounds = item.Sprite.bounds.size;
                    float sx = item.Size.x / math.max(0.001f, bounds.x);
                    float sy = item.Size.y / math.max(0.001f, bounds.y);
                    // 规范形式只有“旋转 + 垂直镜像”：先缩放（镜像）再旋转，正好等价
                    if (extra && FlipY)
                        sy = -sy;
                    slot.transform.localScale = new Vector3(sx, sy, 1f);
                    slot.transform.localPosition = new(localCenter.x, localCenter.y, 0);
                    if (!slot.gameObject.activeSelf)
                        slot.gameObject.SetActive(true);
                    continue;
                }

                // 蓝块：预览在世界里的格子坐标 = 锚点 + 蓝图内偏移；
                // 不能用 MarkContainer.position（那是"相机局部空间"里的值，和相机坐标叠加会翻倍）
                float wx = visualAnchor.x + item.Pos.x;
                float wy = visualAnchor.y + item.Pos.y;
                if (math.abs(wx - center.x) > halfW + 0.5f
                    || math.abs(wy - center.z) > halfH + 0.5f)
                    continue;
                var cellSlot = GetSlot(used++);
                if (cellSlot == null)
                    continue;
                cellSlot.sprite = Marks != null ? Marks.GetSprite(item.Tile, MarkColor.Blue) : null;
                cellSlot.color = Color.white;
                cellSlot.sortingOrder = baseOrder;
                cellSlot.transform.localRotation = Quaternion.identity;
                cellSlot.transform.localScale = Vector3.one;
                cellSlot.transform.localPosition = new(item.Pos.x, item.Pos.y, 0);
                if (!cellSlot.gameObject.activeSelf)
                    cellSlot.gameObject.SetActive(true);
            }
            lease?.DeactivateFrom(0, used);
        }

        private SpriteRenderer GetSlot(int index) => lease?.Get(0, index, 0);

        private int2 GetPivotOffset(int2 size)
        {
            int w = -size.x;
            int h = -size.y;
            int halfW = w / 2;
            int halfH = h / 2;

            return Pivot switch
            {
                PlacePivot.BottomLeft => new int2(0, 0),
                PlacePivot.BottomCenter => new int2(halfW, 0),
                PlacePivot.BottomRight => new int2(w, 0),
                PlacePivot.LeftCenter => new int2(0, halfH),
                PlacePivot.Center => new int2(halfW, halfH),
                PlacePivot.RightCenter => new int2(w, halfH),
                PlacePivot.TopLeft => new int2(0, h),
                PlacePivot.TopCenter => new int2(halfW, h),
                PlacePivot.TopRight => new int2(w, h),
                _ => int2.zero,
            };
        }

        public void SwitchPivot(UIPlacePivot go)
        {
            Pivot = go.Pivot;
            RefreshPreview(current);
        }

        // ---- 朝向（贴到 UI 按钮上的即时动作）----
        // 内部状态是规范化的 8 种朝向 key：rotation(0..3) | 垂直镜像(bit2)。
        // 每个按钮 = 在当前朝向上左乘一个动作，得到“动作之后”的 key。

        // 顺时针 90°（按钮：无参数）
        public void RotateClockwise()
        {
            SetOrientation(BlueprintTransform.RotateOrientationCw(orientationKey));
        }

        // 逆时针 90°（按钮：无参数）
        public void RotateCounterClockwise()
        {
            SetOrientation(BlueprintTransform.RotateOrientationCcw(orientationKey));
        }

        // 水平翻转（按钮：无参数）——屏幕左右镜像
        public void FlipHorizontal()
        {
            SetOrientation(BlueprintTransform.FlipOrientationHorizontal(orientationKey));
        }

        // 垂直翻转（按钮：无参数）——屏幕上下镜像
        public void FlipVertical()
        {
            SetOrientation(BlueprintTransform.FlipOrientationVertical(orientationKey));
        }

        // 直接设置朝向 key（0..7，给 UI 恢复状态用；按钮一般不需要）
        public void SetOrientation(int key)
        {
            orientationKey = ((key % 8) + 8) % 8;
            RefreshPreview(current);
        }

        // 回到原样朝向
        public void ResetOrientation()
        {
            SetOrientation(0);
        }
    }
}
