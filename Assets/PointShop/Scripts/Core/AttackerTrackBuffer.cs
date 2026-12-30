using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Core
{
    public struct AttackerTrackBuffer : IBufferElementData
    {
        [GhostField]
        public Entity Player;
        [GhostField]
        public NetworkTick AttackTick;
    }
}
