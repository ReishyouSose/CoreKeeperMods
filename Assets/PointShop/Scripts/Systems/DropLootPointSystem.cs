using Assets.PointShop.Scripts.Core;
using Pug.UnityExtensions;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Transforms;

namespace Assets.PointShop.Scripts.Systems
{
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    [UpdateAfter(typeof(DropLootSystem))]
    public partial class DropLootPointSystem : PugSimulationSystemBase
    {
        private ComponentLookup<BossCD> bossLookup;
        private ComponentLookup<EnemyCD> enemyLookup;
        private ComponentLookup<CattleCD> cattleLookup;
        private ComponentLookup<MineableCD> mineableLookup;
        private ComponentLookup<DiggableCD> diggableLookup;
        private ComponentLookup<DropsLootFromLootTableCD> lootLookup;
        private ComponentLookup<PointsGrantedCD> grantedLookup;
        private ComponentLookup<GainPointCD> zoneLookup;
        private ComponentLookup<LocalTransform> transformLookup;
        private ComponentLookup<CanBeDiscoveredCD> discoverableLookup;
        private ComponentLookup<HasBeenDiscoveredCD> discoveredLookup;
        private ComponentLookup<IsBeingTransformedCD> transformedLookup;
        private BufferLookup<ContainedObjectsBuffer> inventoryLookup;
        private BufferLookup<AttackerTrackBuffer> attackerLookup;
        private NativeHashSet<int> bans;
        private NativeHashSet<int2> walls;
        private readonly FixedString64Bytes byTileLookup = ZoneLookup.ByTileLookup;
        private TileAccessor tileAccessor;
        private TickTimer timer;
        private uint tickRate;
        protected override void OnCreate()
        {
            bossLookup = SystemAPI.GetComponentLookup<BossCD>(true);
            enemyLookup = SystemAPI.GetComponentLookup<EnemyCD>(true);
            cattleLookup = SystemAPI.GetComponentLookup<CattleCD>(true);
            mineableLookup = SystemAPI.GetComponentLookup<MineableCD>(true);
            diggableLookup = SystemAPI.GetComponentLookup<DiggableCD>(true);
            lootLookup = SystemAPI.GetComponentLookup<DropsLootFromLootTableCD>(true);
            grantedLookup = SystemAPI.GetComponentLookup<PointsGrantedCD>(true);
            zoneLookup = SystemAPI.GetComponentLookup<GainPointCD>(true);
            transformLookup = SystemAPI.GetComponentLookup<LocalTransform>(true);
            discoverableLookup = SystemAPI.GetComponentLookup<CanBeDiscoveredCD>(true);
            discoveredLookup = SystemAPI.GetComponentLookup<HasBeenDiscoveredCD>(true);
            transformedLookup = SystemAPI.GetComponentLookup<IsBeingTransformedCD>(true);
            inventoryLookup = SystemAPI.GetBufferLookup<ContainedObjectsBuffer>(true);
            attackerLookup = SystemAPI.GetBufferLookup<AttackerTrackBuffer>(true);
            RequireForUpdate<GainPointBuffer>();
            RequireForUpdate<NetworkTime>();
            RequireForUpdate<SubMapRegistry>();
            bans = PointShopManager.GetCraftables();
            walls = new(512, Allocator.Persistent);
            tickRate = (uint)PlatformConfiguration.Instance.SessionConfiguration.SimulationTickRate;
            timer = new(10, tickRate);
            base.OnCreate();
        }
        protected override void OnStartRunning()
        {
            tileAccessor = CreateTileAccessor();
            base.OnStartRunning();
        }
        protected override void OnUpdate()
        {
            if (!SystemAPI.TryGetSingleton<NetworkTime>(out var networkTime) || !networkTime.IsFirstTimeFullyPredictingTick)
                return;
            if (!SystemAPI.TryGetSingletonBuffer<GainPointBuffer>(out var gainBuffer))
                return;
            var ecb = CreateCommandBuffer();
            var bossLookup = this.bossLookup;
            var enemyLookup = this.enemyLookup;
            var cattleLookup = this.cattleLookup;
            var mineableLookup = this.mineableLookup;
            var diggableLookup = this.diggableLookup;
            var lootLookup = this.lootLookup;
            var grantedLookup = this.grantedLookup;
            var discoverableLookup = this.discoverableLookup;
            var discoveredLookup = this.discoveredLookup;
            var transformedLookup = this.transformedLookup;
            var inventoryLookup = this.inventoryLookup;
            var zoneLookup = this.zoneLookup;
            var transformLookup = this.transformLookup;
            var byTileLookup = this.byTileLookup;
            var attackerLookup = this.attackerLookup;
            var tileAccessor = this.tileAccessor;
            tileAccessor.Update(this);
            var walls = this.walls;
            var bans = this.bans;
            var serverTick = networkTime.ServerTick;
            var tickRate = this.tickRate;
            var timer = this.timer;
            Entities.ForEach((Entity entity, in ObjectDataCD objData, in GainPointCD gain, in KilledByPlayerCD killed) =>
            {
                ecb.AddComponent<PointsGrantedCD>(entity);
                if (bans.Contains((int)objData.objectID))
                    return;
                var zone = gain.Zone;
                if (lootLookup.TryGetComponent(entity, out var loot) && ZoneLookup.TryFromLootTable(loot.lootTableID, out var lootZone))
                    zone = lootZone;
                else if (zone == byTileLookup && transformLookup.TryGetComponent(entity, out var trans))
                {
                    if (!ZoneLookup.TryResolveGround(tileAccessor, trans.Position, out zone))
                        return;
                }
                if (gain.Way == ObtainWay.Chest)
                {
                    if (!discoverableLookup.HasComponent(entity) || discoveredLookup.HasComponent(entity))
                        return;
                }
                if (gain.Way == ObtainWay.Wall)
                {
                    // 账本兜底：一个格子一辈子只给一次墙体分（放墙拆墙、蓝图重建都算同一格）
                    if (!transformLookup.TryGetComponent(entity, out var wallTrans))
                        return;
                    int2 cell = wallTrans.Position.RoundToInt2();
                    if (!walls.Add(cell))
                        return;
                }
                if (attackerLookup.TryGetBuffer(entity, out var attackers))
                {
                    foreach (var attacker in attackers)
                    {
                        timer.Start(attacker.AttackTick);
                        if (timer.IsTimerElapsed(serverTick))
                            continue;
                        gainBuffer.Add(new()
                        {
                            Player = attacker.Player,
                            Way = gain.Way,
                            Zone = zone,
                        });
                    }
                }
                else
                {
                    gainBuffer.Add(new()
                    {
                        Player = killed.playerEntity,
                        Way = gain.Way,
                        Zone = zone,
                    });
                }
            })
                .WithName("DropLootPointSystem")
                .WithBurst()
                .WithNone<PointsGrantedCD>()
                .Schedule();
            base.OnUpdate();
        }
    }
}
