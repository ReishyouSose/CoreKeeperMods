using Assets.CoreFighter.Scripts.Cores;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.CoreFighter.Scripts.Systems.Infinity
{
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation | WorldSystemFilterFlags.ClientSimulation)]
    [UpdateInGroup(typeof(ConditionEffectsUpdateSystemGroup), OrderLast = true)]
    [UpdateBefore(typeof(ConditionsSystem))]
    public partial class InfinityExplosiveSystem : PugSimulationSystemBase
    {
        // 多久刷新一次条件（秒）。
        private const float RefreshSeconds = 1f;
        // 条件本身的有效期要比刷新间隔长，这样刷新的间隙里不会断档；
        // 关掉开关后最多 2 秒自然过期。
        // （ChanceToNotConsumeExplosives 在 ConditionsTable 里 isPermanent = 0，
        // duration = 0 会被当成"永不过期"，所以这里不能写 0。）
        private const float ConditionDuration = RefreshSeconds * 2f;

        private float timer;
        private uint tickRate;
        protected override void OnCreate()
        {
            tickRate = (uint)PlatformConfiguration.Instance.SessionConfiguration.SimulationTickRate;
            RequireForUpdate<ConditionsTableCD>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            if (!FighterConfig.IsEnable(FighterCategory.Explosive))
                return;
            if (timer < RefreshSeconds)
            {
                timer += World.Time.DeltaTime;
                return;
            }
            timer = 0;
            var condition = SystemAPI.GetSingleton<ConditionsTableCD>();
            var tick = GetServerTick();
            var tickRate = this.tickRate;
            Entities.ForEach((in DynamicBuffer<ConditionsBuffer> c1,
                in DynamicBuffer<SummarizedConditionsBuffer> c2) =>
            {
                EntityUtility.AddOrRefreshCondition(new ConditionData()
                {
                    conditionID = ConditionID.ChanceToNotConsumeExplosives,
                    value = 100,
                    duration = ConditionDuration
                }, c1, condition, tick, tickRate, c2);
            })
                .WithName("InfinityExplosive")
                .WithAll<PlayerGhost>()
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
    }
}
