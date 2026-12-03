using System.Collections.Generic;
using Unity.Mathematics;

namespace Assets.BuildingBlueprint.Scripts.Core
{
    public struct SelectedTiles : ISelectionEntry<SelectedTiles>
    {
        public int2 Position;
        public Dictionary<TileCD, bool> Tiles;

        int2 ISelectionEntry<SelectedTiles>.Position => Position;
        public bool IsTile => true;
        public int MarkCount => 1;
        public bool IsEmpty => Tiles == null || Tiles.Count == 0;

        public void GetMark(int index, out float2 offset, out int2 size)
        {
            offset = default;
            size = new int2(1, 1);
        }

        public void GetHoverMark(out float2 offset, out int2 size)
        {
            offset = default;
            size = new int2(1, 1);
        }

        public SelectedTiles Copy() => new()
        {
            Position = Position,
            Tiles = new Dictionary<TileCD, bool>(Tiles),
        };

        public void MergeFrom(in SelectedTiles other)
        {
            foreach (var (tile, state) in other.Tiles)
                Tiles[tile] = state;
        }

        // tile 的减选是整格删掉：清空后 IsEmpty 为真，提交时这个 key 会被移除
        public void RemoveAll(in SelectedTiles other) => Tiles.Clear();

        // 交集在 key 层过滤，格子里的内容保持不变
        public void KeepOnly(in SelectedTiles other) { }
    }
}
