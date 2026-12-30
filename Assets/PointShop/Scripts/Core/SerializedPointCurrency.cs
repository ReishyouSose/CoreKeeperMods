using System;

namespace Assets.PointShop.Scripts.Core
{
    [Serializable]
    public class SerializedPointCurrency
    {
        public string Zone;
        public uint Explore;
        public uint Chest;
        public uint Enemy;
        public uint Boss;
        public static implicit operator SerializedPointCurrency(PointCurrencyBuffer buffer)
        {
            return new()
            {
                Zone = buffer.Zone.Value,
                Explore = buffer.Explore,
                Chest = buffer.Chest,
                Enemy = buffer.Enemy,
                Boss = buffer.Boss,
            };
        }
        public static implicit operator PointCurrencyBuffer(SerializedPointCurrency serialized)
        {
            return new()
            {
                Zone = serialized.Zone,
                Explore = serialized.Explore,
                Chest = serialized.Chest,
                Enemy = serialized.Enemy,
                Boss = serialized.Boss,
            };
        }
    }
}
