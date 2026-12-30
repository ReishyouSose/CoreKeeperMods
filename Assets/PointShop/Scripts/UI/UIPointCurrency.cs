using Assets.PointShop.Scripts.Core;
using Assets.PointShop.Scripts.Systems;
using PugMod;
using System.Collections.Generic;
using Unity.Entities;
using UnityEngine;

namespace Assets.PointShop.Scripts.UI
{
    public class UIPointCurrency : ButtonUIElement
    {
        public ObtainWay Way;
        private uint oldValue;
        private int require;
        private int count;
        private ContainedObjectsBuffer objectBuffer;
        private void Start()
        {
            PointShopServer.GetExchangePrice(Way, out require, out count);
            objectBuffer = new()
            {
                objectData = new()
                {
                    objectID = API.Authoring.GetObjectID($"PointShop_{Way}Point"),
                    amount = count
                }
            };

        }
        public void UpdateCurrency(uint value)
        {
            if (value == oldValue)
                return;
            oldValue = value;
            text.Render(value.ToString(), false, true);
        }

        public override ContainedObjectsBuffer GetContainedObject() => objectBuffer;
        public override TextAndFormatFields GetHoverTitle()
        {
            return new()
            {
                text = $"Items/PointShop_{Way}Point",
                color = Color.yellow,
            };
        }
        public override List<TextAndFormatFields> GetHoverDescription()
        {
            if (require <= 0 || count <= 0)
                return null;
            return new()
            {
                new()
                {
                    text = $"Items/PointShop_{Way}PointDesc",
                    color = Color.white
                },
                new TextAndFormatFields()
                {
                    text = $"PointShop/ExchangeCoinDesc",
                    formatFields = new string[] { require.ToString(), count.ToString() },
                    dontLocalizeFormatFields = true,
                    color = Color.cyan
                },
            };
        }
        public override bool ShowRequiredMaterialsAmountNumberColor() => true;
        public override List<PugDatabase.MaterialInfo> GetRequiredMaterials(bool isRepairing, bool isReinforcing)
        {
            return new()
            {
                new PugDatabase.MaterialInfo(objectBuffer.objectID, require, (int)oldValue, Entity.Null, null)
            };
        }
        public void ExchangeCoin()
        {
            PointShopServer.GetExchangePrice(Way, out int require, out int count);
            var player = Manager.main.player;
            if (player.inputModule.IsButtonCurrentlyDown(PlayerInput.InputType.PICK_UP_10))
            {
                require *= 10;
                count *= 10;
            }
            if (require <= 0 || count <= 0)
                return;

            var shop = PointShopUI.Ins;
            if (player == null || shop == null)
                return;

            var zone = shop.CurrentZoneName;
            if (string.IsNullOrEmpty(zone))
                return;

            // 客户端先确认当前区域有足够积分，避免点了没反应
            var buffer = player.world.EntityManager.GetBuffer<PointCurrencyBuffer>(player.entity);
            foreach (var currency in buffer)
            {
                if (currency.Zone != zone)
                    continue;
                uint have = Way switch
                {
                    ObtainWay.Explore => currency.Explore,
                    ObtainWay.Chest => currency.Chest,
                    ObtainWay.Enemy => currency.Enemy,
                    ObtainWay.Boss => currency.Boss,
                    _ => 0
                };
                if (have < require)
                    return;
                break;
            }

            // 复用购买 RPC：服务端扣 require 点，生成 count 个积分币
            PointShopClient.TryBuyItem(player.entity, new ObjectData { objectID = PointShop.Coin, amount = count }, Way, require, false, zone);
        }
    }
}
