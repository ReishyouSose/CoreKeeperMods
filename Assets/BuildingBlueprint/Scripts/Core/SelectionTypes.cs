using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Enums;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 服务端权威选择里的一个实体：身份 + 操作时的完整数据快照。
    // 命令组（PlaceCommand）不在选择阶段生成，保存时才由快照构建。
    public sealed class EntityGroup
    {
        public SelectedEntity Entity;
    }

    // 一次选择变化（服务端历史用）。
    public sealed class SelectionChange
    {
        // 这一步变化属于哪个目标层：撤销/重做后要切回这一层，否则玩家在当前层看不到变化
        public SelectionLayer Layer;
        // 这一步实际影响了哪几层（两层可以同时为 true）
        public bool HasEntities;
        public bool HasTiles;
        public bool ResetEntities;
        public bool ResetTiles;
        public readonly List<EntityGroup> AddedEntities = new();
        public readonly List<EntityGroup> RemovedEntities = new();
        public readonly List<SelectedTiles> AddedTiles = new();
        public readonly List<SelectedTiles> RemovedTiles = new();

        public bool IsEmpty => !ResetEntities && !ResetTiles && AddedEntities.Count == 0 &&
            RemovedEntities.Count == 0 && AddedTiles.Count == 0 && RemovedTiles.Count == 0;
    }

    public sealed class PlayerSelection
    {
        public const int MaxHistory = 32;

        public readonly Dictionary<SelectedEntity, EntityGroup> Entities = new();
        public readonly Dictionary<int2, SelectedTiles> Tiles = new();
        public readonly List<SelectionChange> Undo = new();
        public readonly List<SelectionChange> Redo = new();
        // 显示快照的修订号：每个操作的回包 +1，客户端用它判断增量是否连续
        public int Revision;
    }

    // 服务端 -> 客户端的显示增量：只含 mark / 检查面板需要的基础字段，不含命令
    public sealed class SelectionDisplayDelta
    {
        public bool ResetAll;
        public bool ResetEntities;
        public bool ResetTiles;
        public readonly List<SelectedEntity> AddedEntities = new();
        public readonly List<SelectedEntity> RemovedEntities = new();
        public readonly List<SelectedTiles> AddedTiles = new();
        public readonly List<int2> RemovedTiles = new();
    }

    public static class SelectionOps
    {
        public static EntityGroup BuildGroup(in SelectedEntity entity)
        {
            var copy = entity;
            return new EntityGroup
            {
                Entity = copy,
            };
        }

        // 把一次框选/点选 op 应用到选择上，实体和物块可以同时应用。
        public static SelectionChange ApplyOp(PlayerSelection sel, bool entities, bool tiles, BoxOperator op,
            List<SelectedEntity> boxEntities, List<SelectedTiles> boxTiles)
        {
            var change = new SelectionChange { HasEntities = entities, HasTiles = tiles };
            if (entities)
                Merge(change, ApplyLayerOp(sel, SelectionLayer.Entity, op, boxEntities, boxTiles));
            if (tiles)
                Merge(change, ApplyLayerOp(sel, SelectionLayer.Tile, op, boxEntities, boxTiles));
            return change;
        }

        private static void Merge(SelectionChange target, SelectionChange source)
        {
            target.ResetEntities |= source.ResetEntities;
            target.ResetTiles |= source.ResetTiles;
            target.AddedEntities.AddRange(source.AddedEntities);
            target.RemovedEntities.AddRange(source.RemovedEntities);
            target.AddedTiles.AddRange(source.AddedTiles);
            target.RemovedTiles.AddRange(source.RemovedTiles);
        }

        // 单层版本：原来的逻辑保持不变。
        private static SelectionChange ApplyLayerOp(PlayerSelection sel, SelectionLayer layer, BoxOperator op,
            List<SelectedEntity> boxEntities, List<SelectedTiles> boxTiles)
        {
            var change = new SelectionChange
            {
                Layer = layer,
                HasEntities = layer == SelectionLayer.Entity,
                HasTiles = layer == SelectionLayer.Tile,
            };
            if (layer == SelectionLayer.Entity)
            {
                if (op == BoxOperator.New)
                {
                    // 只有真的清掉了东西才算一次变化；空选区上的 New 不记历史
                    if (sel.Entities.Count > 0)
                    {
                        change.ResetEntities = true;
                        change.RemovedEntities.AddRange(sel.Entities.Values);
                        sel.Entities.Clear();
                    }
                    op = BoxOperator.Add;
                }
                switch (op)
                {
                    case BoxOperator.Add:
                        foreach (var entity in boxEntities)
                        {
                            if (sel.Entities.ContainsKey(entity))
                                continue;
                            var group = BuildGroup(entity);
                            sel.Entities[entity] = group;
                            change.AddedEntities.Add(group);
                        }
                        break;
                    case BoxOperator.Subtract:
                        foreach (var entity in boxEntities)
                        {
                            if (!sel.Entities.TryGetValue(entity, out var group))
                                continue;
                            sel.Entities.Remove(entity);
                            change.RemovedEntities.Add(group);
                        }
                        break;
                    case BoxOperator.Intersect:
                        var keep = new HashSet<SelectedEntity>(boxEntities);
                        var drop = new List<SelectedEntity>();
                        foreach (var key in sel.Entities.Keys)
                        {
                            if (!keep.Contains(key))
                                drop.Add(key);
                        }
                        foreach (var key in drop)
                        {
                            var group = sel.Entities[key];
                            sel.Entities.Remove(key);
                            change.RemovedEntities.Add(group);
                        }
                        break;
                    case BoxOperator.Exclude:
                        // 重叠的取消选中，框内其它实体新增选中
                        foreach (var entity in boxEntities)
                        {
                            if (sel.Entities.TryGetValue(entity, out var group))
                            {
                                sel.Entities.Remove(entity);
                                change.RemovedEntities.Add(group);
                            }
                            else
                            {
                                var added = BuildGroup(entity);
                                sel.Entities[entity] = added;
                                change.AddedEntities.Add(added);
                            }
                        }
                        break;
                }
            }
            else
            {
                if (op == BoxOperator.New)
                {
                    // 只有真的清掉了东西才算一次变化；空选区上的 New 不记历史
                    if (sel.Tiles.Count > 0)
                    {
                        change.ResetTiles = true;
                        change.RemovedTiles.AddRange(CloneTiles(sel.Tiles.Values));
                        sel.Tiles.Clear();
                    }
                    op = BoxOperator.Add;
                }
                switch (op)
                {
                    case BoxOperator.Add:
                        foreach (var cell in boxTiles)
                        {
                            if (cell.Tiles == null)
                                continue;
                            if (sel.Tiles.TryGetValue(cell.Position, out var existing))
                            {
                                var before = existing.Copy();
                                existing.MergeFrom(cell);
                                var after = existing.Copy();
                                change.RemovedTiles.Add(before);
                                change.AddedTiles.Add(after);
                            }
                            else
                            {
                                var copy = cell.Copy();
                                sel.Tiles[cell.Position] = copy;
                                change.AddedTiles.Add(copy.Copy());
                            }
                        }
                        break;
                    case BoxOperator.Subtract:
                        foreach (var cell in boxTiles)
                        {
                            if (!sel.Tiles.TryGetValue(cell.Position, out var existing))
                                continue;
                            change.RemovedTiles.Add(existing.Copy());
                            sel.Tiles.Remove(cell.Position);
                        }
                        break;
                    case BoxOperator.Intersect:
                        var keepPos = new HashSet<int2>();
                        foreach (var cell in boxTiles)
                            keepPos.Add(cell.Position);
                        var dropPos = new List<int2>();
                        foreach (var pos in sel.Tiles.Keys)
                        {
                            if (!keepPos.Contains(pos))
                                dropPos.Add(pos);
                        }
                        foreach (var pos in dropPos)
                        {
                            change.RemovedTiles.Add(sel.Tiles[pos].Copy());
                            sel.Tiles.Remove(pos);
                        }
                        break;
                    case BoxOperator.Exclude:
                        // 重叠的格取消，框内其它格新增
                        foreach (var cell in boxTiles)
                        {
                            if (cell.Tiles == null)
                                continue;
                            if (sel.Tiles.TryGetValue(cell.Position, out var existing))
                            {
                                change.RemovedTiles.Add(existing.Copy());
                                sel.Tiles.Remove(cell.Position);
                            }
                            else
                            {
                                var copy = cell.Copy();
                                sel.Tiles[cell.Position] = copy;
                                change.AddedTiles.Add(copy.Copy());
                            }
                        }
                        break;
                }
            }
            return change;
        }

        // 把一次变化反向，用于 Undo
        public static SelectionChange Invert(SelectionChange change)
        {
            var inv = new SelectionChange
            {
                Layer = change.Layer,
                HasEntities = change.HasEntities,
                HasTiles = change.HasTiles,
                ResetEntities = change.ResetEntities,
                ResetTiles = change.ResetTiles,
            };
            inv.AddedEntities.AddRange(change.RemovedEntities);
            inv.RemovedEntities.AddRange(change.AddedEntities);
            inv.AddedTiles.AddRange(CloneTiles(change.RemovedTiles));
            inv.RemovedTiles.AddRange(CloneTiles(change.AddedTiles));
            return inv;
        }

        // 把变化应用到选择（Undo 传 Invert 后的，Redo 传原本的）
        public static void ApplyChange(PlayerSelection sel, SelectionChange change)
        {
            if (change.ResetEntities)
                sel.Entities.Clear();
            if (change.ResetTiles)
                sel.Tiles.Clear();
            foreach (var group in change.RemovedEntities)
                sel.Entities.Remove(group.Entity);
            foreach (var group in change.AddedEntities)
                sel.Entities[group.Entity] = group;
            foreach (var cell in change.RemovedTiles)
                sel.Tiles.Remove(cell.Position);
            foreach (var cell in change.AddedTiles)
                sel.Tiles[cell.Position] = cell.Copy();
        }

        // 变化 -> 网络增量（只发显示字段）
        public static SelectionDisplayDelta ToDisplay(SelectionChange change)
        {
            var data = new SelectionDisplayDelta
            {
                ResetEntities = change.ResetEntities,
                ResetTiles = change.ResetTiles,
            };
            foreach (var group in change.AddedEntities)
                data.AddedEntities.Add(group.Entity);
            foreach (var group in change.RemovedEntities)
                data.RemovedEntities.Add(group.Entity);
            // 增量是临时对象，直接引用 change/selection 里的格（编码只读，不修改）
            data.AddedTiles.AddRange(change.AddedTiles);
            foreach (var cell in change.RemovedTiles)
                data.RemovedTiles.Add(cell.Position);
            return data;
        }

        // 全量显示快照（重同步用）
        public static SelectionDisplayDelta FullDisplay(PlayerSelection sel)
        {
            var data = new SelectionDisplayDelta { ResetAll = true };
            foreach (var group in sel.Entities.Values)
                data.AddedEntities.Add(group.Entity);
            data.AddedTiles.AddRange(sel.Tiles.Values);
            return data;
        }

        // 客户端应用服务端显示增量
        public static void ApplyDisplay(PlayerSelection sel, SelectionDisplayDelta data)
        {
            if (data.ResetAll)
            {
                sel.Entities.Clear();
                sel.Tiles.Clear();
            }
            else
            {
                if (data.ResetEntities)
                    sel.Entities.Clear();
                if (data.ResetTiles)
                    sel.Tiles.Clear();
            }
            foreach (var entity in data.RemovedEntities)
                sel.Entities.Remove(entity);
            foreach (var pos in data.RemovedTiles)
                sel.Tiles.Remove(pos);
            foreach (var entity in data.AddedEntities)
                sel.Entities[entity] = new EntityGroup { Entity = entity };
            foreach (var cell in data.AddedTiles)
                sel.Tiles[cell.Position] = cell.Copy();
        }

        // 客户端可靠/乐观快照复制
        public static PlayerSelection CloneDisplay(PlayerSelection src)
        {
            var dst = new PlayerSelection();
            foreach (var group in src.Entities.Values)
                dst.Entities[group.Entity] = new EntityGroup { Entity = group.Entity };
            foreach (var (pos, cell) in src.Tiles)
                dst.Tiles[pos] = cell.Copy();
            dst.Revision = src.Revision;
            return dst;
        }

        public static void PushHistory(PlayerSelection sel, SelectionChange change, bool force = false)
        {
            if (change.IsEmpty && !force)
                return;
            sel.Undo.Add(change);
            if (sel.Undo.Count > PlayerSelection.MaxHistory)
                sel.Undo.RemoveAt(0);
            sel.Redo.Clear();
        }

        // 从选择生成可放置命令（坐标相对 origin）。
        // 物块：只看每格自己的 state（op 快照 + 检查器里的逐格勾选）；
        // supportedTileTypes 只用来挡住“不支持的目标类型”，与玩家的层开关无关。
        public static List<PlaceCommand> BuildCommands(PlayerSelection sel, HashSet<int> supportedTileTypes,
            out int2 origin, out int2 size)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
            // 包围盒只统计“真的会写出去”的内容：
            // - Include=false 的实体不写，不能撑大框；
            // - 一格上所有层都是 state=false / 不支持类型时，这格不会产生任何命令，也不能撑大框。
            // 否则 origin/size 会带上空白，放置时相对光标的偏移就不对了（存档里 Size 比内容大）。
            foreach (var group in sel.Entities.Values)
            {
                if (!group.Entity.Include)
                    continue;
                var p = group.Entity.Position;
                minX = Mathf.Min(minX, p.x);
                minY = Mathf.Min(minY, p.y);
                maxX = Mathf.Max(maxX, p.x);
                maxY = Mathf.Max(maxY, p.y);
            }
            foreach (var (pos, cell) in sel.Tiles)
            {
                if (!HasSavableTile(cell, supportedTileTypes))
                    continue;
                minX = Mathf.Min(minX, pos.x);
                minY = Mathf.Min(minY, pos.y);
                maxX = Mathf.Max(maxX, pos.x);
                maxY = Mathf.Max(maxY, pos.y);
            }
            if (minX == int.MaxValue)
            {
                origin = default;
                size = default;
                return new List<PlaceCommand>();
            }
            origin = new int2(minX, minY);
            size = new int2(maxX - minX, maxY - minY);

            var result = new List<PlaceCommand>();
            var tiles = new List<TileCommand>();
            foreach (var (pos, cell) in sel.Tiles)
            {
                if (cell.Tiles == null)
                    continue;
                foreach (var (tile, state) in cell.Tiles)
                {
                    if (!state || (supportedTileTypes != null && !supportedTileTypes.Contains((int)tile.tileType)))
                        continue;
                    // 空格占位层（tileset=2）不写进存档：AddTile 在非创造模式会直接丢弃它，
                    // 写进去只会白占命令/材料判定
                    if (tile.tileset == TileAccessor.DefaultTile.tileset)
                        continue;
                    tiles.Add(new TileCommand { TileCD = tile, Pos = pos - origin });
                }
            }
            tiles.Sort((a, b) => MiscHelper.GetPlaceOrder(a.TileCD.tileType)
                .CompareTo(MiscHelper.GetPlaceOrder(b.TileCD.tileType)));
            foreach (var tile in tiles)
                result.Add(tile.Write());

            foreach (var group in sel.Entities.Values)
            {
                if (!group.Entity.Include)
                    continue;
                // 命令只在保存时从“操作时快照”生成，直接写进结果列表
                EntityCommands.WriteTo(group.Entity, result, origin);
            }
            return result;
        }

        // 这一格是否有任何“会写出去”的物块层（state=true、属于支持类型、且不是空格占位层）
        private static bool HasSavableTile(in SelectedTiles cell, HashSet<int> supportedTileTypes)
        {
            if (cell.Tiles == null)
                return false;
            foreach (var (tile, state) in cell.Tiles)
            {
                if (!state)
                    continue;
                // DefaultTile 是“空格子”的占位层（tileset=2）：既不是真实物块，放置时也会被 AddTile 直接丢弃
                if (tile.tileset == TileAccessor.DefaultTile.tileset)
                    continue;
                if (supportedTileTypes != null && !supportedTileTypes.Contains((int)tile.tileType))
                    continue;
                return true;
            }
            return false;
        }

        private static List<SelectedTiles> CloneTiles(IEnumerable<SelectedTiles> cells)
        {
            var list = new List<SelectedTiles>();
            foreach (var cell in cells)
                list.Add(cell.Copy());
            return list;
        }
    }

    public static class EntityCommands
    {
        public static List<PlaceCommand> Build(in SelectedEntity entity)
        {
            var list = new List<PlaceCommand>(8);
            WriteTo(entity, list, default);
            return list;
        }

        // 直接写进调用方的列表，避免每个实体都分配一个临时 List
        public static void WriteTo(in SelectedEntity entity, List<PlaceCommand> list, int2 origin)
        {
            var entityCommand = new EntityCommand
            {
                ObjectID = entity.ObjectID,
                Variation = entity.Variation,
                Pos = entity.Position,
            }.Write();
            entityCommand.Num3 -= origin.x;
            entityCommand.Num4 -= origin.y;
            list.Add(entityCommand);
            list.Add(new SizeCommand { X = entity.X, Y = entity.Y }.Write());
            list.Add(new DirectionCommand { Direction = entity.Direction }.Write());
            if (entity.Color != PaintableColor.Unpainted)
                list.Add(new PaintCommand { Color = entity.Color }.Write());
            if (entity.FilterType == FilterType.Whitelist && entity.FilterObject != ObjectID.None)
            {
                list.Add(new ObjFilterCommand
                {
                    Type = entity.FilterType,
                    Object = entity.FilterObject,
                    Variation = entity.FilterVariation,
                }.Write());
            }
            if (entity.Containers != null)
            {
                foreach (var slot in entity.Containers)
                {
                    list.Add(new ContainerCommand
                    {
                        Index = slot.Index,
                        ObjectID = slot.ObjectID,
                        Variation = slot.Variation,
                    }.Write());
                }
            }
        }
    }
}
