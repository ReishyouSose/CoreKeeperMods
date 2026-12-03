using Newtonsoft.Json;
using Pug.UnityExtensions;
using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Mathematics;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    // 容器里的一格内容。选择时一次性从实体上抓下来，存档/放置都不再回头读实体。
    public struct ContainerSlot
    {
        public int Index;
        public ObjectID ObjectID;
        public int Variation;
    }

    [Serializable]
    public struct SelectedEntity : IEquatable<SelectedEntity>
    {
        public ObjectID ObjectID;
        public int X;
        public int Y;
        public int Variation;
        [JsonIgnore]
        public int2 Position;
        public int2 Direction;

        // 下面这些是选择/保存状态，不参与相等性（同一个实体可以改颜色/开关而不影响身份）
        // 由扫描处（TryBasic/TryMakeSelected）显式置 true；default 为 false 只用于身份查找。
        public bool Include;
        public PaintableColor Color;
        public FilterType FilterType;
        public ObjectID FilterObject;
        public int FilterVariation;
        [JsonIgnore]
        public List<ContainerSlot> Containers;
        [JsonIgnore]
        public int GhostID;
        [JsonIgnore]
        public uint GhostSpawnTick;
        // 服务端抓数据用；客户端从服务端命令里拿不到也不影响显示/存档
        [JsonIgnore]
        public Entity Entity;

        // 同一个实体被多次 Add 时必须能在 HashSet 里去重，
        // 所以相等性只看身份字段，颜色/容器这些附加数据不参与。
        public readonly bool Equals(SelectedEntity other) =>
            ObjectID == other.ObjectID && Variation == other.Variation &&
            Position.Equals(other.Position) && Direction.Equals(other.Direction) &&
            GhostID == other.GhostID && GhostSpawnTick == other.GhostSpawnTick;

        public readonly override int GetHashCode() =>
            (int)ObjectID ^ (Position.x * 73856093) ^ (Position.y * 19349663) ^ Variation
            ^ (GhostID * 83492791) ^ (int)GhostSpawnTick;

        public readonly override bool Equals(object obj) => obj is SelectedEntity other && Equals(other);
    }
}
