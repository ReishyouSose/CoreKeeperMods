using Assets.PointShop.Scripts.Core;
using Assets.PointShop.Scripts.UI;
using Inventory;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;
using Unity.Transforms;

namespace Assets.PointShop.Scripts.Systems
{

    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class PointShopClient : PugSimulationSystemBase
    {
        private static PointShopClient ins;
        private NativeQueue<PointShopRPC> sendQueue;
        private EntityArchetype archetype;
        protected override void OnCreate()
        {
            ins = this;
            sendQueue = new NativeQueue<PointShopRPC>(Allocator.Persistent);
            archetype = EntityManager.CreateArchetype(typeof(PointShopRPC), typeof(SendRpcCommandRequest));
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            var ecb = CreateCommandBuffer();
            while (sendQueue.TryDequeue(out var rpc))
            {
                Entity e = ecb.CreateEntity(archetype);
                ecb.SetComponent(e, rpc);
            }

            base.OnUpdate();
        }
        public static void TryBuyItem(Entity player, ObjectDataCD item, ObtainWay way, int price, bool scale, string zone)
        {
            ins.sendQueue.Enqueue(new()
            {
                Player = player,
                Item = item,
                Way = way,
                Price = price,
                Scale = scale,
                Zone = zone
            });
        }
    }
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class PointShopServer : PugSimulationSystemBase
    {
        private ComponentLookup<GodModeCD> godModeLookup;
        protected override void OnCreate()
        {
            NeedDatabase();
            RequireForUpdate<KilledEnemiesBuffer>();
            RequireForUpdate<InventoryChangeBuffer>();
            godModeLookup = SystemAPI.GetComponentLookup<GodModeCD>(true);
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!SystemAPI.TryGetSingletonBuffer<InventoryChangeBuffer>(out var inv))
                return;
            if (!SystemAPI.TryGetSingletonBuffer<KilledEnemiesBuffer>(out var killeds))
                return;
            var ecb = CreateCommandBuffer();
            // 原因同 GainPointSystem：lookup 缓存在 OnCreate 会把 chunk 变更版本写成旧值，
            // 这里又要读又要写积分/背包，所以每帧重新取。
            var transLookup = SystemAPI.GetComponentLookup<LocalTransform>(true);
            var containedLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>();
            var currencyLookup = SystemAPI.GetBufferLookup<PointCurrencyBuffer>();
            var godModeLookup = this.godModeLookup;
            var database = this.database;
            var coin = PointShop.Coin;
            Entities.ForEach((Entity e, in PointShopRPC rpc, in ReceiveRpcCommandRequest receive) =>
            {
                ecb.DestroyEntity(e);
                var player = rpc.Player;
                bool usePointCoin = rpc.Way == ObtainWay.Old;
                var price = rpc.Price;
                // 只有玩家自己开了上帝模式才跳过消耗；创造世界不再等于免费
                bool godMode = godModeLookup.IsComponentEnabled(player);
                /*if (!godMode && boss != ObjectID.None)
                {
                    bool defeated = false;
                    foreach (var killed in killeds)
                    {
                        if (killed.objectData.objectID == boss)
                        {
                            defeated = true;
                            break;
                        }
                    }
                    if (!defeated)
                    {
                        SendFailure(ecb, archetype, 0, receive);
                        return;
                    }
                }*/
                var item = rpc.Item;
                var id = item.objectID;
                var variation = item.variation;
                int amount = item.amount;
                ref var info = ref PugDatabase.GetEntityObjectInfo(id, database, variation);
                if (info.isStackable && rpc.Scale)
                {
                    price *= 10;
                    amount *= 10;
                }
                if (!godMode)
                {
                    if (usePointCoin)
                    {
                        var currency = coin;
                        if (!InventoryUtility.HasObject(containedLookup, player, currency, price))
                        {
                            return;
                        }
                        inv.Add(new()
                        {
                            inventoryChangeData = Create.ConsumeObjectType(player, currency, price),
                            playerEntity = player
                        });
                    }
                    else
                    {
                        if (!currencyLookup.TryGetBuffer(player, out var currencies))
                            return;
                        bool success = false;
                        for (int i = 0; i < currencies.Length; i++)
                        {
                            var currency = currencies[i];
                            if (currency.Zone != rpc.Zone)
                                continue;
                            switch (rpc.Way)
                            {
                                case ObtainWay.Explore:
                                    if (currency.Explore >= price)
                                    {
                                        currency.Explore -= (uint)price;
                                        success = true;
                                    }
                                    break;
                                case ObtainWay.Chest:
                                    if (currency.Chest >= price)
                                    {
                                        currency.Chest -= (uint)price;
                                        success = true;
                                    }
                                    break;
                                case ObtainWay.Enemy:
                                    if (currency.Enemy >= price)
                                    {
                                        currency.Enemy -= (uint)price;
                                        success = true;
                                    }
                                    break;
                                case ObtainWay.Boss:
                                    if (currency.Boss >= price)
                                    {
                                        currency.Boss -= (uint)price;
                                        success = true;
                                    }
                                    break;
                            }
                            if (success)
                                currencies[i] = currency;
                            break;
                        }
                        if (!success)
                        {
                            return;
                        }
                    }
                }
                EntityUtility.CreateAndDropItem(id, variation, amount, transLookup[player].Position, player, database, ecb);
            })
                .WithName("PointShopUpdate")
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
        public static void GetExchangePrice(ObtainWay way, out int require, out int count)
        {
            require = way switch
            {
                ObtainWay.Explore => 5,
                ObtainWay.Chest => 1,
                ObtainWay.Enemy => 1,
                ObtainWay.Boss => 1,
                _ => 0
            };
            count = way switch
            {
                ObtainWay.Explore => 1,
                ObtainWay.Chest => 5,
                ObtainWay.Enemy => 1,
                ObtainWay.Boss => 10,
                _ => 0
            };
        }
    }
}
