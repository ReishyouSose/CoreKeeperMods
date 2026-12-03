using System;
using UnityEngine;

namespace Assets.PointShop.Scripts.Core
{
    public class ShopZoneDataBlock : ScriptableDataBlock
    {
        public ObjectID Boss;
        public ObjectID EnvironmentChest;
        public ObjectID BossChest;
        public ObjectID IconID; 

        [NonSerialized]
        public int ZoneID;
    }
}
