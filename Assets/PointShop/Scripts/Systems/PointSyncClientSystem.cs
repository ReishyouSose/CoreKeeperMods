using Assets.PointShop.Scripts.Core;
using Unity.Entities;
using Unity.NetCode;
using UnityEngine;

namespace Assets.PointShop.Scripts.Systems
{
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class PointSyncClientSystem : PugSimulationSystemBase
    {
        internal static PointSyncClientSystem Ins { get; private set; }
        private BufferLookup<PointCurrencyBuffer> pointLookup;
        private bool send;
        private EntityArchetype archetype;
        protected override void OnCreate()
        {
            Ins = this;
            archetype = EntityManager.CreateArchetype(typeof(PointCurrencySyncRPC), typeof(SendRpcCommandRequest));
            pointLookup = SystemAPI.GetBufferLookup<PointCurrencyBuffer>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            pointLookup.Update(this);
            var player = Manager.main.player;
            if (player == null)
                return;
            if (!send)
            {
                var entity = player.entity;
                send = true;
                if (PointSave.Ins.TryGetData(out var points))
                {
                    var archetype = this.archetype;
                    var ecb = CreateCommandBuffer();
                    Debug.Log("Send points!");
                    foreach (var point in points)
                    {
                        var e = ecb.CreateEntity(archetype);
                        ecb.SetComponent(e, new PointCurrencySyncRPC()
                        {
                            Player = entity,
                            Zone = point.Zone,
                            Explore = point.Explore,
                            Chest = point.Chest,
                            Enemy = point.Enemy,
                            Boss = point.Boss,
                        });
                    }
                }
            }

            base.OnUpdate();
        }
    }
}
