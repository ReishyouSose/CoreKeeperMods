using Assets.BuildingBlueprint.Scripts.Enums;
using Unity.Entities;
using Unity.NetCode;

namespace Assets.BuildingBlueprint.Scripts.Components
{
    // 只做服务器/客户端之间的 UI 状态同步（Ghost），不进任何存档。
    // 选择状态（筛选开关、operator、是否放置/展开）本来就不该跟玩家存档走。
    [GhostComponent]
    public struct SelectionOptionCD : IComponentData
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

        public static implicit operator SelectionOperator(SelectionOptionCD cd) =>
            (SelectionOperator)cd.Operator;
    }
}
