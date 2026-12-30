using Assets.PointShop.Scripts.Core;
using QFSW.QC.Containers;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Systems
{
    [UpdateInGroup(typeof(PredictedSimulationSystemGroup))]
    [WorldSystemFilter(WorldSystemFilterFlags.ServerSimulation)]
    public partial class AttackerTrackSystem : PugSimulationSystemBase
    {
        private ComponentLookup<OwnerReferenceCD> ownerLookup;
        private ComponentLookup<PlayerGhost> playerLookup;
        private ComponentLookup<EntityPartCD> partLookup;
        protected override void OnCreate()
        {
            ownerLookup = SystemAPI.GetComponentLookup<OwnerReferenceCD>(true);
            playerLookup = SystemAPI.GetComponentLookup<PlayerGhost>(true);
            partLookup = SystemAPI.GetComponentLookup<EntityPartCD>(true);
            RequireForUpdate<NetworkTime>();
            base.OnCreate();
        }
        protected override void OnUpdate()
        {
            var ownerLookup = this.ownerLookup;
            var playerLookup = this.playerLookup;
            var partLookup = this.partLookup;
           var serverTick= GetServerTick();
            Entities.ForEach((Entity e, ref OldAttackerCD old, ref DynamicBuffer<AttackerTrackBuffer> attackers, in LastAttackerCD last) =>
            {
                if (last.Value != old.Attacker || last.timer >= old.Timer)
                {
                    var attacker = EntityUtility.GetPlayerOwner(partLookup, ownerLookup, playerLookup, last.Value);
                    bool found = false;
                    var record = new AttackerTrackBuffer()
                    {
                        Player = attacker,
                        AttackTick = serverTick
                    };
                    for (int i = 0; i < attackers.Length; i++)
                    {
                        if(attackers[i] .Player == attacker)
                        {
                            attackers[i] =record;
                            found = true;
                            break;
                        }
                    }
                    if (!found)
                        attackers.Add(record);
                }
            })
                .WithName("AttackerTrack")
                .WithBurst()
                .Schedule();
            base.OnUpdate();
        }
    }
}
