using Newtonsoft.Json;
using System;
using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Core
{
    [Serializable]
    [InternalBufferCapacity(0)]
    public struct PointCurrencyBuffer : IBufferElementData, IModSerializable<PointCurrencySaved>
    {
        [GhostField]
        public FixedString64Bytes Zone;

        [GhostField]
        public ObjectID BossID;

        [GhostField]
        public uint Explore;

        [GhostField]
        public uint Chest;

        [GhostField]
        public uint Enemy;

        [GhostField]
        public uint Boss;

        [JsonIgnore]
        // 改字段布局时 +1，旧版本记录会被丢弃并按默认值重新开始
        public int SaveVersion => 1;

        public PointCurrencySaved Serialize() => new()
        {
            Zone = Zone,
            BossID = BossID,
            Explore = Explore,
            Chest = Chest,
            Enemy = Enemy,
            Boss = Boss,
        };

        public bool Deserialize(in PointCurrencySaved saved)
        {
            Zone = saved.Zone;
            BossID = saved.BossID;
            Explore = saved.Explore;
            Chest = saved.Chest;
            Enemy = saved.Enemy;
            Boss = saved.Boss;
            return true;
        }
    }
}
