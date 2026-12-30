using Assets.PointShop.Scripts.Core;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Systems
{
    // 接收客户端账号存档同步 RPC，把积分写到该连接对应的玩家实体
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class PointSyncServerSystem : PugSimulationSystemBase
    {
        private BufferLookup<PointCurrencyBuffer> pointLookup;

        protected override void OnCreate()
        {
            pointLookup = SystemAPI.GetBufferLookup<PointCurrencyBuffer>();
            base.OnCreate();
        }

        protected override void OnUpdate()
        {
            var pointLookup = this.pointLookup;
            pointLookup.Update(this);
            var ecb = CreateCommandBuffer();
            Entities.ForEach((Entity e, in PointCurrencySyncRPC point) =>
            {
                ecb.DestroyEntity(e);
                if (!pointLookup.TryGetBuffer(point.Player, out var points))
                    return;
                for (int i = 0; i < points.Length; i++)
                {
                    if (points[i].Zone != point.Zone)
                        continue;
                    points[i] = new()
                    {
                        Zone = point.Zone,
                        Explore = point.Explore,
                        Chest = point.Chest,
                        Enemy = point.Enemy,
                        Boss = point.Boss,
                    };
                    break;
                }
            })
                .WithName("ReceivePoint")
                .WithBurst()
                .WithAll<ReceiveRpcCommandRequest>()
                .Schedule();
            base.OnUpdate();
        }
    }
}
