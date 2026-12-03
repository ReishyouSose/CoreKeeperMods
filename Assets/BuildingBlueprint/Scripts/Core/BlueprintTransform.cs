using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Enums;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 实体 variation 的旋转语义。原版放置时，只有下面这些“用变体表示朝向”的物件
    // 会随方向改 variation；其余物件的 variation 只是状态/外观。
    public enum EntityVariationKind
    {
        // variation 和朝向无关（普通物件、电线、箱子……）
        None = 0,
        // 4 个方向变体：N/E/S/W 对应 variation 0..3（DirectionBasedOnVariationCD、方向化电路）
        FourWay = 1,
        // 2 个轴向变体：0 = 竖直，1 = 水平（I 形电路）
        Axis = 2,
        // 4 个拐角变体：0 = 缺 N/E，1 = 缺 E/S，2 = 缺 S/W，3 = 缺 W/N（L 形电路）
        Corner = 3,
        // 3 个交叉变体：0 = 直通(NS/EW)，1 = NE/SW 配对，2 = NW/SE 配对（十字电路）
        Cross = 4,
    }

    // 一个可放置实体的预制体信息（旋转/翻转时要用）
    public struct BlueprintEntityMeta
    {
        public bool Valid;
        // 未旋转的原始占格
        public int2 PrefabSize;
        // 预制体的角落偏移（原版 RotateTransform 用的那个）
        public int2 Corner;
        // true = variation 编码了方向（DirectionBasedOnVariationCD）
        public bool DirectionBased;
        // 原版墙挂物：variation = 墙侧方向 (+1 偏移见 WallStartAtOne)
        public bool Wall;
        public bool WallStartAtOne;
        // 非 DirectionBasedOnVariationCD、但 variation 也按几何旋转的电路变体
        public EntityVariationKind VariationKind;
    }

    // 把蓝图的 PlaceCommand 流按“翻转 + 旋转”重写。
    // rotation: 0..3，顺时针 90° 步进；flipX/flipY 先做，再旋转。
    // 物块只改坐标；实体改坐标 / Direction / Variation / Size。
    public static class BlueprintTransform
    {
        public delegate bool MetaResolver(ObjectID objectId, int variation, out BlueprintEntityMeta meta);

        private struct EntitySlot
        {
            public int Start;
            public int SizeIndex;
            public int DirIndex;
            public EntityCommand Entity;
            public SizeCommand Size;
            public int2 Dir;
            public BlueprintEntityMeta Meta;
            public int2 Anchor;
        }

        public static IReadOnlyList<PlaceCommand> Apply(IReadOnlyList<PlaceCommand> source,
            int rotation, bool flipX, bool flipY, MetaResolver resolve, out int2 size)
        {
            rotation = ((rotation % 4) + 4) % 4;

            var result = new List<PlaceCommand>(source.Count);
            result.AddRange(source);

            // ---- 1. 解析实体分组（Entity + 后面紧跟的 Size/Direction，其它命令原样保留）----
            var slots = new List<EntitySlot>();
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Op != PlaceOperator.Entity)
                    continue;
                int end = source.Count;
                for (int j = i + 1; j < source.Count; j++)
                {
                    if (source[j].Op == PlaceOperator.Entity || source[j].Op == PlaceOperator.Tile)
                    {
                        end = j;
                        break;
                    }
                }
                int sizeIndex = -1, dirIndex = -1;
                for (int j = i + 1; j < end; j++)
                {
                    if (source[j].Op == PlaceOperator.Size && sizeIndex < 0)
                        sizeIndex = j;
                    else if (source[j].Op == PlaceOperator.Direction && dirIndex < 0)
                        dirIndex = j;
                }
                var entity = source[i].ReadAs<EntityCommand>();
                var cmdSize = sizeIndex >= 0
                    ? source[sizeIndex].ReadAs<SizeCommand>()
                    : new SizeCommand { X = 1, Y = 1 };
                int2 dir = dirIndex >= 0 ? source[dirIndex].ReadAs<DirectionCommand>().Direction : default;
                BlueprintEntityMeta meta;
                if (resolve == null || !resolve(entity.ObjectID, entity.Variation, out meta) || !meta.Valid)
                    meta = FallbackMeta(cmdSize, dir);
                slots.Add(new EntitySlot
                {
                    Start = i,
                    SizeIndex = sizeIndex,
                    DirIndex = dirIndex,
                    Entity = entity,
                    Size = cmdSize,
                    Dir = dir,
                    Meta = meta,
                });
            }

            // ---- 2. 包围盒（实体按占格算，物块按格子算）----
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                int r = ResolveOldRotation(slot.Dir, slot.Entity.Variation, slot.Meta);
                float2 anchor = AnchorOf(slot, r);
                int2 cell = new((int)math.floor(anchor.x + 0.5f), (int)math.floor(anchor.y + 0.5f));
                int2 footprint = SlotFootprint(slot, r);
                slot.Anchor = cell;
                slots[i] = slot;
                minX = math.min(minX, cell.x);
                minY = math.min(minY, cell.y);
                maxX = math.max(maxX, cell.x + footprint.x - 1);
                maxY = math.max(maxY, cell.y + footprint.y - 1);
            }
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Op != PlaceOperator.Tile)
                    continue;
                int2 pos = source[i].ReadAs<TileCommand>().Pos;
                minX = math.min(minX, pos.x);
                minY = math.min(minY, pos.y);
                maxX = math.max(maxX, pos.x);
                maxY = math.max(maxY, pos.y);
            }
            if (minX == int.MaxValue)
            {
                size = default;
                return source;
            }

            int width = maxX - minX + 1;
            int height = maxY - minY + 1;

            // 尺寸口径：内容外接矩形（实体按“锚点 + 占格”，物块按格子），
            // 即真实占用的范围。预览的 pivot 用它，多格实体在“原样朝向”下也不会偏；
            // 旋转 90° 时长宽互换。8 个朝向共用这一条规则。
            size = ((rotation & 1) != 0)
                ? new int2(height - 1, width - 1)
                : new int2(width - 1, height - 1);

            if (rotation == 0 && !flipX && !flipY)
                return source;

            // ---- 3. 重写实体 ----
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                int rOld = ResolveOldRotation(slot.Dir, slot.Entity.Variation, slot.Meta);
                int2 dirOld = slot.Dir;
                if (slot.Meta.DirectionBased && dirOld.x == 0 && dirOld.y == 0)
                    dirOld = DirectionBasedOnVariationCD.GetDirectionFromVariation(rOld);

                int2 dirNew = TransformDir(dirOld, rotation, flipX, flipY);
                int rNew = DirectionIndex(dirNew);

                int newVariation = slot.Entity.Variation;
                int2 newPos;
                int2 footprintNew;

                // 原版墙挂物：variation 直接表示“挂在哪一侧墙上”（0..3，可 +1）。
                // 位置 = 所挂墙格 + 墙侧方向；所以旋转时先把墙格和墙侧方向一起转，
                // 再反推位置/变体，和原版 PlaceObjectSlot 墙分支同一套公式。
                int2 wallDirOld = default;
                if (slot.Meta.Wall)
                    wallDirOld = DirectionBasedOnVariationCD.GetDirectionFromVariation(
                        slot.Entity.Variation, slot.Meta.WallStartAtOne);

                if (slot.Meta.Wall && (wallDirOld.x != 0 || wallDirOld.y != 0))
                {
                    int2 wallCellOld = slot.Entity.Pos - wallDirOld;
                    int2 wallCellNew = TransformCell(wallCellOld, minX, minY, width, height, rotation, flipX, flipY);
                    dirNew = TransformDir(wallDirOld, rotation, flipX, flipY);
                    newPos = wallCellNew + dirNew;
                    newVariation = DirectionBasedOnVariationCD.GetVariationFromDirection(dirNew, slot.Meta.WallStartAtOne);
                    // 墙饰的占格不随墙侧旋转交换（原版 ObjectCanBeRotated 对墙饰返回 false）
                    footprintNew = SlotFootprint(slot, 0);
                }
                else
                {
                    // 锚点 / 占格都是整数，旋转后只在生成 pivot 时做一次整数换算
                    float2 anchorF = AnchorOf(slot, rOld);
                    int2 footprintOld = SlotFootprint(slot, rOld);
                    footprintNew = SlotFootprint(slot, rNew);
                    float2 rel0 = new(anchorF.x - minX, anchorF.y - minY);
                    float2 rel1 = rel0 + new float2(footprintOld.x, footprintOld.y);
                    float2 t0 = TransformPoint(rel0, width, height, rotation, flipX, flipY);
                    float2 t1 = TransformPoint(rel1, width, height, rotation, flipX, flipY);
                    float2 newAnchorF = math.min(t0, t1);
                    int2 newAnchor = new(
                        (int)math.round(newAnchorF.x),
                        (int)math.round(newAnchorF.y));
                    newPos = PivotFromAnchor(newAnchor, footprintNew);

                    if (slot.Meta.DirectionBased)
                    {
                        // 保留 variation 中方向位以外的高位（开关/状态）
                        newVariation = rNew + (slot.Entity.Variation - rOld);
                    }
                    else
                    {
                        newVariation = TransformVariation(slot.Meta.VariationKind,
                            slot.Entity.Variation, rotation, flipX, flipY);
                    }
                }

                result[slot.Start] = new EntityCommand
                {
                    ObjectID = slot.Entity.ObjectID,
                    Variation = newVariation,
                    Pos = newPos,
                }.Write();
                if (slot.SizeIndex >= 0)
                    result[slot.SizeIndex] = new SizeCommand { X = footprintNew.x, Y = footprintNew.y }.Write();
                if (slot.DirIndex >= 0 && !slot.Meta.Wall)
                    result[slot.DirIndex] = new DirectionCommand { Direction = dirNew }.Write();
            }

            // ---- 4. 重写物块 ----
            for (int i = 0; i < source.Count; i++)
            {
                if (source[i].Op != PlaceOperator.Tile)
                    continue;
                var tile = source[i].ReadAs<TileCommand>();
                float2 rel = new(tile.Pos.x - minX, tile.Pos.y - minY);
                float2 c0 = TransformPoint(rel, width, height, rotation, flipX, flipY);
                float2 c1 = TransformPoint(rel + 1, width, height, rotation, flipX, flipY);
                int2 newPos = new(
                    (int)math.round(math.min(c0.x, c1.x)),
                    (int)math.round(math.min(c0.y, c1.y)));
                result[i] = new TileCommand { TileCD = tile.TileCD, Pos = newPos }.Write();
            }

            return result;
        }

        // ---- 变换基元 ----

        // 顺时针旋转 90° 的点变换：(u,v) -> (v, W-u)
        public static float2 TransformPoint(float2 p, int width, int height, int rotation, bool flipX, bool flipY)
        {
            float u = p.x, v = p.y, w = width, h = height;
            if (flipX)
                u = w - u;
            if (flipY)
                v = h - v;
            for (int i = 0; i < rotation; i++)
            {
                float nu = v;
                float nv = w - u;
                u = nu;
                v = nv;
                (w, h) = (h, w);
            }
            return new float2(u, v);
        }

        public static int2 TransformDir(int2 dir, int rotation, bool flipX, bool flipY)
        {
            float x = dir.x, y = dir.y;
            if (flipX)
                x = -x;
            if (flipY)
                y = -y;
            for (int i = 0; i < rotation; i++)
            {
                float nx = y;
                float ny = -x;
                x = nx;
                y = ny;
            }
            return new int2((int)math.round(x), (int)math.round(y));
        }

        // 方向 -> 0..3（0=北(+y)，1=东(+x)，2=南(-y)，3=西(-x)）
        public static int DirectionIndex(int2 dir) =>
            DirectionBasedOnVariationCD.GetVariationFromDirection(dir, false);

        // 16 种 (rotation, flipX, flipY) 几何上只有 8 种：
        //   flipX + flipY = 旋转 180°
        //   flipX         = flipY + 旋转 180°
        // 规范成 key = rotation(2bit) | flipY(1bit)，范围 0..7。
        public static int OrientationKey(int rotation, bool flipX, bool flipY)
        {
            rotation = ((rotation % 4) + 4) % 4;
            if (flipX)
            {
                rotation = (rotation + 2) & 3;
                flipY = !flipY;
            }
            return rotation | (flipY ? 4 : 0);
        }

        public static void OrientationFromKey(int key, out int rotation, out bool flipX, out bool flipY)
        {
            rotation = key & 3;
            flipX = false;
            flipY = (key & 4) != 0;
        }

        // ---- 规范朝向 key 上的即时动作（UI 按钮用）----
        // 规范形式 T(k,f) = R(k) · Vy^f（先垂直镜像，再顺时针旋转 k*90°）。
        // 动作都是“左乘”，即作用在当前朝向的屏幕空间上。

        public static int RotateOrientationCw(int key) =>
            (((key & 3) + 1) & 3) | (key & 4);

        public static int RotateOrientationCcw(int key) =>
            (((key & 3) + 3) & 3) | (key & 4);

        // 水平（屏幕左右）镜像：H · R(k) · Vy^f = R(2-k) · Vy^(1-f)
        public static int FlipOrientationHorizontal(int key)
        {
            int rot = key & 3;
            int flip = (key >> 2) & 1;
            return ((2 - rot) & 3) | ((flip ^ 1) << 2);
        }

        // 垂直（屏幕上下）镜像：V · R(k) · Vy^f = R(-k) · Vy^(1-f)
        public static int FlipOrientationVertical(int key)
        {
            int rot = key & 3;
            int flip = (key >> 2) & 1;
            return ((-rot) & 3) | ((flip ^ 1) << 2);
        }

        // 原版“锚点 -> pivot”的偏移（r=0 时就是预置体中心）
        public static float2 CenterOffset(in BlueprintEntityMeta meta, int rotation)
        {
            int2 prefabSize = meta.PrefabSize;
            float3 center = new(prefabSize.x / 2f - 0.5f, 0f, prefabSize.y / 2f - 0.5f);
            DirectionCD.RotateTransform(quaternion.identity, center, rotation,
                meta.Corner, prefabSize, out _, out float3 offset);
            return new float2(offset.x, offset.z);
        }

        // 实体位置（pivot）与占格左下角（锚点）的关系：纯整数，不引入半格。
        // 2x1 的物体 pivot 在 (0,0) 时占 (0,0)-(1,0)；3x1 时占 (-1,0)-(1,0)。
        // 之前用 DirectionCD.RotateTransform 算出来的偏移带 0.5/1.5 这种半格项，
        // 2 格宽的物体在未旋转时就会被推偏 1~2 格。
        public static int2 AnchorFromPivot(int2 pivot, int2 footprint) =>
            new(pivot.x - (footprint.x - 1) / 2, pivot.y - (footprint.y - 1) / 2);

        public static int2 PivotFromAnchor(int2 anchor, int2 footprint) =>
            new(anchor.x + (footprint.x - 1) / 2, anchor.y + (footprint.y - 1) / 2);

        // 命令里这条实体的“锚点格”（占格左下角），预览和包围盒共用。
        public static int2 AnchorCell(in EntityCommand entity, int2 dir, in BlueprintEntityMeta meta)
        {
            int r = ResolveOldRotation(dir, entity.Variation, meta);
            return AnchorFromPivot(entity.Pos, Footprint(meta, r));
        }

        // 规范朝向 key 下该 prefab 的占格（未旋转尺寸按奇偶旋转交换）
        public static int2 Footprint(in BlueprintEntityMeta meta, int rotation)
        {
            int2 s = meta.PrefabSize;
            return ((rotation & 1) != 0) ? new int2(s.y, s.x) : s;
        }

        private static int ResolveOldRotation(int2 dir, int variation, in BlueprintEntityMeta meta)
        {
            if (meta.DirectionBased && dir.x == 0 && dir.y == 0)
                return ((variation % 4) + 4) % 4;
            return DirectionIndex(dir);
        }

        private static float2 AnchorOf(in EntitySlot slot, int rotation)
        {
            int2 anchor = AnchorFromPivot(slot.Entity.Pos, SlotFootprint(slot, rotation));
            return new float2(anchor.x, anchor.y);
        }

        // 实体的实际占格：墙饰用保存时的 SizeCommand（不随墙侧交换），
        // 其它实体用 prefab 尺寸按方向交换后的占格。
        private static int2 SlotFootprint(in EntitySlot slot, int rotation)
        {
            if (slot.Meta.Wall)
                return new int2(math.max(1, slot.Size.X), math.max(1, slot.Size.Y));
            return Footprint(slot.Meta, rotation);
        }

        // 和 tile 完全相同的“格子 -> 变换后格子”换算（墙饰的墙格锚点用）。
        private static int2 TransformCell(int2 cell, int minX, int minY, int width, int height,
            int rotation, bool flipX, bool flipY)
        {
            float2 rel = new(cell.x - minX, cell.y - minY);
            float2 c0 = TransformPoint(rel, width, height, rotation, flipX, flipY);
            float2 c1 = TransformPoint(rel + 1, width, height, rotation, flipX, flipY);
            return new int2(
                (int)math.round(math.min(c0.x, c1.x)),
                (int)math.round(math.min(c0.y, c1.y)));
        }

        // ---- variation 的几何旋转（非 DirectionBasedOnVariationCD 的电路变体）----
        // 原版放置时，T/L/I/Cross 这类“非旋转选项”也是变体决定形状，按 R 循环选择；
        // 蓝图整体旋转时，必须按同样的变体语义把形状转过去，否则摆放后会错位。
        private static readonly int2[] AxisDirections =
        {
            new(0, 1), new(1, 0), new(0, -1), new(-1, 0),
        };

        // L 形电路变体代表的“缺口”两条相邻边：v0 缺 N/E，v1 缺 E/S，v2 缺 S/W，v3 缺 W/N。
        private static readonly int2[,] CornerGaps =
        {
            { new(0, 1), new(1, 0) },
            { new(1, 0), new(0, -1) },
            { new(0, -1), new(-1, 0) },
            { new(-1, 0), new(0, 1) },
        };

        public static int TransformVariation(EntityVariationKind kind, int variation,
            int rotation, bool flipX, bool flipY)
        {
            switch (kind)
            {
                case EntityVariationKind.FourWay:
                    if ((uint)variation >= 4)
                        return variation;
                    return DirectionIndex(TransformDir(AxisDirections[variation], rotation, flipX, flipY));

                case EntityVariationKind.Axis:
                    if ((uint)variation >= 2)
                        return variation;
                    // 0 = 竖直，1 = 水平；只有旋转 90°/270° 会互换，翻转不改变轴向
                    return (variation + rotation) & 1;

                case EntityVariationKind.Corner:
                    return TransformCornerVariation(variation, rotation, flipX, flipY);

                case EntityVariationKind.Cross:
                    // 三种交叉：0 = 直通（旋转/翻转都不变），1 和 2 互为 90° 旋转。
                    if ((uint)variation >= 3)
                        return variation;
                    int swap = ((rotation & 1) ^ (flipX ? 1 : 0) ^ (flipY ? 1 : 0));
                    return swap != 0 && variation != 0 ? 3 - variation : variation;

                default:
                    return variation;
            }
        }

        private static int TransformCornerVariation(int variation, int rotation, bool flipX, bool flipY)
        {
            if ((uint)variation >= 4)
                return variation;
            int2 a = TransformDir(CornerGaps[variation, 0], rotation, flipX, flipY);
            int2 b = TransformDir(CornerGaps[variation, 1], rotation, flipX, flipY);
            for (int v = 0; v < 4; v++)
            {
                int2 c = CornerGaps[v, 0];
                int2 d = CornerGaps[v, 1];
                if ((c.Equals(a) && d.Equals(b)) || (c.Equals(b) && d.Equals(a)))
                    return v;
            }
            return variation;
        }

        // 原版电路变体语义（客户端/服务端共用，避免两边规则漂移）：
        // T = 4 向、I = 2 轴向、L = 4 拐角、Cross = 3 交叉；
        // 其余 hasDirection 的电路（逻辑/脉冲/延时）variation 0..3 就是 N/E/S/W。
        public static EntityVariationKind CircuitVariationKind(int connectionMode, bool hasDirection)
        {
            switch (connectionMode)
            {
                case 2: // CircuitConnectionMode.Cross
                    return EntityVariationKind.Cross;
                case 4: // CircuitConnectionMode.T
                    return EntityVariationKind.FourWay;
                case 8: // CircuitConnectionMode.L
                    return EntityVariationKind.Corner;
                case 16: // CircuitConnectionMode.I
                    return EntityVariationKind.Axis;
                default:
                    return hasDirection ? EntityVariationKind.FourWay : EntityVariationKind.None;
            }
        }

        private static BlueprintEntityMeta FallbackMeta(in SizeCommand size, int2 dir)
        {
            // 没有数据库信息时：假设 SizeCommand 就是方向化后的占格，角偏移按 0 处理
            int r = DirectionIndex(dir);
            var prefabSize = ((r & 1) != 0)
                ? new int2(size.Y, size.X)
                : new int2(size.X, size.Y);
            return new BlueprintEntityMeta
            {
                Valid = false,
                PrefabSize = prefabSize,
                Corner = default,
                DirectionBased = false,
            };
        }
    }
}
