using Assets.BuildingBlueprint.Scripts.Core;
using Assets.BuildingBlueprint.Scripts.Enums;
using PugTilemap;
using System.Collections.Generic;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.UI
{
    public class UISelectedChecker : ButtonUIElement
    {
        public GameObject Enable;
        public GameObject Disable;
        public GameObject Invalid;
        public SpriteMask Mask;
        public UISingleSlot Slot;

        [HideInInspector]
        public bool State
        {
            get => state;
            set
            {
                state = value;
                Enable.SetActive(value);
                Disable.SetActive(!value);
            }
        }

        private bool state;
        public TileCD TileCD { get; private set; }
        // 同一个模板也用来做“单格实体检查器”：列出叠放在这一格的实体
        public bool IsEntity { get; private set; }
        public SelectedEntity Entity { get; private set; }

        private int iconBaseOrder;
        private bool iconBaseCached;

        // 模板自身的 icon order 是基础值；向上叠加序号，mask 只覆盖当前这一个 icon
        private void ApplyIconOrder(int index)
        {
            if (Slot == null || Slot.icon == null)
                return;
            if (!iconBaseCached)
            {
                // 不要读运行时可能尚未 Apply 的 SR order，直接按图标所在的语义层计算。
                // 当前 icon 模板是 WidgetIcon(90)，BaseOrder(30) + 90 = 120。
                var layer = Slot.icon.GetComponent<InGameUILayer>();
                iconBaseOrder = InGameUILayer.BaseOrder + (int)UILayerOrder.WidgetIcon;
                iconBaseCached = true;
            }

            int order = iconBaseOrder + index;
            Slot.icon.sortingOrder = order;
            Mask.frontSortingOrder = order;
            Mask.backSortingOrder = order - 1;
        }

        // 服务端增量（撤销/重做/清空）回来后同步开关；except 的物块保持 Invalid 显示，不碰
        public void RefreshState(bool value)
        {
            if (!canBeClicked)
                return;
            State = value;
        }

        public void SetEntity(SelectedEntity entity, int index, bool include)
        {
            IsEntity = true;
            Entity = entity;
            TileCD = default;
            ApplyIconOrder(index);
            State = include;
            showHoverDesc = false;
            canBeClicked = true;
            Invalid.SetActive(false);
            var info = PugDatabase.GetObjectInfo(entity.ObjectID, entity.Variation);
            Slot.Contained = new()
            {
                objectData = new ObjectDataCD
                {
                    objectID = info.objectID,
                    variation = info.variation,
                    amount = 1,
                }
            };
        }

        // 投影重算后刷新：Entity 也要换成最新的（Include 可能变了）
        public void RefreshEntity(SelectedEntity entity)
        {
            Entity = entity;
            State = entity.Include;
        }

        public override void OnLeftClicked(bool mod1, bool mod2)
        {
            // 只改本地 State 不会写回选区；必须走 InfoPanel/BoxSelector 的正式切换
            if (canBeClicked && BlueprintUI.Ins != null)
                BlueprintUI.Ins.ChangeIncludeState(this);
            base.OnLeftClicked(mod1, mod2);
        }
        public override TextAndFormatFields GetHoverTitle()
        {
            if (IsEntity)
                return default;
            return new()
            {
                text = "BuildingBlueprint_TileType/" + TileCD.tileType
            };
        }

        public override List<TextAndFormatFields> GetHoverDescription()
        {
            // 不受支持的类型：标题显示物块类型，描述说明该类型不受支持
            if (!IsEntity && !canBeClicked)
            {
                return new List<TextAndFormatFields>
                {
                    new() { text = "BuildingBlueprint_TileType/Invalid" }
                };
            }
            return base.GetHoverDescription();
        }

        public void Set(TileCD tile, int index, bool except, bool state)
        {
            IsEntity = false;
            TileCD = tile;
            TileType type = tile.tileType;
            ApplyIconOrder(index);
            State = state;
            if (except)
            {
                showHoverDesc = true;
                canBeClicked = false;
                Disable.SetActive(false);
                Invalid.SetActive(true);
            }
            else
            {
                showHoverDesc = false;
                canBeClicked = true;
                Invalid.SetActive(false);
            }
            switch (tile.tileType)
            {
                case TileType.ground:
                    type = TileType.wall;
                    break;
                case TileType.roofHole:
                    Slot.Contained = new()
                    {
                        objectData = new()
                        {
                            objectID = ObjectID.RoofingTool,
                            amount = 200,
                            variation = 0
                        }
                    };
                    return;
                case TileType.water:
                    Slot.Contained = new()
                    {
                        objectData = new()
                        {
                            objectID = ObjectID.Bucket,
                            amount = 1,
                            variation = tile.tileset + 1
                        }
                    };
                    return;
                case TileType.dugUpGround:
                    Slot.Contained = new()
                    {
                        objectData = new()
                        {
                            objectID = ObjectID.WoodHoe,
                            amount = 50,
                            variation = 0
                        }
                    };
                    return;
            }
            if (!PugDatabase.objectDatasByTileTypeAndTileSet.TryGetValue(type, out var sets))
                return;
            if (!sets.TryGetValue(tile.tileset, out var objData))
                return;
            Slot.Contained = new()
            {
                objectData = objData
            };
        }
    }
}
