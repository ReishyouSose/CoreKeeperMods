using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Core
{
    public struct OldAttackerCD : IComponentData
    {
        public Entity Attacker;
        public float Timer;
    }
}
