using Assets.CoreEnhance.Scripts.Cores;
using CoreLib.Data.Configuration;
using Pug.UnityExtensions;
using PugTilemap;
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.NetCode;
using Unity.Physics;
using Unity.Transforms;


namespace Assets.CoreEnhance.Scripts.Systems.Misc
{
    public enum ChainTarget
    {
        OreOnly,
        WoodOnly,
        OreAndWood
    }

    // 连锁挖掘：
    // 1) 原版把矿/木打掉后，把那一格当种子丢进队列；
    // 2) 队列里的格子由 BFS 作业逐帧推进，邻居是同类资源就伤害它并入队；
    // 3) 队列空了才算结束 —— 整条矿脉会在若干帧内被完整挖穿。
    // 三个部分全部是调度出去的作业（不再占用主线程）：
    // 收种子 → 调度；Pandorium 特例 → 调度；BFS → 调度。
    // 经验结果留到下一帧开头统一结算（延迟一帧，肉眼看不出）。
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    [UpdateBefore(typeof(DropLootSystem))]
    [UpdateAfter(typeof(SetEntitiesDestroyedSystem))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ClientSimulation)]
    public partial class ChainMiningSystem : PugSimulationSystemBase
    {
        // 每 tick 最多推进多少格（每格 4 次 tile 查询），防止大矿脉卡帧。
        private const int BudgetPerTick = 256;
        // visited 的上限，超了就整体清空（防极端情况内存无限涨）。
        private const int MaxVisited = 200_000;

        public struct Pending
        {
            public int2 Pos;
            public Entity Player;
            public bool Ore;
            public bool Wood;
        }

        private NativeList<int2> offset;
        private NativeQueue<Pending> pending;
        private NativeParallelHashSet<int2> visited;
        private NativeParallelHashMap<Entity, int> exp;
        private CollisionWorld collision;
        private TileAccessor tileAccessor;
        private ComponentLookup<KilledByPlayerCD> killLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private ComponentLookup<ObjectDataCD> objLookup;
        private ComponentLookup<TileCD> tileCDLookup;
        private JobHandle bfsHandle;
        private bool bfsScheduled;
        protected override void OnCreate()
        {
            offset = new(4, Allocator.Persistent)
            {
                new(1, 0),
                new(-1, 0),
                new(0, 1),
                new(0, -1)
            };
            pending = new(Allocator.Persistent);
            visited = new(1024, Allocator.Persistent);
            exp = new(16, Allocator.Persistent);
            killLookup = SystemAPI.GetComponentLookup<KilledByPlayerCD>();
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>();
            objLookup = SystemAPI.GetComponentLookup<ObjectDataCD>();
            tileCDLookup = SystemAPI.GetComponentLookup<TileCD>();
            base.OnCreate();
        }
        protected override void OnDestroy()
        {
            // 作业还挂着就先等它结束，否则 Dispose 会撞上正在使用的容器
            if (bfsScheduled)
            {
                bfsHandle.Complete();
                bfsScheduled = false;
            }
            if (offset.IsCreated) offset.Dispose();
            if (pending.IsCreated) pending.Dispose();
            if (visited.IsCreated) visited.Dispose();
            if (exp.IsCreated) exp.Dispose();
            base.OnDestroy();
        }
        protected override void OnStartRunning()
        {
            tileAccessor = CreateTileAccessor();
            collision = GetPhysicsWorld().CollisionWorld;
            base.OnStartRunning();
        }
        protected override void OnUpdate()
        {
            // ---------------- 0. 结算上一帧的连锁作业 ----------------
            // 只有等它完成，主线程才能安全读写 pending / visited / exp
            if (bfsScheduled)
            {
                bfsHandle.Complete();
                bfsScheduled = false;
                ApplyExp();
                if (this.visited.Count() > MaxVisited)
                    this.visited.Clear();
            }

            if (!EnhanceConfig.TryGetValues(EnhanceCategory.ChainMining, out var values))
            {
                // 关掉时丢弃未完成的连锁，避免重新开启后从旧位置继续挖
                if (this.pending.Count > 0)
                    this.pending.Clear();
                if (this.visited.Count() > 0)
                    this.visited.Clear();
                base.OnUpdate();
                return;
            }
            if (!SystemAPI.TryGetSingletonBuffer<TileDamageBuffer>(out _))
            {
                base.OnUpdate();
                return;
            }
            if (!SystemAPI.TryGetSingletonBuffer<HealthChangeBuffer>(out var healthChangeBuffer))
            {
                base.OnUpdate();
                return;
            }

            tileAccessor = CreateTileAccessor();
            var offset = this.offset;
            var killLookup = this.killLookup;
            var playerLookup = this.playerLookup;
            var objLookup = this.objLookup;
            var tileCDLookup = this.tileCDLookup;
            var pending = this.pending;
            var visited = this.visited;
            var target = (values["Target"] as ConfigEntry<ChainTarget>).Value;
            bool chainOre = target != ChainTarget.WoodOnly;
            bool chainWood = target >= ChainTarget.WoodOnly;
            bool adsorption = (values["Adsorption"] as ConfigEntry<bool>).Value;
            bool needPlayer = (values["NeedPlayer"] as ConfigEntry<bool>).Value;
            var self = tileAccessor;
            var collision = this.collision;

            // ---------------- 1. 收种子 ----------------
            // 被玩家打掉的矿/木：先看实体自带的 TileCD，读不到再退回瓦片表
            Entities.ForEach((Entity e, in LocalTransform local) =>
            {
                var player = Entity.Null;
                if (killLookup.TryGetComponent(e, out var killer))
                    player = killer.playerEntity;
                if (needPlayer)
                {
                    if (player == Entity.Null)
                        return;
                    if (!playerLookup.HasComponent(player))
                        return;
                }

                var p = local.Position.RoundToInt2();
                // 被挖掉的是"瓦片型"对象时，实体自身带着 TileCD，直接读类型最准
                // （不依赖瓦片表：瓦片可能已经在本帧被移除）
                HasResource(tileCDLookup, e, out bool ore, out bool wood);
                // 兜底：老行为，看自己所在格还剩什么
                if (!ore && !wood)
                    HasResource(self, p, out ore, out wood);
                if ((!chainOre || !ore) && (!chainWood || !wood))
                    return;
                if (!visited.Add(p))
                    return;
                pending.Enqueue(new Pending
                {
                    Pos = p,
                    Player = player,
                    Ore = ore && chainOre,
                    Wood = wood && chainWood,
                });
            })
                .WithName("ChainMining_Seed")
                .WithBurst()
                .WithAll<MineableCD>()
                .WithAll<EntityDestroyedCD>()
                .WithDisabled<StartDroppingLootCD>()
                .Schedule();

            // 特例：Pandorium 是实体，用球体扫描直接整簇处理
            Entities.ForEach((Entity e, in LocalTransform local) =>
            {
                if (!SpecialOre(objLookup, e))
                    return;
                var player = Entity.Null;
                if (killLookup.TryGetComponent(e, out var killer))
                    player = killer.playerEntity;
                if (needPlayer && (player == Entity.Null || !playerLookup.HasComponent(player)))
                    return;
                var hits = new NativeList<ColliderCastHit>(Allocator.Temp);
                collision.SphereCastAll(local.Position, 1.5f, float3.zero, 0, ref hits, CollisionFilter.Default);
                for (int i = 0; i < hits.Length; i++)
                {
                    var entity = hits[i].Entity;
                    if (!SpecialOre(objLookup, entity))
                        continue;
                    healthChangeBuffer.Add(new()
                    {
                        healthChange = new()
                        {
                            entity = entity,
                            amount = -999999,
                            causedByEntity = player,
                            pullLootToPlayer = true,
                        }
                    });
                }
                hits.Dispose();
            })
                .WithName("ChainMining_SpecialOre")
                .WithBurst()
                .WithAll<MineableCD>()
                .WithAll<EntityDestroyedCD>()
                .WithDisabled<StartDroppingLootCD>()
                .Schedule();

            // ---------------- 2. 逐帧推进整条矿脉（作业） ----------------
            // visited 不清空：一条矿脉可能要跨几十帧挖完，中途清掉会让"已经挖掉的格子"
            // 再次被当成邻居去补一次伤害（重复掉落）。只在上限处整体丢弃。
            var bfs = new ChainBfsJob
            {
                Pending = pending,
                Visited = visited,
                Exp = exp,
                Offset = offset,
                TileAccessor = self,
                TileDamageLookup = SystemAPI.GetBufferLookup<TileDamageBuffer>(),
                TileDamageEntity = SystemAPI.GetSingletonEntity<TileDamageBuffer>(),
                Adsorption = adsorption,
                Budget = BudgetPerTick,
            };
            bfsHandle = bfs.Schedule(Dependency);
            Dependency = bfsHandle;
            bfsScheduled = true;
            base.OnUpdate();
        }

        // 把上一帧 BFS 作业累计的采矿经验发出去（主线程，一次一个玩家）。
        private void ApplyExp()
        {
            if (exp.Count() == 0)
                return;
            if (!EnhanceConfig.TryGetValues(EnhanceCategory.ChainMining, out var values)
                || values["GiveExp"] is not ConfigEntry<bool> giveExp || !giveExp.Value)
            {
                exp.Clear();
                return;
            }
            var ecb = CreateCommandBuffer();
            foreach (var pair in exp)
            {
                var skill = ecb.CreateEntity();
                ecb.AddComponent(skill, new AddSkillValueCD
                {
                    amount = pair.Value,
                    skillID = SkillID.Mining,
                    entity = pair.Key
                });
            }
            exp.Clear();
            // 这次 ECB 命令要等本系统的作业句柄，交给基类登记
            base.OnUpdate();
        }

        // BFS 主体：出队若干格，检查 4 邻，邻居是同类资源就加一条瓦片伤害并入队。
        [BurstCompile]
        private struct ChainBfsJob : IJob
        {
            public NativeQueue<Pending> Pending;
            public NativeParallelHashSet<int2> Visited;
            public NativeParallelHashMap<Entity, int> Exp;
            public NativeList<int2> Offset;
            public TileAccessor TileAccessor;
            public BufferLookup<TileDamageBuffer> TileDamageLookup;
            public Entity TileDamageEntity;
            public bool Adsorption;
            public int Budget;

            public void Execute()
            {
                var tileDamageBuffer = TileDamageLookup[TileDamageEntity];
                int budget = Budget;
                while (budget-- > 0 && Pending.TryDequeue(out var item))
                {
                    for (int i = 0; i < Offset.Length; i++)
                    {
                        var next = item.Pos + Offset[i];
                        if (Visited.Contains(next))
                            continue;
                        HasResource(TileAccessor, next, out bool isOre, out bool isWood);
                        if (!((item.Ore && isOre) || (item.Wood && isWood)))
                            continue;
                        if (!Visited.Add(next))
                            continue;
                        tileDamageBuffer.Add(new()
                        {
                            pullAnyLootToPlayer = Adsorption,
                            causedByEntity = item.Player,
                            damage = 999999,
                            canHitLowColliders = isWood,
                            dontHitGroundSlime = true,
                            position = next
                        });
                        // 继续链下去：邻居入队，下一帧（或本帧预算内）继续扩散
                        Pending.Enqueue(new Pending
                        {
                            Pos = next,
                            Player = item.Player,
                            Ore = item.Ore,
                            Wood = item.Wood,
                        });
                        if (item.Player != Entity.Null)
                        {
                            Exp.TryGetValue(item.Player, out int count);
                            Exp[item.Player] = count + 1;
                        }
                    }
                }
            }
        }

        // TileAccessor.Get 每次都会 new 一个 NativeArray，连锁时每格要查 4 次，开销很实在。
        // HasType 是纯指针遍历、零分配，语义和 TryGetResource 一致（同一格任意层有该类型即算）。
        public static bool HasResource(in TileAccessor accessor, int2 pos, out bool ore, out bool wood)
        {
            ore = accessor.HasType(pos, TileType.ore) || accessor.HasType(pos, TileType.ancientCrystal);
            wood = accessor.HasType(pos, TileType.bigRoot);
            return ore || wood;
        }

        // 从被破坏的实体自身读 TileCD，判断它原来是哪种资源。
        public static bool HasResource(in ComponentLookup<TileCD> lookup, Entity e, out bool ore, out bool wood)
        {
            ore = wood = false;
            if (!lookup.TryGetComponent(e, out var tileCD))
                return false;
            switch (tileCD.tileType)
            {
                case TileType.ore:
                case TileType.ancientCrystal:
                    ore = true;
                    return true;
                case TileType.bigRoot:
                    wood = true;
                    return true;
                default:
                    return false;
            }
        }

        public static bool SpecialOre(ComponentLookup<ObjectDataCD> objLookup, Entity e) =>
            objLookup.TryGetComponent(e, out var objData)
            && objData.objectID is ObjectID.PandoriumCrystal or ObjectID.SmallPandoriumCrystal;
    }
}
