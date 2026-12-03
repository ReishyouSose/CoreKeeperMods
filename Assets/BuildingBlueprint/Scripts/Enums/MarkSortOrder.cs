namespace Assets.BuildingBlueprint.Scripts.Enums
{
    // mark 的 sortingOrder 偏移。最终 order = MarkTemplate.sortingOrder + (int)MarkSortOrder。
    // 从下到上：幽灵层 -> 已选择 -> 检查锁定 -> 当前选择中。
    // 每组内物块都在实体上面。
    public enum MarkSortOrder
    {
        GhostHide,
        SelectedEntity,
        SelectedTile,
        CheckingEntity,
        CheckingTile,
        SelectingEntity,
        SelectingTile,
    }
}
