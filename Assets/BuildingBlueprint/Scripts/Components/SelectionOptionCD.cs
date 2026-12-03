using Assets.BuildingBlueprint.Scripts.Enums;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    [GhostComponent]
    public struct SelectionOptionCD : IComponentData, IModSerializable<SelectionOptionSaved>
    {
        [GhostField]
        public SelectionLayer Layer;

        // 顶层开关：实体/物块可以同时开。
        [GhostField]
        public bool EntityEnabled;

        [GhostField]
        public bool TileEnabled;

        // UI 已摊平：不再单独存 Mode，operator 本身决定是检查/点选/框选。
        [GhostField]
        public int Operator;

        [GhostField]
        public bool Place;

        [GhostField]
        public bool Open;

        public int SaveVersion => 1;

        public SelectionOptionSaved Serialize() => new()
        {
            EntityEnabled = EntityEnabled,
            TileEnabled = TileEnabled,
        };

        public bool Deserialize(in SelectionOptionSaved saved)
        {
            EntityEnabled = saved.EntityEnabled;
            TileEnabled = saved.TileEnabled;
            Layer = EntityEnabled && !TileEnabled ? SelectionLayer.Entity : SelectionLayer.Tile;
            return true;
        }

        public static implicit operator SelectionOperator(SelectionOptionCD cd) =>
            (SelectionOperator)cd.Operator;
    }
}
