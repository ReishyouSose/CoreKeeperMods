using Assets.BuildingBlueprint.Scripts.Components;
using Pug.UnityExtensions;
using PugTilemap;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    public static class MiscHelper
    {
        public static Rect GetEntityRect(SelectedEntity entity)
        {
            var size = new int2(entity.X, entity.Y);
            var origin = entity.Position.ToFloat2() - CenterAnchor(size);
            return new Rect(origin, size.ToVec2Int());
        }

        // 实体位置(枢轴) -> 占格左下角 的整数偏移。与 BlueprintTransform.AnchorFromPivot 一致：
        // 2x1 的物体只左移 0 格（占 pivot 和 pivot+1），不会出现半格。
        public static float2 CenterAnchor(int2 size) =>
            new((size.x - 1) / 2, (size.y - 1) / 2);

        // 实体占的格子范围（左下格 .. 右上格，含端点）。
        // 选择判定统一按格子算：单格实体是 1 个点，多格实体是 size 个点。
        public static void EntityCellRange(in SelectedEntity entity, out int2 min, out int2 max)
        {
            int2 size = new(math.max(1, entity.X), math.max(1, entity.Y));
            min = new(entity.Position.x - (size.x - 1) / 2, entity.Position.y - (size.y - 1) / 2);
            max = new(min.x + size.x - 1, min.y + size.y - 1);
        }

        // 点选：鼠标格是否落在这个实体占的任意一格上
        public static bool ContainsCell(in SelectedEntity entity, int2 point)
        {
            EntityCellRange(entity, out var min, out var max);
            return point.x >= min.x && point.x <= max.x
                && point.y >= min.y && point.y <= max.y;
        }

        // 框选：实体占格和框选格范围（含端点）是否重叠
        public static bool IntersectsCells(in SelectedEntity entity, int2 min, int2 max)
        {
            EntityCellRange(entity, out var emin, out var emax);
            return emin.x <= max.x && emax.x >= min.x
                && emin.y <= max.y && emax.y >= min.y;
        }

        // 扫描热路径用：corner 参数保留只为不改调用点，占格位置不再依赖 prefabCornerOffset。
        public static Rect GetEntityRect(in SelectedEntity entity, int2 corner)
        {
            var size = new int2(entity.X, entity.Y);
            var origin = entity.Position.ToFloat2() - CenterAnchor(size);
            return new Rect(origin, size.ToVec2Int());
        }

        // ---- prefabCornerOffset 缓存 ----
        // PugDatabase.GetObjectInfo 每次都是托管字典查找，而 mark 重排（玩家每走一格就要重排整个选区）
        // 和 Subtract/Intersect 会按“格子数”调用，大选区时很贵。这里按 ObjectID/variation 摊成数组。
        // 数据库增量加载会往同一个字典里加条目，所以除了引用还要比 Count。
        private static Dictionary<ObjectDataCD, ObjectInfo> cornerSource;
        private static int cornerSourceCount = -1;
        private static int2?[][] cornerTable;

        public static int2 GetCornerOffset(ObjectID id, int variation)
        {
            var source = PugDatabase.objectsByType;
            if (!ReferenceEquals(source, cornerSource) || (source != null && source.Count != cornerSourceCount))
                BuildCornerTable(source);
            var table = cornerTable;
            int index = (int)id;
            if (table != null && (uint)index < (uint)table.Length)
            {
                var row = table[index];
                if (row != null)
                {
                    if ((uint)variation < (uint)row.Length && row[variation].HasValue)
                        return row[variation].Value;
                    // 和 PugDatabase.TryGetObjectInfo 一致：找不到就回退 variation 0
                    if (row.Length > 0 && row[0].HasValue)
                        return row[0].Value;
                }
            }
            var info = PugDatabase.GetObjectInfo(id, variation);
            return info != null ? info.prefabCornerOffset.ToInt2() : default;
        }

        private static void BuildCornerTable(Dictionary<ObjectDataCD, ObjectInfo> source)
        {
            cornerSource = source;
            cornerSourceCount = source?.Count ?? -1;
            cornerTable = null;
            if (source == null || source.Count == 0)
                return;
            int maxId = 0;
            foreach (var pair in source)
                maxId = math.max(maxId, (int)pair.Key.objectID);
            var table = new int2?[maxId + 1][];
            foreach (var pair in source)
            {
                int id = (int)pair.Key.objectID;
                int variation = pair.Key.variation;
                if (id < 0 || variation < 0)
                    continue;
                var row = table[id];
                if (row == null)
                    row = new int2?[math.max(variation + 1, 4)];
                else if (row.Length <= variation)
                    System.Array.Resize(ref row, math.max(variation + 1, row.Length * 2));
                row[variation] = pair.Value.prefabCornerOffset.ToInt2();
                table[id] = row;
            }
            cornerTable = table;
        }

        // 只要有重叠（含边界相接）就算命中：实体/物块统一用“进入框内即选中”
        public static bool Intersects(this Rect self, Rect other)
        {
            return self.xMin <= other.xMax &&
                   self.xMax >= other.xMin &&
                   self.yMin <= other.yMax &&
                   self.yMax >= other.yMin;
        }
        public static ObjectDataCD TileToObject(TileCD tile, in TileWithTilesetToObjectDataMapCD tileSetMap, out bool notRequire)
        {
            notRequire = false;
            TileType type = tile.tileType;
            switch (tile.tileType)
            {
                case TileType.ground:
                    type = TileType.wall;
                    break;
                case TileType.roofHole:
                    notRequire = true;
                    return new()
                    {
                        objectID = ObjectID.RoofingTool,
                        variation = 0
                    };
                case TileType.water:
                    notRequire = true;
                    return new()
                    {
                        objectID = ObjectID.Bucket,
                        variation = tile.tileset + 1
                    };
                case TileType.dugUpGround:
                    notRequire = true;
                    return new()
                    {
                        objectID = ObjectID.WoodHoe
                    };
            }
            return PugDatabase.TryGetTileItemInfo(type, (Tileset)tile.tileset, tileSetMap);
        }
        public static int GetPlaceOrder(TileType tileType)
        {
            return tileType switch
            {
                TileType.pit or TileType.water or TileType.ground => 0,
                TileType.dugUpGround or TileType.smallGrass or TileType.floorCrack or TileType.bridge => 1,
                TileType.wallGrass or TileType.wallCrack or TileType.ore or TileType.ancientCrystal => 3,
                _ => 2,
            };
        }
    }
}
