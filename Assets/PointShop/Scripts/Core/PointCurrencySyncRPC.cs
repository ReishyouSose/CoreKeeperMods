using Unity.Collections;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.PointShop.Scripts.Core
{
    // 客户端 -> 服务器：把本地账号文件里的积分同步到服务器玩家实体
    public struct PointCurrencySyncRPC : IRpcCommand
    {
        public Entity Player;
        public FixedString64Bytes Zone;
        public uint Explore;
        public uint Chest;
        public uint Enemy;
        public uint Boss;
    }
}
