using Newtonsoft.Json;
using System;
using Unity.Collections;

namespace Assets.PointShop.Scripts.Core
{
    // 存档里保存的积分数据（必须是无托管结构）。
    // TypeHash 用名字做 FNV-1a，改字段时改 SaveVersion，不能改这个 hash。
    public struct PointCurrencySaved : IModSavedType
    {
        public const ulong SavedTypeHash = 0xC841DCAC999ACB16UL;

        public FixedString64Bytes Zone;
        public ObjectID BossID;
        public uint Explore;
        public uint Chest;
        public uint Enemy;
        public uint Boss;
        public readonly ulong TypeHash => SavedTypeHash;
    }
}
