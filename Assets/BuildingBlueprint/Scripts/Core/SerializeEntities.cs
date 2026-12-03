using System;
using System.Collections.Generic;
using Unity.Mathematics;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    [Serializable]
    public struct SerializeEntities : ISelectionEntry<SerializeEntities>
    {
        public HashSet<SelectedEntity> Entities;
        public int2 Position;

        int2 ISelectionEntry<SerializeEntities>.Position => Position;
        public bool IsTile => false;
        // 实体按单元格铺开：一整块 (X×Y) 拆成 X*Y 个 1×1 的 mark。
        public int MarkCount
        {
            get
            {
                if (Entities == null)
                    return 0;
                int count = 0;
                foreach (var entity in Entities)
                    count += math.max(1, entity.X) * math.max(1, entity.Y);
                return count;
            }
        }
        public bool IsEmpty => Entities == null || Entities.Count == 0;

        public void GetMark(int index, out float2 offset, out int2 size)
        {
            offset = default;
            size = new int2(1, 1);
            if (Entities == null)
                return;
            foreach (var entity in Entities)
            {
                int w = math.max(1, entity.X);
                int h = math.max(1, entity.Y);
                int cells = w * h;
                if (index >= cells)
                {
                    index -= cells;
                    continue;
                }
                // 整块的锚点 = 实体位置 - (size-1)/2（整数），再按 (x, y) 铺开；
                // 点击选择时 group key 是鼠标格，不一定是实体自身坐标，补上差值。
                var anchor = new float2((entity.X - 1) / 2, (entity.Y - 1) / 2);
                offset = new float2(entity.Position.x - Position.x, entity.Position.y - Position.y)
                    - anchor + new float2(index % w, index / w);
                return;
            }
        }

        public void GetHoverMark(out float2 offset, out int2 size)
        {
            // 不再取整块：hover 指示器就是光标所在的这一格
            offset = default;
            size = new int2(1, 1);
        }

        public SerializeEntities Copy() => new()
        {
            Position = Position,
            Entities = new HashSet<SelectedEntity>(Entities),
        };

        public void MergeFrom(in SerializeEntities other) => Entities.UnionWith(other.Entities);
        public void RemoveAll(in SerializeEntities other) => Entities.ExceptWith(other.Entities);
        public void KeepOnly(in SerializeEntities other) => Entities.IntersectWith(other.Entities);
    }
}
