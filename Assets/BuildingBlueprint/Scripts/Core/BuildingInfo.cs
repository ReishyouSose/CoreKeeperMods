using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Enums;
using Assets.BuildingBlueprint.Scripts.Systems;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;
using static PugDatabase;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    [Serializable]
    public class BuildingInfo
    {
        public Version Version { get; } = new(2, 0);
        [JsonIgnore]
        public int ID;
        public string Name;
        public string Description;
        public DateTime Date;
        public bool Favorite;
        [JsonIgnore]
        public string Header;
        public IReadOnlyList<PlaceCommand> Commands;
        public int2 Size;
        private List<MaterialInfo> materials;
        private List<int> variations;
        // 与 materials 对齐：true 表示该材料只做数量提示，不要求持有/消耗
        private readonly List<bool> hintOnly = new();
        // 上次统计材料时对应的 BuildingPlaceClient.InventoryVersion。
        private uint countedVersion = uint.MaxValue;
        // ---- tooltip 分页 ----
        private readonly List<int> filtered = new();
        private Comparison<int> missingFirst;
        // 注意：countedVersion 初值是 uint.MaxValue（转 int 为 -1），这里不能用 -1 当哨兵
        private int filteredVersion = int.MinValue;
        private int filteredRows;
        private bool filteredHide;
        private int filteredOut;
        private int tooltipPage;
        private int tooltipPages = 1;
        private readonly List<MaterialInfo> pageItems = new();
        private readonly List<int> pageVariations = new();

        // 列表模式下被行数上限截断的材料种类数（描述里显示 +N …）。按需现算，避免和预览窗口共用同一份数据时读到上一次的结果。
        [JsonIgnore]
        public int HiddenTooltipCount
        {
            get
            {
                var all = GetMaterails(out _);
                if (all == null)
                    return 0;
                int perPage = PerPage(TooltipRows(), all.Count);
                bool hide = BBConfig.HideMaterialWhenEnough.Value;
                if (!hide && all.Count <= perPage)
                    return 0;
                RefreshFilter(all, perPage, hide);
                return math.max(0, filtered.Count - perPage);
            }
        }
        [JsonIgnore]
        public int TooltipPage => tooltipPage;
        // 当前材料的页数（描述行比材料行先渲染，所以这里也顺手把分页算出来）。
        [JsonIgnore]
        public int TooltipPageCount
        {
            get
            {
                var all = GetMaterails(out _);
                if (all != null)
                    RefreshFilter(all, PerPage(TooltipRows(), all.Count), BBConfig.HideMaterialWhenEnough.Value);
                return tooltipPages;
            }
        }
        public class Converter : JsonConverter<BuildingInfo>
        {
            [Serializable]
            internal struct LegacySerializeEntities
            {
                public HashSet<SelectedEntity> Entities;
                public int2 Position;
                [Serializable]
                public struct SelectedEntity
                {
                    public ObjectID ObjectID;
                    public int X;
                    public int Y;
                    public int Variation;
                    public int2 Direction;
                    public PaintableColor Color;
                }
            }
            public override bool CanWrite => false;   // 写走默认逻辑，JSON 里会正常出现 Version

            public override BuildingInfo ReadJson(JsonReader reader, Type objectType,
                BuildingInfo existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                var jo = JObject.Load(reader);
                var info = new BuildingInfo
                {
                    Name = jo[nameof(Name)]?.ToString(),
                    Description = jo[nameof(Description)]?.ToString(),
                    Date = jo[nameof(Date)]?.ToObject<DateTime>(serializer) ?? default,
                    Favorite = jo[nameof(Favorite)]?.ToObject<bool>(serializer) ?? false,
                    Size = jo[nameof(Size)]?.ToObject<int2>(serializer) ?? default
                };

                // 判断 JSON 里有没有 Version：靠原始 token，不靠属性
                bool hasVersion = jo.TryGetValue(nameof(Version), out _);
                if (hasVersion)
                {
                    // 新存档：只读 Commands，旧字段忽略
                    info.Commands = jo[nameof(Commands)]?.ToObject<List<PlaceCommand>>(serializer);
                    // 过滤掉无法识别的 op（例如已删除的 Crop），避免后续 switch/放置流程拿到 None
                    if (info.Commands != null)
                    {
                        var list = new List<PlaceCommand>(info.Commands.Count);
                        for (int i = 0; i < info.Commands.Count; i++)
                        {
                            if (info.Commands[i].Op != PlaceOperator.None)
                                list.Add(info.Commands[i]);
                        }
                        info.Commands = list;
                    }
                }
                else
                {
                    // 旧存档：读旧字段，转成 Commands
                    var result = new List<IPlaceCommand>();
                    var entityInfos = jo["EntityInfos"]?.ToObject<List<LegacySerializeEntities>>(serializer);
                    var tileInfos = jo["TileInfos"]?.ToObject<List<SerializeTiles>>(serializer);

                    // Tile：先构造 TileCommand，按 GetPlaceOrder 排序，再 WriteRPC 分配 Index
                    var tiles = new List<TileCommand>();
                    foreach (var tileInfo in tileInfos)
                    {
                        var pos = tileInfo.Position;
                        foreach (var tile in tileInfo.Tiles)
                        {
                            tiles.Add(new TileCommand
                            {
                                TileCD = new TileCD { tileset = tile.tileset, tileType = tile.tileType },
                                Pos = pos,
                            });
                        }
                    }
                    tiles.Sort((a, b) => MiscHelper.GetPlaceOrder(a.TileCD.tileType).CompareTo(MiscHelper.GetPlaceOrder(b.TileCD.tileType)));

                    foreach (var payload in tiles)
                    {
                        result.Add(payload);
                    }

                    // Entity + Ex
                    foreach (var entityInfo in entityInfos)
                    {
                        var pos = entityInfo.Position;
                        foreach (var entity in entityInfo.Entities)
                        {
                            var entityPayload = new EntityCommand
                            {
                                ObjectID = entity.ObjectID,
                                Variation = entity.Variation,
                                Pos = pos,
                            };
                            result.Add(entityPayload);
                            result.Add(new SizeCommand() { X = entity.X, Y = entity.Y });
                            if (!entity.Direction.Equals(int2.zero))
                            {
                                var dirPayload = new DirectionCommand { Direction = entity.Direction };
                                result.Add(dirPayload);
                            }
                            if (entity.Color != PaintableColor.Unpainted)
                            {
                                var paintPayload = new PaintCommand { Color = entity.Color };
                                result.Add(paintPayload);
                            }
                        }
                    }
                    info.Commands = result.ConvertAll(x => x.Write());
                }

                return info;
            }

            public override void WriteJson(JsonWriter writer, BuildingInfo value, JsonSerializer serializer)
                => throw new NotImplementedException();   // CanWrite=false，不会被调用
        }

        // 需要的物品只算一次并缓存；"背包里有多少"在 BuildingPlaceClient.InventoryVersion 变化后重算
        // （背包或附近箱子一变就重算，不再按固定间隔轮询）。
        public List<MaterialInfo> GetMaterails(out List<int> variations)
        {
            var player = Manager.main.player;
            if (player == null)
            {
                // No player to count for: return what is cached, as before
                variations = this.variations;
                return materials;
            }
            if (materials == null)
            {
                variations = new();
                List<MaterialInfo> list = new();
                Dictionary<ObjectDataCD, int> requires = new();
                Dictionary<ObjectDataCD, int> hints = new();
                var ins = BuildingPlaceClient.Ins;
                bool zero;
                ObjectDataCD obj;
                foreach (var command in Commands)
                {
                    switch (command.Op)
                    {
                        case PlaceOperator.Tile:
                            var tile = command.ReadAs<TileCommand>();
                            var tileObj = ins.TileToObject(tile.TileCD, out bool notRequire);
                            zero = ins.AlwaysDropZero(tileObj.objectID, tileObj.variation);
                            obj = new()
                            {
                                objectID = tileObj.objectID,
                                variation = zero ? 0 : tileObj.variation,
                            };
                            var counts = notRequire ? hints : requires;
                            counts.TryGetValue(obj, out int value);
                            counts[obj] = ++value;
                            break;
                        case PlaceOperator.Entity:
                            var entity = command.ReadAs<EntityCommand>();
                            zero = ins.AlwaysDropZero(entity.ObjectID, entity.Variation);
                            obj = new()
                            {
                                objectID = entity.ObjectID,
                                variation = zero ? 0 : entity.Variation,
                            };
                            requires.TryGetValue(obj, out value);
                            requires[obj] = ++value;
                            break;
                        case PlaceOperator.Container:
                            var container = command.ReadAs<ContainerCommand>();
                            zero = ins.AlwaysDropZero(container.ObjectID, container.Variation);
                            obj = new()
                            {
                                objectID = container.ObjectID,
                                variation = zero ? 0 : container.Variation,
                            };
                            requires.TryGetValue(obj, out value);
                            requires[obj] = ++value;
                            break;
                    }
                }
                var all = new HashSet<ObjectDataCD>(requires.Keys);
                all.UnionWith(hints.Keys);
                hintOnly.Clear();
                foreach (var require in all)
                {
                    int stack = requires.TryGetValue(require, out int need) ? need : hints[require];
                    list.Add(new(require.objectID, stack, 0, Entity.Null, null));
                    variations.Add(require.variation);
                    hintOnly.Add(!requires.ContainsKey(require));
                }
                materials = list;
                this.variations = variations;
            }
            // 背包或附近箱子一变就重算；扫描本身由 BuildingPlaceClient 节流到 1 次/秒，
            // 且只在取材料（真正要显示）时才会触发。
            var client = BuildingPlaceClient.Ins;
            if (client != null)
            {
                client.RefreshInventoryIfDue();
                if (client.InventoryVersion != countedVersion)
                {
                    countedVersion = client.InventoryVersion;
                    var chests = client.GetNearbyChests();
                    for (int i = 0; i < materials.Count; i++)
                    {
                        var material = materials[i];
                        int variation = this.variations[i];
                        int available = client.GetExistObjectAmount(player.entity, material.objectID, variation);
                        Entity chest = Entity.Null;
                        if (chests != null)
                        {
                            for (int c = 0; c < chests.Count; c++)
                            {
                                int inChest = client.GetAmountIn(chests[c], material.objectID, variation);
                                if (inChest <= 0)
                                    continue;
                                available += inChest;
                                // 和原版一样：只标记第一只装着它的箱子
                                if (chest == Entity.Null)
                                    chest = chests[c];
                            }
                        }
                        material.amountAvailable = available;
                        if (hintOnly[i])
                            material.amountAvailable = material.amountNeeded;
                        material.nearbyChestWithMaterial = chest;
                        material.nearbyChestIcon = ChestIcon(chest);
                    }
                }
            }
            variations = this.variations;
            return materials;
        }

        private static Sprite ChestIcon(Entity chest)
        {
            if (chest == Entity.Null)
                return null;
            var world = Manager.ecs != null ? Manager.ecs.ClientWorld : null;
            if (world == null || !EntityUtility.TryGetComponentData<ObjectDataCD>(chest, world, out var data))
                return null;
            var info = PugDatabase.GetObjectInfo(data.objectID, data.variation);
            return info != null ? info.smallIcon : null;
        }

        // 材料是否够放完整份蓝图。recount=true 时强制重数一遍背包（点击放置时用），
        // 否则只在 BuildingPlaceClient.InventoryVersion 变化后才重算。
        public bool HasEnoughMaterials(bool recount = false)
        {
            var player = Manager.main.player;
            if (player == null)
                return true;
            if (recount)
            {
                // 放置前强制核对：跳过节流，按当前背包/箱子立刻重数
                BuildingPlaceClient.Ins?.RefreshInventoryIfDue(true);
                countedVersion = uint.MaxValue;
            }
            var list = GetMaterails(out _);
            if (list == null)
                return true;
            for (int i = 0; i < list.Count; i++)
            {
                var material = list[i];
                // None 代表免费放置，没有实际物品需求
                if (material.objectID is ObjectID.None)
                    continue;
                if (material.amountAvailable < material.amountNeeded)
                    return false;
            }
            return true;
        }

        private static int TooltipRows()
        {
            var tooltip = Manager.ui != null && Manager.ui.mouse != null ? Manager.ui.mouse.slotHoverTooltip : null;
            return tooltip != null && tooltip.hoverMaterials != null ? tooltip.hoverMaterials.Count : int.MaxValue;
        }

        private int MissingFirst(int a, int b)
        {
            bool missingA = materials[a].amountAvailable < materials[a].amountNeeded;
            bool missingB = materials[b].amountAvailable < materials[b].amountNeeded;
            return missingA == missingB ? a.CompareTo(b) : (missingA ? -1 : 1);
        }

        // 翻页（只有预览窗口用）；返回是否真的换了页。
        public bool ScrollTooltipPage(int delta)
        {
            var all = GetMaterails(out _);
            if (all == null)
                return false;
            RefreshFilter(all, PerPage(TooltipRows(), all.Count), BBConfig.HideMaterialWhenEnough.Value);
            if (tooltipPages <= 1)
                return false;
            int page = math.clamp(tooltipPage + delta, 0, tooltipPages - 1);
            if (page == tooltipPage)
                return false;
            tooltipPage = page;
            return true;
        }

        // 预览窗口的分页提示：分页进度 + 因"已够"被隐藏的种类数，例如 2/3 +5。
        // 只有一页且没有隐藏时返回 null。
        public string TooltipPageLabel()
        {
            var all = GetMaterails(out _);
            if (all == null)
                return null;
            RefreshFilter(all, PerPage(TooltipRows(), all.Count), BBConfig.HideMaterialWhenEnough.Value);
            int hidden = filteredOut;
            if (tooltipPages <= 1 && hidden <= 0)
                return null;
            string page = tooltipPages > 1 ? $"{tooltipPage + 1}/{tooltipPages}" : null;
            if (hidden <= 0)
                return page;
            return page == null ? $"+{hidden}" : $"{page} +{hidden}";
        }

        // 一屏/一页能放几行（tooltip 行数上限）。
        private static int PerPage(int rows, int count)
            => rows == int.MaxValue ? math.max(1, count) : math.max(1, rows);

        // 按 (库存版本, 行数, 是否隐藏已够) 缓存过滤+排序结果，只有输入变了才重排。
        private void RefreshFilter(List<MaterialInfo> all, int perPage, bool hide)
        {
            int version = (int)countedVersion;
            if (filteredVersion == version && filteredRows == perPage && filteredHide == hide)
                return;
            filteredVersion = version;
            filteredRows = perPage;
            filteredHide = hide;
            filtered.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                if (hide && !hintOnly[i] && all[i].amountAvailable >= all[i].amountNeeded)
                    continue;
                filtered.Add(i);
            }
            filteredOut = all.Count - filtered.Count;
            missingFirst ??= MissingFirst;
            filtered.Sort(missingFirst);
            tooltipPages = math.max(1, (filtered.Count + perPage - 1) / perPage);
            tooltipPage = math.clamp(tooltipPage, 0, tooltipPages - 1);
        }

        // 原版 tooltip 的行数固定（SlotHoverTooltip.hoverMaterials），超了会每帧报错并丢行。
        // 先按"缺的在前"排序；HideMaterialWhenEnough=true 时数量够的材料整条不显示。
        // paging = true ：返回当前页（预览窗口，滚轮翻页）
        // paging = false：只返回前 perPage 条（列表里用），被截断的数量见 HiddenTooltipCount
        public List<MaterialInfo> GetTooltipMaterials(out List<int> variations, bool paging)
        {
            var all = GetMaterails(out variations);
            if (all == null)
                return all;
            int rows = TooltipRows();
            bool hide = BBConfig.HideMaterialWhenEnough.Value;
            int perPage = PerPage(rows, all.Count);
            // 全部放得下：原样返回，不排序不分页
            if (!hide && all.Count <= perPage)
            {
                tooltipPages = 1;
                tooltipPage = 0;
                return all;
            }
            RefreshFilter(all, perPage, hide);
            int start;
            if (paging)
            {
                tooltipPage = math.clamp(tooltipPage, 0, tooltipPages - 1);
                start = tooltipPage * perPage;
            }
            else
            {
                tooltipPages = math.max(1, (filtered.Count + perPage - 1) / perPage);
                tooltipPage = 0;
                start = 0;
            }
            pageItems.Clear();
            pageVariations.Clear();
            for (int k = start; k < filtered.Count && k < start + perPage; k++)
            {
                int index = filtered[k];
                pageItems.Add(all[index]);
                pageVariations.Add(this.variations[index]);
            }
            variations = pageVariations;
            return pageItems;
        }
    }
}
