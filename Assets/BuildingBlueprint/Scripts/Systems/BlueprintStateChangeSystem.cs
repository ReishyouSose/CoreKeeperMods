using Assets.BuildingBlueprint.Scripts.Components;
using Assets.BuildingBlueprint.Scripts.Enums;
using CoreLib.Util.Extension;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;
using UnityEngine;

namespace Assets.BuildingBlueprint.Scripts.Systems
{

    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ClientSimulation)]
    public partial class BlueprintStateChangeClient : PugSimulationSystemBase
    {
        private static BlueprintStateChangeClient ins;
        private EntityArchetype archetype;
        private NativeQueue<BlueprintStateChangeRpc> queue;
        protected override void OnCreate()
        {
            ins = this;
            queue = new(Allocator.Persistent);
            archetype = EntityManager.CreateArchetype(typeof(BlueprintStateChangeRpc), typeof(SendRpcCommandRequest));
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            var ecb = CreateCommandBuffer();
            while (queue.TryDequeue(out var rpc))
            {
                var e = ecb.CreateEntity(archetype);
                ecb.SetComponent(e, rpc);
            }
            base.OnUpdate();
        }
        protected override void OnDestroy()
        {
            if (queue.IsCreated)
                queue.Dispose();
            if (ins == this)
                ins = null;
            base.OnDestroy();
        }
        public static void SwitchState(BlueprintUIAction action, int value)
        {
            // world 重建后 UI 是常驻的，可能还会调用到这里；旧实例的 queue 已释放
            if (ins == null || !ins.queue.IsCreated)
                return;
            if (Manager.main.player)
                ins.queue.Enqueue(new()
                {
                    Action = action,
                    Value = value,
                    Player = Manager.main.player.entity,
                });
        }
    }
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial class BlueprintStateChangeServer : PugSimulationSystemBase
    {
        private BufferLookup<TileTargetStateBuffer> tileTargetLookup;
        private BufferLookup<EntityTargetStateBuffer> entityTargetLookup;
        private ComponentLookup<SelectionOptionCD> optionLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        protected override void OnCreate()
        {
            tileTargetLookup = SystemAPI.GetBufferLookup<TileTargetStateBuffer>();
            entityTargetLookup = SystemAPI.GetBufferLookup<EntityTargetStateBuffer>();
            optionLookup = SystemAPI.GetComponentLookup<SelectionOptionCD>();
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>(true);
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            var ecb = CreateCommandBuffer();
            var tileTargetLookup = this.tileTargetLookup;
            var entityTargetLookup = this.entityTargetLookup;
            var optionLookup = this.optionLookup;
            var playerLookup = this.playerLookup;
            Entities.ForEach((Entity e, in BlueprintStateChangeRpc rpc, in ReceiveRpcCommandRequest req) =>
            {
                ecb.DestroyEntity(e);
                var player = rpc.Player;
                // 只接受玩家本人（按连接校验）发来的状态修改，且确认真的挂了选择组件
                if (!playerLookup.TryGetComponent(player, out var ghost) || ghost.connection != req.SourceConnection)
                    return;
                if (!optionLookup.HasComponent(player))
                    return;
                ref var option = ref optionLookup.GetRefRW(player).ValueRW;
                int value = rpc.Value;
                switch (rpc.Action)
                {
                    case BlueprintUIAction.SwitchUIState:
                        option.Open = value != 0;
                        break;
                    case BlueprintUIAction.Layer:
                        option.Layer = (SelectionLayer)value;
                        break;
                    case BlueprintUIAction.EntityEnabled:
                        option.EntityEnabled = value != 0;
                        option.Layer = option.EntityEnabled && !option.TileEnabled
                            ? SelectionLayer.Entity : SelectionLayer.Tile;
                        break;
                    case BlueprintUIAction.TileEnabled:
                        option.TileEnabled = value != 0;
                        option.Layer = option.EntityEnabled && !option.TileEnabled
                            ? SelectionLayer.Entity : SelectionLayer.Tile;
                        break;
                    case BlueprintUIAction.EntityTarget:
                        if (entityTargetLookup.TryGetBuffer(player, out var entityTargets))
                        {
                            if (value >= 0 && value < entityTargets.Length)
                                entityTargets[value] = new() { State = !entityTargets[value].State };
                            else
                            {
                                bool? state = value switch
                                {
                                    -1 => true,
                                    -2 => false,
                                    _ => null
                                };
                                for (int i = 0; i < entityTargets.Length; i++)
                                    entityTargets[i] = new() { State = state ?? !entityTargets[i].State };
                            }
                        }
                        break;
                    case BlueprintUIAction.Operator:
                        option.Operator = Mathf.Clamp(value, 0, (int)SelectionOperator.BoxExclude);
                        break;
                    case BlueprintUIAction.TileTarget:
                        if (tileTargetLookup.TryGetBuffer(player, out var targets))
                        {
                            if (value >= 0)
                                targets[value] = new() { State = !targets[value].State };
                            else
                            {
                                bool? state = value switch
                                {
                                    -1 => true,
                                    -2 => false,
                                    _ => null
                                };
                                for (int i = 0; i < targets.Length; i++)
                                {
                                    targets[i] = new() { State = state ?? !targets[i].State };
                                }
                            }
                        }
                        break;
                    case BlueprintUIAction.Place:
                        option.Place = value != 0;
                        break;
                }
            })
                .WithName("BlueprintStateChange")
                .WithAll<ReceiveRpcCommandRequest>()
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
    }
}
