using Assets.BuildingBlueprint.Scripts.Components;
using System;
using Unity.Collections;
using Unity.Entities;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    public struct BuildingCache
    {
        public struct Key : IEquatable<Key>
        {
            public Entity Connect;
            public int ID;

            public readonly bool Equals(Key key)
            {
                return key.Connect == Connect && key.ID == ID;
            }
            public override int GetHashCode()
            {
                // 只用 blittable 字段和简单运算，不调用任何 base 或托管方法
                return (Connect.GetHashCode() * 397) ^ ID;
            }
            public static implicit operator Key((Entity connect, int id) value) => new() { Connect = value.connect, ID = value.id };
        }

        // 服务端按“连接 + 命令缓存 ID + 朝向 key（0..7）”缓存变换后的命令
        public struct TransformKey : IEquatable<TransformKey>
        {
            public Entity Connect;
            public int ID;
            public byte Orientation;

            public readonly bool Equals(TransformKey key)
            {
                return key.Connect == Connect && key.ID == ID && key.Orientation == Orientation;
            }
            public override int GetHashCode()
            {
                return ((Connect.GetHashCode() * 397) ^ ID) * 397 ^ Orientation;
            }
        }

        public int ID;
        public int TotalChunks;
        public int TotalCommands;
        public bool Completed;
        // 已收到的块数（只统计第一次收到的块，重复包不会把它撑大）。
        public int Count;
        public NativeList<PlaceCommand> Commands;
        // 位图：第 i 位为 1 表示第 i 块已收到。
        public NativeArray<ulong> Received;

        public static int BitWords(int bits) => (bits + 63) >> 6;

        public readonly bool IsReceived(int index)
        {
            if (!Received.IsCreated || index < 0 || index >= TotalChunks)
                return false;
            return (Received[index >> 6] & (1UL << (index & 63))) != 0;
        }

        // 标记某块已收到；重复块返回 false。
        public bool TryMarkReceived(int index)
        {
            if (!Received.IsCreated || index < 0 || index >= TotalChunks)
                return false;
            int word = index >> 6;
            ulong mask = 1UL << (index & 63);
            if ((Received[word] & mask) != 0)
                return false;
            Received[word] |= mask;
            Count++;
            return true;
        }

        public void Check()
        {
            if (TotalChunks <= 0)
                return;
            if (Count >= TotalChunks)
                Completed = true;
        }

        public void Dispose()
        {
            if (Commands.IsCreated)
                Commands.Dispose();
            if (Received.IsCreated)
                Received.Dispose();
            Commands = default;
            Received = default;
        }
    }
}
