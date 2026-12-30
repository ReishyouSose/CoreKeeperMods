using Assets.PointShop.Scripts.Core;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Systems
{
    [UpdateInGroup(typeof(RunSimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial class GainPointSystem : PugSimulationSystemBase
    {
        private EntityArchetype archetype;
        private BufferLookup<PointCurrencyBuffer> pointLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private uint tickRate;
        protected override void OnCreate()
        {
            pointLookup = SystemAPI.GetBufferLookup<PointCurrencyBuffer>();
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>(true);
            EntityManager.CreateSingletonBuffer<GainPointBuffer>("GainPointBuffer");
            RequireForUpdate<GainPointBuffer>();
            archetype = EntityManager.CreateArchetype(typeof(PointGainReportRPC), typeof(SendRpcCommandRequest));
            RequireForUpdate<NetworkTime>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!SystemAPI.TryGetSingletonBuffer<GainPointBuffer>(out var buffer))
                return;
            int multiplier = PointShop.PointMultiplier.Value;
            // lookup 必须每帧重新取：BufferLookup 在构造时就把 GlobalSystemVersion 复制成快照，
            // 缓存在 OnCreate 里的 lookup 写 buffer 时会把 chunk 的变更版本盖成创建时的旧版本。
            // 那样 ModBufferSerializationSystem 会认为这段 buffer 没变，直接跳过，
            // 结果存档里写进输出世界上一轮留下的旧积分。
            var archetype = this.archetype;
            var pointLookup = this.pointLookup;
            var playerLookup = this.playerLookup;
            pointLookup.Update(this);
            var ecb = CreateCommandBuffer();
            var debugMode = PointShop.DebugMode.Value;
            foreach (var gain in buffer)
            {
                var player = gain.Player;
                if (!playerLookup.TryGetComponent(player, out var playerGhost))
                    continue;
                if (!pointLookup.TryGetBuffer(gain.Player, out var currencies))
                    continue;
                var zone = gain.Zone;
                for (int i = 0; i < currencies.Length; i++)
                {
                    var currency = currencies[i];
                    if (currency.Zone != gain.Zone)
                        continue;
                    int explore = 0;
                    int chest = 0;
                    int enemy = 0;
                    int boss = 0;
                    switch (gain.Way)
                    {
                        case ObtainWay.Explore:
                            explore = 20;
                            break;
                        case ObtainWay.Chest:
                            explore = 15;
                            chest = 5;
                            break;
                        case ObtainWay.Enemy:
                            explore = 10;
                            enemy = 1;
                            break;
                        case ObtainWay.Boss:
                            explore = 20;
                            enemy = 5;
                            boss = 1;
                            break;
                        case ObtainWay.Wall:
                            explore = 1;
                            break;
                        case ObtainWay.Animal:
                            enemy = 1;
                            break;
                    }
                    currency.Explore += (uint)(explore * multiplier);
                    currency.Chest += (uint)(chest * multiplier);
                    currency.Enemy += (uint)(enemy * multiplier);
                    currency.Boss += (uint)(boss * multiplier);
                    currencies[i] = currency;
                    if (debugMode)
                    {
                        Entity e = ecb.CreateEntity(archetype);
                        ecb.SetComponent(e, new PointGainReportRPC() { Zone = zone, Way = gain.Way });
                        ecb.SetComponent(e, new SendRpcCommandRequest() { TargetConnection = playerGhost.connection });
                    }
                    break;
                }
            }
            buffer.Clear();
            base.OnUpdate();
        }
    }
}
