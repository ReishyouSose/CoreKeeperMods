namespace Assets.BuildingBlueprint.Scripts.Enums
{
    // UIBuildingProperty 的排序状态
    public enum SortState
    {
        // 升序 / 降序：当前正在按这个维度排序
        Ascending = 0,
        Descending = 1,
        // 维度可用但不参与排序（默认状态）
        Enabled = 2,
        // 维度禁用，对应条目的列也隐藏
        Disabled = 3,
    }
}
